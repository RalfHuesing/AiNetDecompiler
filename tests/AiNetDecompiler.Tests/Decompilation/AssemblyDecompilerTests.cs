using System.Globalization;
using System.Xml.Linq;
using AiNetDecompiler.Decompilation;
using AiNetDecompiler.Diagnostics;
using AiNetDecompiler.References;

namespace AiNetDecompiler.Tests.Decompilation;

[Trait("Category", "Component")]
public sealed class AssemblyDecompilerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Decompile_ConvertsNonfatalExceptionButPropagatesFatalException(bool fatal)
    {
        using var temp = TestTempDirectory.Create("assembly-decompile-failure-policy-");
        var path = AssemblyTestHelper.EmitAssembly(temp, "FailurePolicy", "public class Probe { }");
        var decompiler = new AssemblyDecompiler(new StubProjectDecompiler((_, _) =>
            throw (fatal ? new OutOfMemoryException("Fatal probe.") : new NotSupportedException("Unsupported decompiler construct."))));

        if (fatal)
        {
            Assert.Throws<OutOfMemoryException>(() => Decompile(decompiler, path, temp.GetPath("stage")));
            return;
        }

        var result = Decompile(decompiler, path, temp.GetPath("stage"));

        Assert.False(result.IsComplete);
        Assert.Empty(result.SourcePaths);
        Assert.Contains(result.Diagnostics, item => item.Code == DiagnosticCodes.DecompilationFailed
            && item.Message.Contains("Unsupported decompiler construct.", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, item => item.Code == DiagnosticCodes.DecompilationProjectMissing);
    }

    [Fact]
    public void Decompile_RecoversSyntaxInvalidAndEmptyGeneratedFilesAfterFailure()
    {
        using var temp = TestTempDirectory.Create("assembly-decompile-partial-output-");
        var path = AssemblyTestHelper.EmitAssembly(temp, "PartialOutput", "public class Probe { }");
        var decompiler = new AssemblyDecompiler(new StubProjectDecompiler((staging, _) =>
        {
            Directory.CreateDirectory(Path.Combine(staging, "Syntax"));
            Directory.CreateDirectory(Path.Combine(staging, "Empty"));
            File.WriteAllText(Path.Combine(staging, "PartialOutput.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(staging, "Syntax", "Duplicate.cs"), "public class Broken { void M() { int value = ref; } }");
            File.WriteAllText(Path.Combine(staging, "Empty", "Duplicate.cs"), string.Empty);
            throw new NotSupportedException("A later type could not be decompiled.");
        }));

        var result = Decompile(decompiler, path, temp.GetPath("stage"));

        Assert.False(result.IsComplete);
        Assert.Equal(2, result.SourcePaths.Count);
        Assert.EndsWith("PartialOutput.csproj", result.ProjectFilePath, StringComparison.Ordinal);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.DecompiledFileEmptyOrInvalid
            && diagnostic.Message.Contains("Syntax/Duplicate.cs", StringComparison.Ordinal)
            && diagnostic.Message.Contains("CS1525", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.DecompiledFileEmptyOrInvalid
            && diagnostic.Message.Contains("Empty/Duplicate.cs", StringComparison.Ordinal)
            && !diagnostic.IsError);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("later type", StringComparison.Ordinal));
    }

    [Fact]
    public void Decompile_ReportsSyntaxErrorsInEnglishRegardlessOfUiCulture()
    {
        using var temp = TestTempDirectory.Create("assembly-decompile-syntax-culture-");
        var path = AssemblyTestHelper.EmitAssembly(temp, "CultureOutput", "public class Probe { }");
        var decompiler = new AssemblyDecompiler(new StubProjectDecompiler((staging, _) =>
        {
            Directory.CreateDirectory(staging);
            File.WriteAllText(Path.Combine(staging, "CultureOutput.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(staging, "Broken.cs"), "public class Broken { void M() { int value = ref; } }");
        }));
        var original = CultureInfo.CurrentUICulture;
        DecompilationResult result;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("de-DE");
            result = Decompile(decompiler, path, temp.GetPath("stage"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }

        var diagnostic = Assert.Single(result.Diagnostics, item => item.Code == DiagnosticCodes.DecompiledFileEmptyOrInvalid);
        Assert.Contains("CS1525 Invalid expression term", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Decompile_LeavesManagedAssemblyBytesAndTimestampUnchanged()
    {
        using var temp = TestTempDirectory.Create("assembly-decompile-read-only-");
        var assemblyPath = AssemblyTestHelper.EmitAssembly(temp, "ReadOnlyProbe",
            "namespace Probe; public sealed class Value { public int Number => 42; }");
        var originalBytes = File.ReadAllBytes(assemblyPath);
        var originalTimestamp = File.GetLastWriteTimeUtc(assemblyPath);

        var result = Decompile(new AssemblyDecompiler(), assemblyPath, temp.GetPath("stage"));

        Assert.True(result.IsComplete, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.NotEmpty(result.SourcePaths);
        Assert.Equal(originalBytes, File.ReadAllBytes(assemblyPath));
        Assert.Equal(originalTimestamp, File.GetLastWriteTimeUtc(assemblyPath));
    }

    [Fact]
    public void Decompile_InvalidManagedImageReturnsDiagnostic()
    {
        using var temp = TestTempDirectory.Create("assembly-decompile-invalid-");
        var assemblyPath = temp.GetPath("invalid.dll");
        File.WriteAllBytes(assemblyPath, [0x4d, 0x5a, 0x00, 0x01]);

        var result = Decompile(new AssemblyDecompiler(), assemblyPath, temp.GetPath("stage"));

        Assert.False(result.IsComplete);
        Assert.Empty(result.SourcePaths);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.IsError);
    }

    [Fact]
    public void Decompile_NativePeReturnsManagedAssemblyDiagnostic()
    {
        using var temp = TestTempDirectory.Create("assembly-decompile-native-");
        var assemblyPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "kernel32.dll");
        Assert.True(File.Exists(assemblyPath));

        var result = Decompile(new AssemblyDecompiler(), assemblyPath, temp.GetPath("stage"));

        Assert.False(result.IsComplete);
        Assert.Empty(result.SourcePaths);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Message.Contains("managed .NET .dll or .exe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Decompile_CallerCancellationIsPropagated()
    {
        using var temp = TestTempDirectory.Create("assembly-decompile-cancelled-");
        var assemblyPath = AssemblyTestHelper.EmitAssembly(temp, "CancelledProbe", "namespace Probe; public sealed class Value { }");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => new AssemblyDecompiler().Decompile(assemblyPath,
            temp.GetPath("stage"), [], cancellation.Token));
    }

    [Fact]
    public void Decompile_CallerCancellationDuringDecompilationIsPropagated()
    {
        using var temp = TestTempDirectory.Create("assembly-decompile-cancelled-running-");
        var assemblyPath = AssemblyTestHelper.EmitAssembly(temp, "CancelledRunningProbe", "namespace Probe; public sealed class Value { }");
        using var cancellation = new CancellationTokenSource();
        var decompiler = new AssemblyDecompiler(new StubProjectDecompiler((_, token) =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
        }));

        Assert.ThrowsAny<OperationCanceledException>(() => decompiler.Decompile(assemblyPath, temp.GetPath("stage"),
            [], cancellation.Token));
    }

    [Fact]
    public void Decompile_TimeoutDoesNotReadPartialStagingOutput()
    {
        using var temp = TestTempDirectory.Create("assembly-decompile-timeout-partial-");
        var assemblyPath = AssemblyTestHelper.EmitAssembly(temp, "TimeoutPartialProbe", "namespace Probe; public sealed class Value { }");
        var stage = temp.GetPath("stage");
        var decompiler = new AssemblyDecompiler(new StubProjectDecompiler((staging, token) =>
        {
            Directory.CreateDirectory(staging);
            File.WriteAllText(Path.Combine(staging, "partial.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(staging, "partial.cs"), "namespace Probe; public sealed class Partial { }");
            token.WaitHandle.WaitOne();
            token.ThrowIfCancellationRequested();
        }), TimeSpan.FromMilliseconds(50));

        var result = Decompile(decompiler, assemblyPath, stage);

        Assert.False(result.IsComplete);
        Assert.Empty(result.SourcePaths);
        Assert.Null(result.ProjectFilePath);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.DecompilationTimedOut, diagnostic.Code);
        Assert.Contains("configured timeout", diagnostic.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(stage, "partial.cs")));
    }

    [Fact]
    public void CurrentDecompilerVersion_MatchesThePinnedDecompilerPackage()
    {
        var packages = XDocument.Load(Path.Combine(SolutionRootLocator.Find(), "Directory.Packages.props"));
        var pinned = packages.Descendants("PackageVersion")
            .Single(element => element.Attribute("Include")?.Value == "ICSharpCode.Decompiler").Attribute("Version")?.Value;

        Assert.Equal(pinned, AssemblyDecompiler.CurrentDecompilerVersion);
    }

    [Fact]
    public void Decompile_ResolvesEnumConstantThroughProvenReferenceInAnotherDirectory()
    {
        using var libraryDirectory = TestTempDirectory.Create("assembly-decompile-library-");
        using var rootDirectory = TestTempDirectory.Create("assembly-decompile-root-");
        var library = AssemblyTestHelper.EmitAssembly(libraryDirectory, "ModeLibrary",
            "namespace Modes; public enum Mode { First = 1, Second = 2 }");
        var root = AssemblyTestHelper.EmitAssembly(rootDirectory, "ModeConsumer",
            "public static class Consumer { public static Modes.Mode Pick() => Modes.Mode.Second; }", library);
        var closure = new AssemblyReferenceResolver().Resolve(root);
        var proven = closure.References
            .Select(reference => reference.Name == "ModeLibrary"
                ? reference with { Resolved = true, ResolvedPath = library, ContentHash = AssemblyFingerprintCalculator.Create(library).Sha256 }
                : reference)
            .ToArray();

        var result = new AssemblyDecompiler().Decompile(root, rootDirectory.GetPath("stage"),
            proven, CancellationToken.None);

        Assert.True(result.IsComplete, string.Join(Environment.NewLine, result.Diagnostics));
        var consumer = Assert.Single(result.SourcePaths, path => Path.GetFileName(path) == "Consumer.cs");
        Assert.Contains("Mode.Second", File.ReadAllText(consumer), StringComparison.Ordinal);

        var unresolved = new AssemblyDecompiler().Decompile(root, rootDirectory.GetPath("stage-unresolved"),
            closure.References, CancellationToken.None);
        var unresolvedConsumer = Assert.Single(unresolved.SourcePaths, path => Path.GetFileName(path) == "Consumer.cs");
        Assert.DoesNotContain("Mode.Second", File.ReadAllText(unresolvedConsumer), StringComparison.Ordinal);
    }

    private static DecompilationResult Decompile(AssemblyDecompiler decompiler, string assemblyPath, string stagingDirectory) =>
        decompiler.Decompile(assemblyPath, stagingDirectory, [], CancellationToken.None);
}
