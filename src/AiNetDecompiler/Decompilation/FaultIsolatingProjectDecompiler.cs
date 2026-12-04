using System.Collections.Concurrent;
using System.Reflection.Metadata;
using AiNetDecompiler.Diagnostics;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.OutputVisitor;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.DebugInfo;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.Semantics;
using ICSharpCode.Decompiler.TypeSystem;

namespace AiNetDecompiler.Decompilation;

/// <summary>
/// The base class decompiles the code files in one parallel loop and writes failures into the files as error comments, so
/// a failed type still yields a file whose content depends on where it failed. This class replaces that loop with one
/// isolated attempt per file: a failing file is deleted and reported, every other file is written. It reproduces only the
/// worklist for module types without a file of their own and the per-file decompile and output step (without the base
/// class's error comments, progress reporting and partial-type companions, which this tool never uses). File names, the
/// resource, AssemblyInfo and project file output stay with the base class. Failures from either side, including the
/// ones the base class records in <c>Errors</c>, are reported together once the project file is complete.
/// </summary>
internal class FaultIsolatingProjectDecompiler(DecompilerSettings settings, IAssemblyResolver assemblyResolver,
    AssemblyReferenceClassifier? referenceClassifier, string publishedDirectory, IDebugInfoProvider? debugInfoProvider = null)
    : WholeProjectDecompiler(settings, assemblyResolver, projectWriter: null, referenceClassifier, debugInfoProvider)
{
    private readonly DecompilerSettings anonymousMethodTypesShown = WithAnonymousMethodTypesShown(settings);
    private readonly ConcurrentBag<DecompilerException> failures = [];
    private CancellationToken cancellationToken;

    /// <summary>Writes the project; throws an <see cref="AggregateException"/> naming every failure after everything else is on disk.</summary>
    internal void Decompile(MetadataFile module, string targetDirectory, CancellationToken token)
    {
        cancellationToken = token;
        try
        {
            DecompileProject(module, targetDirectory, token);
        }
        catch (Exception ex) when (FailurePolicy.IsRecoverable(ex) && HasFailures)
        {
            throw new AggregateException(OrderedFailures().Append(ex));
        }

        if (HasFailures) throw new AggregateException(OrderedFailures());
    }

    private bool HasFailures => !failures.IsEmpty || Errors.Count > 0;

    // The project file writer, which runs right after this hook, computes HintPath values relative to TargetDirectory.
    // They must be relative to the published child, not to the staging directory the files are written into.
    protected override IEnumerable<ProjectItemInfo> WriteMiscellaneousFilesInProject(PEFile module)
    {
        var items = base.WriteMiscellaneousFilesInProject(module).ToList();
        TargetDirectory = publishedDirectory;
        return items;
    }

    // The base class would write the code files a second time.
    protected override bool IncludeTypeWhenDecompilingProject(MetadataFile module, TypeDefinitionHandle type) => false;

    protected override IEnumerable<ProjectItemInfo> WriteResourceFilesInProject(MetadataFile module)
    {
        var resources = base.WriteResourceFilesInProject(module).ToList();
        return WriteCodeFiles(module).Concat(resources);
    }

    private IEnumerable<Exception> OrderedFailures() =>
        failures.Concat(Errors).OrderBy(failure => failure.Message, StringComparer.OrdinalIgnoreCase);

    private List<ProjectItemInfo> WriteCodeFiles(MetadataFile module)
    {
        var typeSystem = new DecompilerTypeSystem(module, AssemblyResolver, Settings);
        var directories = new HashSet<string>();
        var processed = new HashSet<TypeDefinitionHandle>();
        var pending = new HashSet<TypeDefinitionHandle>();
        var written = new List<ProjectItemInfo>();

        var files = GroupByFile(module, directories,
            module.Metadata.GetTopLevelTypeDefinitions().Where(type => base.IncludeTypeWhenDecompilingProject(module, type)));
        while (files.Count > 0)
        {
            processed.UnionWith(files.SelectMany(file => file));
            var succeeded = new ConcurrentBag<string>();
            Parallel.ForEach(Partitioner.Create(files, loadBalance: true),
                new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism, CancellationToken = cancellationToken },
                file =>
                {
                    if (TryWriteFile(module, typeSystem, file, processed, pending)) succeeded.Add(file.Key);
                });
            written.AddRange(succeeded.Order(StringComparer.Ordinal).Select(key => new ProjectItemInfo("Compile", key)));
            files = GroupByFile(module, directories, pending);
            pending.Clear();
        }

        return written;
    }

    private List<IGrouping<string, TypeDefinitionHandle>> GroupByFile(MetadataFile module, HashSet<string> directories,
        IEnumerable<TypeDefinitionHandle> types) =>
        types.GroupBy(type => FileNameOf(module, directories, type), StringComparer.OrdinalIgnoreCase).ToList();

    private string FileNameOf(MetadataFile module, HashSet<string> directories, TypeDefinitionHandle handle)
    {
        var metadata = module.Metadata;
        var definition = metadata.GetTypeDefinition(handle);
        var fileName = GetFileNameForType(metadata.GetString(definition.Namespace), metadata.GetString(definition.Name), ".cs");
        var directory = Path.GetDirectoryName(fileName);
        if (!string.IsNullOrEmpty(directory) && directories.Add(directory)) CreateDirectory(Path.Combine(TargetDirectory, directory));
        return fileName;
    }

    private bool TryWriteFile(MetadataFile module, DecompilerTypeSystem typeSystem,
        IGrouping<string, TypeDefinitionHandle> file, HashSet<TypeDefinitionHandle> processed, HashSet<TypeDefinitionHandle> pending)
    {
        var path = Path.Combine(TargetDirectory, file.Key);
        try
        {
            using (var writer = CreateFile(path))
            {
                var decompiler = CreateDecompiler(typeSystem);
                decompiler.CancellationToken = cancellationToken;
                var syntaxTree = file.All(type => IsGlobalAnonymousMethodType(module, type))
                    ? decompiler.Decompile(file.Select(type => (EntityHandle)type))
                    : decompiler.DecompileTypes(file.ToArray());
                CollectReferencedTypes(syntaxTree, typeSystem, processed, pending);
                syntaxTree.AcceptVisitor(new CSharpOutputVisitor(writer, Settings.CSharpFormattingOptions));
            }

            return true;
        }
        catch (Exception ex) when (FailurePolicy.IsRecoverable(ex))
        {
            File.Delete(path);
            failures.Add(new DecompilerException(module, $"Error decompiling for '{file.Key.Replace('\\', '/')}'", ex));
            return false;
        }
    }

    // The decompiler hides top-level helper types of anonymous methods (Visual Basic anonymous delegates), so DecompileTypes
    // yields nothing for one and an empty file would result, yet decompiled code still names it (a lambda cast to it, a
    // signature using it). Such a type is decompiled explicitly instead. Decompile does not wrap a type in its namespace,
    // which is why only types without namespace (as the compiler emits them) take this path.
    private bool IsGlobalAnonymousMethodType(MetadataFile module, TypeDefinitionHandle type) =>
        module.Metadata.GetTypeDefinition(type).Namespace.IsNil
        && CSharpDecompiler.MemberIsHidden(module, type, Settings)
        && !CSharpDecompiler.MemberIsHidden(module, type, anonymousMethodTypesShown);

    private static DecompilerSettings WithAnonymousMethodTypesShown(DecompilerSettings settings)
    {
        var shown = settings.Clone();
        shown.AnonymousMethods = false;
        return shown;
    }

    /// <summary>Types of this module used by decompiled code that have no file yet (for example hidden helper types) get one in the next round.</summary>
    private static void CollectReferencedTypes(SyntaxTree syntaxTree, DecompilerTypeSystem typeSystem,
        HashSet<TypeDefinitionHandle> processed, HashSet<TypeDefinitionHandle> pending)
    {
        foreach (var node in syntaxTree.Descendants)
        {
            var type = (node.GetResolveResult() as TypeResolveResult)?.Type.GetDefinition();
            if (type?.ParentModule != typeSystem.MainModule) continue;
            while (type?.DeclaringTypeDefinition is not null) type = type.DeclaringTypeDefinition;
            if (type is null || type.MetadataToken.IsNil) continue;
            var handle = (TypeDefinitionHandle)type.MetadataToken;
            if (processed.Contains(handle)) continue;
            lock (pending) pending.Add(handle);
        }
    }
}
