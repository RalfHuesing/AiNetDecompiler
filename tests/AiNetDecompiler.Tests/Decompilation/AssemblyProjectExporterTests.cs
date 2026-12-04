using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Xml;
using System.Xml.Linq;
using AiNetDecompiler.Decompilation;
using AiNetDecompiler.Diagnostics;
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
        Assert.Equal(AssemblyFingerprintCalculator.Create(sourcePath).Sha256, result.ContentHash);
        Assert.Matches("^[0-9A-F]{64}$", result.ContentHash);
        var generated = Assert.Single(result.SourceRelativePaths.Where(path => Path.GetFileName(path) == "ValueProbe.cs"));
        var tree = CSharpSyntaxTree.ParseText(await File.ReadAllTextAsync(Path.Combine(stage, generated)));
        Assert.DoesNotContain(tree.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Increment(ref value)", tree.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateGeneratedOutput_PreservesSyntaxInvalidAndEmptySourcesAsPartialOutput()
    {
        using var temp = TestTempDirectory.Create("export-partial-validation-");
        var stage = temp.CreateSubdirectory("stage");
        var projectPath = Path.Combine(stage, "Root.csproj");
        var brokenPath = Path.Combine(stage, "Broken.cs");
        var emptyPath = Path.Combine(stage, "Empty.cs");
        File.WriteAllText(projectPath, "<Project />");
        File.WriteAllText(brokenPath, "public class Broken { void M() { ref } }");
        File.WriteAllText(emptyPath, string.Empty);
        var decompilation = new DecompilationResult(
            [brokenPath, emptyPath],
            [new("syntax-diagnostic", "Broken.cs contains CS1525."),
                new("empty-diagnostic", "Empty.cs is empty.")],
            false,
            projectPath);

        var result = AssemblyProjectExporter.ValidateGeneratedOutput(stage, decompilation, new string('a', 64));

        Assert.False(result.IsComplete);
        Assert.Equal(["Broken.cs", "Empty.cs"], result.SourceRelativePaths);
        Assert.Equal(2, result.Diagnostics.Count);
        Assert.All(result.Diagnostics, diagnostic => Assert.False(diagnostic.IsError));
        Assert.True(File.Exists(brokenPath));
        Assert.True(File.Exists(emptyPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<Project>")]
    [InlineData("<Other />")]
    public void ValidateGeneratedOutput_RepairsMalformedProjectAndPreservesSourcesAsPartialOutput(string projectXml)
    {
        using var temp = TestTempDirectory.Create("export-malformed-project-");
        var stage = temp.CreateSubdirectory("stage");
        var projectPath = Path.Combine(stage, "Root.csproj");
        var sourcePath = Path.Combine(stage, "Probe.cs");
        File.WriteAllText(projectPath, projectXml);
        File.WriteAllText(sourcePath, "public sealed class Probe { }");
        var decompilation = new DecompilationResult([sourcePath], [], true, projectPath);

        var result = AssemblyProjectExporter.ValidateGeneratedOutput(stage, decompilation, new string('a', 64));

        Assert.False(result.IsComplete);
        Assert.Equal(["Probe.cs"], result.SourceRelativePaths);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.ExportProjectRepaired, diagnostic.Code);
        Assert.False(diagnostic.IsError);
        Assert.Contains("minimal project", diagnostic.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("public sealed class Probe { }", File.ReadAllText(sourcePath));
        using var reader = XmlReader.Create(projectPath,
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var root = XDocument.Load(reader).Root;
        Assert.Equal("Project", root?.Name.LocalName);
        Assert.Empty(root?.Elements("PropertyGroup").Elements("TargetFramework") ?? []);
        var compile = Assert.Single(root?.Element("ItemGroup")?.Elements("Compile") ?? []);
        Assert.Equal("Probe.cs", compile.Attribute("Include")?.Value);
    }

    [Fact]
    public void ValidateGeneratedOutput_KeepsValidProjectAndCompleteState()
    {
        using var temp = TestTempDirectory.Create("export-valid-project-");
        var stage = temp.CreateSubdirectory("stage");
        var projectPath = Path.Combine(stage, "Root.csproj");
        var sourcePath = Path.Combine(stage, "Probe.cs");
        File.WriteAllText(projectPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(sourcePath, "public sealed class Probe { }");

        var result = AssemblyProjectExporter.ValidateGeneratedOutput(stage,
            new DecompilationResult([sourcePath], [], true, projectPath), new string('b', 64));

        Assert.True(result.IsComplete);
        Assert.Empty(result.Diagnostics);
        Assert.Equal("Root.csproj", result.ProjectRelativePath);
        Assert.Equal(new string('b', 64), result.ContentHash);
        Assert.Equal("<Project Sdk=\"Microsoft.NET.Sdk\" />", File.ReadAllText(projectPath));
    }

    [Fact]
    public void ValidateGeneratedOutput_RejectsMissingProjectOrSourceDocuments()
    {
        using var temp = TestTempDirectory.Create("export-no-usable-output-");
        var stage = temp.CreateSubdirectory("stage");

        var exception = Assert.Throws<InvalidDataException>(() => AssemblyProjectExporter.ValidateGeneratedOutput(
            stage, new DecompilationResult([], [], false), new string('a', 64)));

        Assert.Contains("no usable project or C# source", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("..\\Outside.cs")]
    [InlineData("Probe.txt")]
    public void ValidateArtifacts_RejectsPathsOutsideStagingAndWrongExtensions(string source)
    {
        using var temp = TestTempDirectory.Create("export-artifact-paths-");
        var stage = temp.CreateSubdirectory("stage");
        File.WriteAllText(Path.Combine(stage, "Root.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(stage, "Probe.txt"), "text");
        File.WriteAllText(temp.GetPath("Outside.cs"), "public class Outside { }");

        var exception = Assert.Throws<InvalidDataException>(() =>
            AssemblyProjectExporter.ValidateArtifacts(stage, "Root.csproj", [source]));

        Assert.Contains("escaped staging or has an invalid extension", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateArtifacts_RejectsSourceWithReparseAncestorWithoutTouchingOutsideFile()
    {
        using var temp = TestTempDirectory.Create("export-artifact-reparse-");
        var stage = temp.CreateSubdirectory("stage");
        var outside = temp.CreateSubdirectory("outside");
        File.WriteAllText(Path.Combine(stage, "Root.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(outside, "Outside.cs"), "public class Outside { }");
        var link = Path.Combine(stage, "redirect");
        DirectoryJunction.Create(link, outside);
        try
        {
            var exception = Assert.Throws<InvalidOperationException>(() =>
                AssemblyProjectExporter.ValidateArtifacts(stage, "Root.csproj", ["redirect/Outside.cs"]));

            Assert.Contains("Reparse point", exception.Message, StringComparison.Ordinal);
            Assert.Equal("public class Outside { }", File.ReadAllText(Path.Combine(outside, "Outside.cs")));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public async Task ExportAsync_RejectsNonEmptyStagingDirectoryAsRecoverableDiagnostic()
    {
        using var temp = TestTempDirectory.Create("export-nonempty-stage-");
        var sourcePath = AssemblyTestHelper.EmitAssembly(temp, "StageProbe", "public class Probe { }");
        var closure = ExportReferenceResolver.Resolve(sourcePath, _ => false);
        var stage = temp.CreateSubdirectory("stage");
        await File.WriteAllTextAsync(Path.Combine(stage, "leftover.txt"), "stale");

        var result = await AssemblyProjectExporter.ExportAsync(sourcePath, stage, closure.Identity
            ?? throw new InvalidOperationException("Probe identity missing."),
            AssemblyFingerprintCalculator.Create(sourcePath).Sha256, closure.References);

        Assert.False(result.IsComplete);
        Assert.Null(result.ProjectRelativePath);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.ExportValidationFailed, diagnostic.Code);
        Assert.True(diagnostic.IsError);
    }

    [Fact]
    public async Task ExportAsync_RejectsSourceChangedSinceFingerprint()
    {
        using var temp = TestTempDirectory.Create("export-changed-source-");
        var sourcePath = AssemblyTestHelper.EmitAssembly(temp, "ChangedProbe", "public class Probe { }");
        var closure = ExportReferenceResolver.Resolve(sourcePath, _ => false);
        var stage = temp.CreateSubdirectory("stage");

        var result = await AssemblyProjectExporter.ExportAsync(sourcePath, stage, closure.Identity
            ?? throw new InvalidOperationException("Probe identity missing."),
            new string('0', 64), closure.References);

        Assert.False(result.IsComplete);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.ExportValidationFailed, diagnostic.Code);
        Assert.Contains("content changed", diagnostic.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("timeout", DiagnosticCodes.DecompilationTimedOut, "configured timeout")]
    [InlineData("project-missing", DiagnosticCodes.DecompilationProjectMissing, "no .csproj")]
    [InlineData("failure", DiagnosticCodes.DecompilationFailed, "Unsupported decompiler construct")]
    [InlineData("native", DiagnosticCodes.DecompilationFailed, "managed .NET .dll or .exe")]
    public async Task ExportAsync_FailureCarriesTheDecompilerCauseNotOnlyTheGenericValidationMessage(
        string cause, string expectedCode, string expectedMessage)
    {
        using var temp = TestTempDirectory.Create("export-decompiler-cause-");
        var sourcePath = AssemblyTestHelper.EmitAssembly(temp, "CauseProbe", "public class Probe { }");
        var closure = ExportReferenceResolver.Resolve(sourcePath, _ => false);
        var decompiler = new AssemblyDecompiler(
            new StubProjectDecompiler((_, token) => FailDecompiler(cause, token)), TimeSpan.FromMilliseconds(50));

        var result = await AssemblyProjectExporter.ExportAsync(sourcePath, temp.CreateSubdirectory("stage"), closure.Identity
            ?? throw new InvalidOperationException("Probe identity missing."),
            AssemblyFingerprintCalculator.Create(sourcePath).Sha256, closure.References, decompiler: decompiler);

        Assert.False(result.IsComplete);
        Assert.Null(result.ProjectRelativePath);
        Assert.Empty(result.SourceRelativePaths);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == expectedCode && diagnostic.IsError
            && diagnostic.Message.Contains(expectedMessage, StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.ExportValidationFailed
            && diagnostic.Message == AssemblyProjectExporter.NoUsableOutputMessage);
    }

    private static void FailDecompiler(string cause, CancellationToken token)
    {
        switch (cause)
        {
            case "timeout":
                token.WaitHandle.WaitOne();
                token.ThrowIfCancellationRequested();
                break;
            case "failure":
                throw new NotSupportedException("Unsupported decompiler construct.");
            case "native":
                throw new BadImageFormatException("Not a managed image.");
        }
    }

    [Fact]
    public void DecompilerResolver_UsesProvenFilePathRatherThanFilenameSearch()
    {
        using var temp = TestTempDirectory.Create("proven-decompiler-");
        var dependency = EmitDependency(temp.GetPath("unusual-file-name.dll"));
        var fallback = new UniversalAssemblyResolver(temp.GetPath("Root.dll"), false, ".NETCoreApp,Version=v10.0");
        using var resolver = new ProvenAssemblyDecompilerResolver(fallback,
            [new AssemblyReferenceEdge("Dependency", "1.0.0.0", "neutral", true, dependency)]);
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
