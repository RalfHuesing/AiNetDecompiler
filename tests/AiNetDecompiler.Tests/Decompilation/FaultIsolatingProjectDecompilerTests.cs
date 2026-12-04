using System.Reflection.PortableExecutable;
using AiNetDecompiler.Decompilation;
using AiNetDecompiler.Diagnostics;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.Metadata;

namespace AiNetDecompiler.Tests.Decompilation;

[Trait("Category", "Component")]
public sealed class FaultIsolatingProjectDecompilerTests
{
    private const string Source = """
        namespace Contoso.Alpha
        {
            public class First { public int Value => 1; }
            public class Broken1 { public int Value => 10; }
        }
        namespace Contoso.Beta
        {
            public class Second { public int Value => 2; }
            public class Broken2 { public int Value => 20; }
            public class Third { public int Value => 3; }
        }
        public class Global { public Contoso.Alpha.Broken1 Reference = new(); }
        """;

    private static readonly string[] AllFiles = ["Contoso.Alpha/Broken1.cs", "Contoso.Alpha/First.cs", "Contoso.Beta/Broken2.cs",
        "Contoso.Beta/Second.cs", "Contoso.Beta/Third.cs", "Global.cs", "Properties/AssemblyInfo.cs"];

    [Fact]
    public void Decompile_WritesEveryDecompilableTypeAndReportsOnlyTheFailingOnes()
    {
        using var temp = TestTempDirectory.Create("isolating-decompiler-");
        var assembly = AssemblyTestHelper.EmitAssembly(temp, "Contoso.Faulty", Source);

        var result = Decompile(assembly, temp.GetPath("stage"), failing: true);

        Assert.False(result.IsComplete);
        Assert.Equal(["Contoso.Alpha/First.cs", "Contoso.Beta/Second.cs", "Contoso.Beta/Third.cs", "Global.cs",
            "Properties/AssemblyInfo.cs"], RelativeSources(result, temp.GetPath("stage")));
        Assert.NotNull(result.ProjectFilePath);
        Assert.True(File.Exists(result.ProjectFilePath));
        var failure = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.DecompilationFailed);
        Assert.True(failure.IsError);
        Assert.Contains(@"'Contoso.Alpha\Broken1.cs'", failure.Message, StringComparison.Ordinal);
        Assert.Contains(@"'Contoso.Beta\Broken2.cs'", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("First.cs", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.DecompiledFileEmptyOrInvalid);
        Assert.False(File.Exists(Path.Combine(temp.GetPath("stage"), "Contoso.Alpha", "Broken1.cs")));
    }

    [Fact]
    public void Decompile_RepeatedRunsProduceIdenticalFilesAndDiagnostics()
    {
        using var temp = TestTempDirectory.Create("isolating-decompiler-repeat-");
        var assembly = AssemblyTestHelper.EmitAssembly(temp, "Contoso.Faulty", Source);

        var runs = Enumerable.Range(0, 5).Select(index =>
        {
            var stage = temp.GetPath($"stage-{index}");
            var result = Decompile(assembly, stage, failing: true);
            var files = RelativeSources(result, stage)
                .Select(path => path + "=" + File.ReadAllText(Path.Combine(stage, path))).ToArray();
            return (Files: files, Messages: result.Diagnostics.Select(diagnostic => diagnostic.Code + diagnostic.Message).ToArray());
        }).ToArray();

        Assert.All(runs, run =>
        {
            Assert.Equal(runs[0].Files, run.Files);
            Assert.Equal(runs[0].Messages, run.Messages);
        });
    }

    [Fact]
    public void Decompile_WithoutFailuresWritesEveryTypeAndIsComplete()
    {
        using var temp = TestTempDirectory.Create("isolating-decompiler-success-");
        var assembly = AssemblyTestHelper.EmitAssembly(temp, "Contoso.Clean", Source);

        var result = Decompile(assembly, temp.GetPath("stage"), failing: false);

        Assert.True(result.IsComplete, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.Equal(AllFiles, RelativeSources(result, temp.GetPath("stage")));
    }

    private static DecompilationResult Decompile(string assembly, string stage, bool failing) =>
        new AssemblyDecompiler(new StubProjectDecompiler((staging, token) =>
        {
            Directory.CreateDirectory(staging);
            using var module = new PEFile(assembly, PEStreamOptions.PrefetchEntireImage);
            var resolver = new UniversalAssemblyResolver(assembly, throwOnError: false, targetFramework: null);
            new InjectedFailureDecompiler(resolver, failing ? ["Broken1", "Broken2"] : [], staging).Decompile(module, staging, token);
        })).Decompile(assembly, stage, [], CancellationToken.None);

    private static string[] RelativeSources(DecompilationResult result, string stage) =>
        result.SourcePaths.Select(path => Path.GetRelativePath(stage, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal).ToArray();

    /// <summary>Makes the decompilation of the named types fail the way an AST transform defect does.</summary>
    private sealed class InjectedFailureDecompiler(IAssemblyResolver resolver, string[] failingTypes, string publishedDirectory)
        : FaultIsolatingProjectDecompiler(new DecompilerSettings(), resolver, referenceClassifier: null, publishedDirectory)
    {
        protected override CSharpDecompiler CreateDecompiler(ICSharpCode.Decompiler.TypeSystem.DecompilerTypeSystem ts)
        {
            var decompiler = base.CreateDecompiler(ts);
            decompiler.AstTransforms.Add(new ThrowForTypes(failingTypes));
            return decompiler;
        }
    }

    private sealed class ThrowForTypes(string[] typeNames) : IAstTransform
    {
        public void Run(AstNode rootNode, TransformContext context)
        {
            if (rootNode.Descendants.OfType<TypeDeclaration>().Any(type => typeNames.Contains(type.Name)))
                throw new InvalidOperationException("Injected transform failure.");
        }
    }
}
