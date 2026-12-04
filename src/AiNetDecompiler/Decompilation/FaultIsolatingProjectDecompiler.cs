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
/// The base class writes all code files in one parallel loop that stops at the first failing file, so the files that exist
/// afterwards depend on thread timing and the project file is never written. It offers no hook around that loop, so this
/// class writes the code files itself (same naming, worklist and output as the base class) with one isolated attempt per
/// file: a failing file is deleted and reported after the project file is complete, every other file is written.
/// </summary>
internal class FaultIsolatingProjectDecompiler(DecompilerSettings settings, IAssemblyResolver assemblyResolver,
    AssemblyReferenceClassifier? referenceClassifier, string publishedDirectory, IDebugInfoProvider? debugInfoProvider = null)
    : WholeProjectDecompiler(settings, assemblyResolver, projectWriter: null, referenceClassifier, debugInfoProvider)
{
    private readonly ConcurrentBag<DecompilerException> failures = [];
    private CancellationToken cancellationToken;

    /// <summary>Writes the project; throws an <see cref="AggregateException"/> naming every failed file after everything else is on disk.</summary>
    internal void Decompile(MetadataFile module, string targetDirectory, CancellationToken token)
    {
        cancellationToken = token;
        try
        {
            DecompileProject(module, targetDirectory, token);
        }
        catch (Exception ex) when (FailurePolicy.IsRecoverable(ex) && !failures.IsEmpty)
        {
            throw new AggregateException(OrderedFailures().Append(ex));
        }

        if (!failures.IsEmpty) throw new AggregateException(OrderedFailures());
    }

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
        var partialTypes = resources.SelectMany(item => item.PartialTypes ?? []).ToList();
        return WriteCodeFiles(module, partialTypes).Concat(resources);
    }

    private IEnumerable<Exception> OrderedFailures() =>
        failures.OrderBy(failure => failure.Message, StringComparer.OrdinalIgnoreCase);

    private List<ProjectItemInfo> WriteCodeFiles(MetadataFile module, List<PartialTypeInfo> partialTypes)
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
                    if (TryWriteFile(module, typeSystem, partialTypes, file, processed, pending)) succeeded.Add(file.Key);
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
        var fileName = CleanUpFileName(metadata.GetString(definition.Name), ".cs");
        var @namespace = metadata.GetString(definition.Namespace);
        if (string.IsNullOrEmpty(@namespace)) return fileName;

        var directory = Settings.UseNestedDirectoriesForNamespaces ? CleanUpPath(@namespace) : CleanUpDirectoryName(@namespace);
        if (directories.Add(directory)) CreateDirectory(Path.Combine(TargetDirectory, directory));
        return Path.Combine(directory, fileName);
    }

    private bool TryWriteFile(MetadataFile module, DecompilerTypeSystem typeSystem, List<PartialTypeInfo> partialTypes,
        IGrouping<string, TypeDefinitionHandle> file, HashSet<TypeDefinitionHandle> processed, HashSet<TypeDefinitionHandle> pending)
    {
        var path = Path.Combine(TargetDirectory, file.Key);
        try
        {
            using (var writer = CreateFile(path))
            {
                var decompiler = CreateDecompiler(typeSystem);
                foreach (var partialType in partialTypes) decompiler.AddPartialTypeDefinition(partialType);
                decompiler.CancellationToken = cancellationToken;
                var syntaxTree = decompiler.DecompileTypes(file.ToArray());
                CollectReferencedTypes(syntaxTree, typeSystem, processed, pending);
                syntaxTree.AcceptVisitor(new CSharpOutputVisitor(writer, Settings.CSharpFormattingOptions));
            }

            return true;
        }
        catch (Exception ex) when (FailurePolicy.IsRecoverable(ex))
        {
            File.Delete(path);
            failures.Add(new DecompilerException(module, $"Error decompiling for '{file.Key}'", ex));
            return false;
        }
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
