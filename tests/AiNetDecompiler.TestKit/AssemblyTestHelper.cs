using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.VisualBasic;

namespace AiNetDecompiler.TestKit;

/// <summary>Interface reference of a metadata-only fixture assembly.</summary>
public sealed record AssemblyMetadataInterfaceReference(
    string AssemblyName,
    string NamespaceName,
    string InterfaceName);

/// <summary>Emits fixture assemblies to disk for decompilation tests.</summary>
public static class AssemblyTestHelper
{
    private static readonly Lazy<ImmutableArray<MetadataReference>> CoreReferences = new(() =>
        new[]
        {
            typeof(object).Assembly,
            typeof(System.Runtime.GCSettings).Assembly,
            typeof(Enumerable).Assembly,
            typeof(Task).Assembly,
        }
        .Select(assembly => assembly.Location)
        .Distinct(StringComparer.Ordinal)
        .Select(location => (MetadataReference)MetadataReference.CreateFromFile(location))
        .ToImmutableArray());

    public static string EmitAssembly(TestTempDirectory temp, string name, string source,
        params string[] additionalReferences)
        => Emit(temp, name, source, OutputKind.DynamicallyLinkedLibrary, "dll", additionalReferences);

    /// <summary>Emits a Visual Basic library without the VB runtime, so the compiler-generated VB helper types are the only VB specifics.</summary>
    public static string EmitVisualBasicAssembly(TestTempDirectory temp, string name, string source)
    {
        ArgumentNullException.ThrowIfNull(temp);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        var compilation = VisualBasicCompilation.Create(name, [VisualBasicSyntaxTree.ParseText(source)], CoreReferences.Value,
            new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        var emit = compilation.Emit(peStream);
        if (!emit.Success) throw new InvalidOperationException(string.Join(Environment.NewLine, emit.Diagnostics));

        var outputPath = temp.GetPath($"{name}.dll");
        File.WriteAllBytes(outputPath, peStream.ToArray());
        return outputPath;
    }

    public static string EmitExecutable(TestTempDirectory temp, string name, string source,
        params string[] additionalReferences)
        => Emit(temp, name, source, OutputKind.ConsoleApplication, "exe", additionalReferences);

    /// <summary>
    /// Emits a tiny managed assembly containing one public interface and optional interface references,
    /// without framework references or a runtime dependency closure.
    /// </summary>
    public static string EmitMetadataInterface(TestTempDirectory temp, string assemblyName, string namespaceName,
        string interfaceName, IReadOnlyList<AssemblyMetadataInterfaceReference>? implementedInterfaces = null)
    {
        ArgumentNullException.ThrowIfNull(temp);
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(namespaceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(interfaceName);

        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString(assemblyName + ".dll"), metadata.GetOrAddGuid(Guid.NewGuid()),
            default, default);
        metadata.AddAssembly(metadata.GetOrAddString(assemblyName), new Version(1, 0, 0, 0), default, default,
            (AssemblyFlags)0, AssemblyHashAlgorithm.Sha256);

        var assemblyReferences = new Dictionary<string, AssemblyReferenceHandle>(StringComparer.Ordinal);
        var interfaceReferences = new List<TypeReferenceHandle>();
        foreach (var reference in implementedInterfaces ?? [])
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(reference.AssemblyName);
            ArgumentException.ThrowIfNullOrWhiteSpace(reference.NamespaceName);
            ArgumentException.ThrowIfNullOrWhiteSpace(reference.InterfaceName);

            if (!assemblyReferences.TryGetValue(reference.AssemblyName, out var assemblyReference))
            {
                assemblyReference = metadata.AddAssemblyReference(metadata.GetOrAddString(reference.AssemblyName),
                    new Version(1, 0, 0, 0), default, default, (AssemblyFlags)0, default);
                assemblyReferences.Add(reference.AssemblyName, assemblyReference);
            }

            interfaceReferences.Add(metadata.AddTypeReference(assemblyReference,
                metadata.GetOrAddString(reference.NamespaceName), metadata.GetOrAddString(reference.InterfaceName)));
        }

        metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, metadata.GetOrAddString("<Module>"), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        var interfaceDefinition = metadata.AddTypeDefinition(
            TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract,
            metadata.GetOrAddString(namespaceName), metadata.GetOrAddString(interfaceName), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        foreach (var interfaceReference in interfaceReferences)
            metadata.AddInterfaceImplementation(interfaceDefinition, interfaceReference);

        var peBuilder = new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata),
            new BlobBuilder(), flags: CorFlags.ILOnly);
        var image = new BlobBuilder();
        peBuilder.Serialize(image);

        var outputPath = temp.GetPath($"{assemblyName}.dll");
        File.WriteAllBytes(outputPath, image.ToArray());
        return outputPath;
    }

    /// <summary>Emits a library with a portable PDB: next to it as <c>&lt;name&gt;.pdb</c> or embedded in the assembly.</summary>
    public static string EmitAssemblyWithPortablePdb(TestTempDirectory temp, string name, string source, bool embedded,
        string? subdirectory = null)
    {
        ArgumentNullException.ThrowIfNull(temp);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)], CoreReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug));
        using var peStream = new MemoryStream();
        using var pdbStream = new MemoryStream();
        var options = new EmitOptions(debugInformationFormat: embedded ? DebugInformationFormat.Embedded : DebugInformationFormat.PortablePdb);
        var emit = compilation.Emit(peStream, embedded ? null : pdbStream, options: options);
        if (!emit.Success) throw new InvalidOperationException(string.Join(Environment.NewLine, emit.Diagnostics));

        var directory = subdirectory is null ? temp.DirectoryPath : temp.CreateSubdirectory(subdirectory);
        var outputPath = Path.Combine(directory, name + ".dll");
        File.WriteAllBytes(outputPath, peStream.ToArray());
        if (!embedded) File.WriteAllBytes(Path.ChangeExtension(outputPath, ".pdb"), pdbStream.ToArray());
        return outputPath;
    }

    /// <summary>Emits a library that embeds <paramref name="content"/> as the managed resource <paramref name="resourceName"/>.</summary>
    public static string EmitAssemblyWithEmbeddedResource(TestTempDirectory temp, string name, string source,
        string resourceName, byte[] content)
        => Emit(temp, name, source, OutputKind.DynamicallyLinkedLibrary, "dll", [],
            [new ResourceDescription(resourceName, () => new MemoryStream(content), isPublic: true)]);

    private static string Emit(TestTempDirectory temp, string name, string source, OutputKind outputKind,
        string extension, string[] additionalReferences, ResourceDescription[]? resources = null)
    {
        ArgumentNullException.ThrowIfNull(temp);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(additionalReferences);

        var references = CoreReferences.Value
            .Concat(additionalReferences.Select(path => MetadataReference.CreateFromImage(
                ImmutableArray.CreateRange(File.ReadAllBytes(path)), filePath: path)))
            .ToArray();
        var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(outputKind));

        using var peStream = new MemoryStream();
        var emit = compilation.Emit(peStream, manifestResources: resources);
        if (!emit.Success)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, emit.Diagnostics));
        }

        var outputPath = temp.GetPath($"{name}.{extension}");
        File.WriteAllBytes(outputPath, peStream.ToArray());
        return outputPath;
    }
}
