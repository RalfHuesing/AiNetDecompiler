using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using AiNetDecompiler.Decompilation;
using AiNetDecompiler.References;
using ICSharpCode.Decompiler.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace AiNetDecompiler.Tests.Decompilation;

[Trait("Category", "Component")]
public sealed class AssemblyProjectExporterTests
{
    [Fact]
    public async Task ExportAsync_LegacyValueTypeCallsPreserveValidSourcesAndRefArguments()
    {
        var coreLibrary = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "Microsoft.NET", "Framework", "v4.0.30319", "mscorlib.dll");
        Assert.True(File.Exists(coreLibrary));
        using var temp = TestTempDirectory.Create("export-legacy-value-types-");
        var sourcePath = temp.GetPath("LegacyValueProbe.dll");
        var source = """
            using System;
            public static class ValueProbe
            {
                public static string Format(int value, decimal amount, DateTime date)
                {
                    Increment(ref value);
                    return value.ToString() + amount.ToString() + date.Year.ToString();
                }
                private static void Increment(ref int value) { value++; }
            }
            """;
        var compilation = CSharpCompilation.Create("LegacyValueProbe", [CSharpSyntaxTree.ParseText(source)],
            [MetadataReference.CreateFromFile(coreLibrary)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var emitted = compilation.Emit(sourcePath);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var closure = ExportReferenceResolver.Resolve(sourcePath, _ => false);
        var stage = temp.GetPath("stage");
        Directory.CreateDirectory(stage);

        var result = await AssemblyProjectExporter.ExportAsync(sourcePath, stage, closure.Identity!,
            AssemblyFingerprintCalculator.Create(sourcePath).Sha256, closure.References);

        Assert.True(result.IsComplete, string.Join(Environment.NewLine, result.Diagnostics));
        var generated = Assert.Single(result.SourceRelativePaths.Where(path => Path.GetFileName(path) == "ValueProbe.cs"));
        var tree = CSharpSyntaxTree.ParseText(await File.ReadAllTextAsync(Path.Combine(stage, generated)));
        Assert.DoesNotContain(tree.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Increment(ref value)", tree.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void DecompilerResolver_UsesProvenFilePathRatherThanFilenameSearch()
    {
        using var temp = TestTempDirectory.Create("proven-decompiler-");
        var dependency = EmitDependency(temp.GetPath("unusual-file-name.dll"));
        var fallback = new UniversalAssemblyResolver(temp.GetPath("Root.dll"), false, ".NETCoreApp,Version=v10.0");
        using var resolver = new ProvenAssemblyDecompilerResolver(fallback,
            [new AssemblyReferenceDto("Dependency", "1.0.0.0", "neutral", true, dependency)]);
        Assert.Equal(dependency, resolver.Resolve(AssemblyNameReference.Parse("Dependency, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"))!.FileName);
        Assert.Null(resolver.Resolve(AssemblyNameReference.Parse("Dependency, Version=2.0.0.0, Culture=neutral, PublicKeyToken=null")));
    }

    private static string EmitDependency(string path)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("Dependency.dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(metadata.GetOrAddString("Dependency"), new Version(1, 0, 0, 0), default, default,
            (AssemblyFlags)0, AssemblyHashAlgorithm.Sha256);
        metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, metadata.GetOrAddString("<Module>"), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        var builder = new ManagedPEBuilder(new PEHeaderBuilder(machine: Machine.I386), new MetadataRootBuilder(metadata),
            new BlobBuilder(), flags: CorFlags.ILOnly);
        var image = new BlobBuilder();
        builder.Serialize(image);
        File.WriteAllBytes(path, image.ToArray());
        return path;
    }
}
