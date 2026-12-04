using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using AiNetDecompiler.Decompilation;
using AiNetDecompiler.Diagnostics;
using AiNetDecompiler.References;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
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
        Assert.Contains("'Contoso.Alpha/Broken1.cs'", failure.Message, StringComparison.Ordinal);
        Assert.Contains("'Contoso.Beta/Broken2.cs'", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\\', failure.Message);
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

    [Fact]
    public void Decompile_ReportsAnUnwritableAssemblyInfoAndStillWritesTheRest()
    {
        using var temp = TestTempDirectory.Create("isolating-decompiler-assemblyinfo-");
        var assembly = AssemblyTestHelper.EmitAssembly(temp, "Contoso.Info", "public class Probe { }");
        var stage = temp.GetPath("stage");
        Directory.CreateDirectory(Path.Combine(stage, "Properties", "AssemblyInfo.cs"));

        var result = new AssemblyDecompiler(new IcSharpProjectDecompiler()).Decompile(assembly, stage, [], CancellationToken.None);

        Assert.False(result.IsComplete);
        var failure = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.DecompilationFailed);
        Assert.True(failure.IsError);
        Assert.Contains("Error decompiling the module and assembly attributes", failure.Message, StringComparison.Ordinal);
        Assert.Equal(["Probe.cs"], RelativeSources(result, stage));
        Assert.NotNull(result.ProjectFilePath);
        Assert.True(File.Exists(result.ProjectFilePath));
    }

    [Fact]
    public void Decompile_ReportsAnUnwritableEmbeddedResourceAndStillWritesTheRest()
    {
        using var temp = TestTempDirectory.Create("isolating-decompiler-resource-");
        var assembly = AssemblyTestHelper.EmitAssemblyWithEmbeddedResource(temp, "Contoso.Data", "public class Probe { }",
            "notes.txt", [1, 2, 3]);
        var stage = temp.GetPath("stage");
        Directory.CreateDirectory(Path.Combine(stage, "notes.txt"));

        var result = new AssemblyDecompiler(new IcSharpProjectDecompiler()).Decompile(assembly, stage, [], CancellationToken.None);

        Assert.False(result.IsComplete);
        var failure = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.DecompilationFailed);
        Assert.True(failure.IsError);
        Assert.Contains("Error writing resource 'notes.txt'", failure.Message, StringComparison.Ordinal);
        Assert.Equal(["Probe.cs", "Properties/AssemblyInfo.cs"], RelativeSources(result, stage));
        Assert.NotNull(result.ProjectFilePath);
        Assert.True(File.Exists(result.ProjectFilePath));
    }

    [Fact]
    public void Decompile_WritesTheSameProjectAsTheBaseClassWhenNothingFails()
    {
        using var temp = TestTempDirectory.Create("isolating-decompiler-parity-");
        var library = AssemblyTestHelper.EmitAssembly(temp, "Contoso.Library", "namespace Contoso.Lib; public class Api { public int Read() => 42; }");
        var assembly = AssemblyTestHelper.EmitAssembly(temp, "Contoso.Parity", ParitySource, library);
        var settings = new DecompilerSettings { RemoveDeadCode = true, YieldReturn = true, AsyncAwait = true };
        var plainStage = temp.GetPath("plain");
        var isolatingStage = temp.GetPath("isolating");
        var published = temp.GetPath(Path.Combine("published", "nested", "child"));
        Directory.CreateDirectory(plainStage);
        Directory.CreateDirectory(isolatingStage);

        var references = new AssemblyReferenceResolver().Resolve(assembly).References
            .Select(reference => reference.Name == "Contoso.Library" ? reference with { Resolved = true, ResolvedPath = library } : reference)
            .ToArray();

        using (var module = new PEFile(assembly, PEStreamOptions.PrefetchEntireImage))
        using (var resolver = ProvenResolver(assembly, references))
        {
            var plain = new WholeProjectDecompiler(settings, resolver, projectWriter: null, assemblyReferenceClassifier: null,
                debugInfoProvider: null);
            plain.DecompileProject(module, plainStage);
            Assert.Empty(plain.Errors);
        }

        using (var module = new PEFile(assembly, PEStreamOptions.PrefetchEntireImage))
        using (var resolver = ProvenResolver(assembly, references))
        {
            new FaultIsolatingProjectDecompiler(settings, resolver, referenceClassifier: null, published)
                .Decompile(module, isolatingStage, CancellationToken.None);
        }

        var plainFiles = RelativeFiles(plainStage);
        Assert.Equal(plainFiles, RelativeFiles(isolatingStage));
        Assert.Contains("Contoso.Core/Engine.cs", plainFiles);
        foreach (var file in plainFiles.Where(file => !file.EndsWith(".csproj", StringComparison.Ordinal)))
            Assert.Equal(File.ReadAllText(Path.Combine(plainStage, file)), File.ReadAllText(Path.Combine(isolatingStage, file)));

        var plainProject = ProjectWithoutHintPaths(plainStage, plainStage, out var plainHints);
        var isolatingProject = ProjectWithoutHintPaths(isolatingStage, published, out var isolatingHints);
        Assert.Equal(plainProject, isolatingProject);
        Assert.Contains(isolatingHints, hint => hint.Reference == "Contoso.Library" && hint.Path == library);
        Assert.Equal(plainHints, isolatingHints);
    }

    [Fact]
    public void Decompile_WritesTheVisualBasicAnonymousDelegateThatDecompiledCodeReferences()
    {
        using var temp = TestTempDirectory.Create("isolating-decompiler-vb-delegate-");
        var assembly = AssemblyTestHelper.EmitVisualBasicAssembly(temp, "Contoso.Basic", VisualBasicSource);
        var stage = temp.GetPath("stage");

        var result = new AssemblyDecompiler(new IcSharpProjectDecompiler()).Decompile(assembly, stage, [], CancellationToken.None);

        Assert.Empty(result.Diagnostics);
        var delegateFile = Assert.Single(RelativeSources(result, stage), path => path.StartsWith("VB-", StringComparison.Ordinal));
        var text = File.ReadAllText(Path.Combine(stage, delegateFile));
        Assert.Contains("delegate", text, StringComparison.Ordinal);
        Assert.Contains("AnonymousDelegate_0", text, StringComparison.Ordinal);
        Assert.Contains("AnonymousDelegate_0", File.ReadAllText(Path.Combine(stage, "Contoso", "Probe.cs")), StringComparison.Ordinal);
    }

    private const string VisualBasicSource = """
        Namespace Contoso
            Public Class Probe
                Public Function Run() As Integer
                    Dim callback = Function() 42
                    Return callback()
                End Function
            End Class
        End Namespace
        """;

    [Fact]
    public void DecompileProject_CallerCancellationPropagatesAsCancellation()
    {
        using var temp = TestTempDirectory.Create("isolating-decompiler-cancelled-");
        var assembly = AssemblyTestHelper.EmitAssembly(temp, "Contoso.Cancelled", Source);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => new IcSharpProjectDecompiler().DecompileProject(assembly, [],
            temp.GetPath("stage"), temp.GetPath("published"), cancellation.Token));
    }

    [Fact]
    public void Decompile_ExpiredTimeoutIsReportedAsTimeoutNotAsFileFailures()
    {
        using var temp = TestTempDirectory.Create("isolating-decompiler-timeout-");
        var assembly = AssemblyTestHelper.EmitAssembly(temp, "Contoso.Timeout", Source);

        var result = new AssemblyDecompiler(new IcSharpProjectDecompiler(), TimeSpan.Zero)
            .Decompile(assembly, temp.GetPath("stage"), [], CancellationToken.None);

        Assert.False(result.IsComplete);
        Assert.Empty(result.SourcePaths);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.DecompilationTimedOut, diagnostic.Code);
    }

    private const string ParitySource = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        namespace Contoso.Core
        {
            public class Engine<T> where T : class
            {
                private readonly List<T> items = new();
                public int CountMatching(Func<T, bool> predicate, int limit)
                {
                    var captured = limit;
                    Func<T, bool> check = item => predicate(item) && captured > 0;
                    var count = 0;
                    foreach (var item in items) if (check(item)) count++;
                    return count;
                }
                public async Task<int> RunAsync(int count) { await Task.Delay(1); return count + new Contoso.Lib.Api().Read(); }
                public IEnumerable<int> Numbers() { for (var index = 0; index < 3; index++) yield return index; }
                public class Nested { public Contoso.Util.Helper Helper = new(); }
            }
            public enum Mode { First, Second }
        }
        namespace Contoso.Util
        {
            public class Helper { public static string Name => "helper"; }
            public interface IThing { }
        }
        public class GlobalType : Contoso.Util.IThing { }
        """;

    private static ProvenAssemblyDecompilerResolver ProvenResolver(string assembly, AssemblyReferenceEdge[] references) =>
        new(new UniversalAssemblyResolver(assembly, throwOnError: false, targetFramework: null), references);

    private static string[] RelativeFiles(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();

    /// <summary>The project file with every <c>HintPath</c> removed, plus the hints resolved against the directory they are relative to.</summary>
    private static string ProjectWithoutHintPaths(string stage, string relativeTo, out (string Reference, string Path)[] hints)
    {
        var project = XDocument.Load(Assert.Single(Directory.GetFiles(stage, "*.csproj")));
        var hintElements = project.Descendants("HintPath").ToList();
        hints = hintElements.Select(hint => (hint.Parent?.Attribute("Include")?.Value ?? "", Path.GetFullPath(Path.Combine(relativeTo, hint.Value))))
            .Order().ToArray();
        foreach (var hint in hintElements) hint.Remove();
        return project.ToString();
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
