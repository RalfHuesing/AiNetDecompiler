using AiNetDecompiler.Diagnostics;
using AiNetDecompiler.References;

namespace AiNetDecompiler.Tests.References;

[Trait("Category", "Component")]
public sealed class AssemblyFingerprintAndReferenceTests
{
    [Fact]
    public void Create_ValidDll_ReturnsSha256OfFileContent()
    {
        using var temp = TestTempDirectory.Create("assembly-fingerprint-");
        var assemblyPath = AssemblyTestHelper.EmitAssembly(temp, "FingerprintProbe",
            "namespace Probe; public sealed class Value { }");

        var fingerprint = AssemblyFingerprintCalculator.Create(assemblyPath);

        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(assemblyPath))),
            fingerprint.Sha256);
    }

    [Fact]
    public void Create_MissingFile_ThrowsFileNotFound()
    {
        using var temp = TestTempDirectory.Create("assembly-fingerprint-missing-");

        Assert.Throws<FileNotFoundException>(() => AssemblyFingerprintCalculator.Create(temp.GetPath("absent.dll")));
    }

    [Fact]
    public void TryCreate_ValidDll_ReturnsFingerprintWithoutDiagnostic()
    {
        using var temp = TestTempDirectory.Create("assembly-fingerprint-try-");
        var assemblyPath = AssemblyTestHelper.EmitAssembly(temp, "TryFingerprintProbe",
            "namespace Probe; public sealed class Value { }");

        Assert.True(AssemblyFingerprintCalculator.TryCreate(assemblyPath, out var fingerprint, out var diagnostic));

        Assert.Equal(AssemblyFingerprintCalculator.Create(assemblyPath), fingerprint);
        Assert.Null(diagnostic);
    }

    [Fact]
    public void TryCreate_MissingFile_ReturnsFalseWithErrorDiagnostic()
    {
        using var temp = TestTempDirectory.Create("assembly-fingerprint-try-missing-");

        var result = AssemblyFingerprintCalculator.TryCreate(temp.GetPath("absent.dll"), out var fingerprint, out var diagnostic);

        Assert.False(result);
        Assert.Null(fingerprint);
        Assert.Equal(AssemblyDiagnosticSeverity.Error, diagnostic?.Severity);
        Assert.Equal(DiagnosticCodes.FingerprintFailed, diagnostic?.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void TryCreate_EmptyPath_ReturnsFalseWithPathMissingDiagnostic(string? path)
    {
        var result = AssemblyFingerprintCalculator.TryCreate(path, out var fingerprint, out var diagnostic);

        Assert.False(result);
        Assert.Null(fingerprint);
        Assert.Equal(AssemblyDiagnosticSeverity.Error, diagnostic?.Severity);
        Assert.Equal(DiagnosticCodes.AssemblyPathMissing, diagnostic?.Code);
    }

    [Fact]
    public void Resolve_ValidDll_ReturnsIdentityAndReferences()
    {
        using var temp = TestTempDirectory.Create("assembly-reference-resolver-");
        var assemblyPath = AssemblyTestHelper.EmitAssembly(temp, "ReferenceProbe",
            "namespace Probe; public sealed class Ref { }");

        var result = new AssemblyReferenceResolver().Resolve(assemblyPath);

        Assert.Equal("ReferenceProbe", result.Identity?.Name);
        Assert.NotEmpty(result.References);
    }

    [Fact]
    public void Resolve_TraversesRootToBToCReferenceClosure()
    {
        using var temp = TestTempDirectory.Create("assembly-reference-closure-");
        var leaf = AssemblyTestHelper.EmitAssembly(temp, "ClosureLeaf", "namespace Closure.Leaf; public sealed class C { }");
        var middle = AssemblyTestHelper.EmitAssembly(temp, "ClosureMiddle",
            "namespace Closure.Middle; public sealed class B { public Closure.Leaf.C? Value; }", leaf);
        var root = AssemblyTestHelper.EmitAssembly(temp, "ClosureRoot",
            "namespace Closure.Root; public sealed class A { public Closure.Middle.B? Value; }", middle);

        var resolution = new AssemblyReferenceResolver().Resolve(root);

        var referenceC = Assert.Single(resolution.References, reference => reference.Name == "ClosureLeaf");
        Assert.True(referenceC.Resolved);
        Assert.Equal(Path.GetFullPath(leaf), Path.GetFullPath(referenceC.ResolvedPath ?? ""));
        Assert.Equal(2, referenceC.Depth);
    }

    [Fact]
    public void Resolve_DoesNotAcceptSameNamedAssemblyWithDifferentVersion()
    {
        using var versionOne = TestTempDirectory.Create("assembly-reference-version-one-");
        using var versionTwo = TestTempDirectory.Create("assembly-reference-version-two-");
        using var consumerDirectory = TestTempDirectory.Create("assembly-reference-version-consumer-");
        var expected = AssemblyTestHelper.EmitAssembly(versionOne, "VersionedDependency", """
            [assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
            namespace Versioned; public sealed class Api { }
            """);
        var unexpected = AssemblyTestHelper.EmitAssembly(versionTwo, "VersionedDependency", """
            [assembly: System.Reflection.AssemblyVersion("2.0.0.0")]
            namespace Versioned; public sealed class Api { }
            """);
        var root = AssemblyTestHelper.EmitAssembly(consumerDirectory, "VersionedConsumer",
            "public sealed class Consumer { public Versioned.Api? Value; }", expected);
        File.Copy(unexpected, consumerDirectory.GetPath("VersionedDependency.dll"));

        var result = new AssemblyReferenceResolver().Resolve(root);

        var dependency = Assert.Single(result.References, reference => reference.Name == "VersionedDependency");
        Assert.False(dependency.Resolved);
        Assert.Equal("version_mismatch", dependency.ResolutionState);
        Assert.Null(dependency.ResolvedPath);
    }

    [Fact]
    public void IdentityMatches_RejectsDifferentPublicKeyToken()
    {
        var expected = new AssemblyReferenceDto("SignedDependency", "1.2.3.4", "neutral", true)
        {
            PublicKeyToken = "0011223344556677",
        };
        var actual = new AssemblyIdentityDto("SignedDependency", "1.2.3.4", "neutral", "8899AABBCCDDEEFF");

        Assert.False(AssemblyReferenceResolver.IdentityMatches(expected, actual));
    }

    [Fact]
    public void IdentityMatches_AcceptsEqualIdentityIgnoringCaseOfNameAndToken()
    {
        var expected = new AssemblyReferenceDto("SignedDependency", "1.2.3.4", "neutral", true)
        {
            PublicKeyToken = "00aabbccddeeff11",
        };
        var actual = new AssemblyIdentityDto("signeddependency", "1.2.3.4", "neutral", "00AABBCCDDEEFF11");

        Assert.True(AssemblyReferenceResolver.IdentityMatches(expected, actual));
    }

    [Fact]
    public void Resolve_ReportsReferenceDepthBoundary()
    {
        using var temp = TestTempDirectory.Create("assembly-reference-depth-boundary-");
        var dependency = AssemblyTestHelper.EmitAssembly(temp, "DepthNode00", "namespace Depth; public sealed class Node00 { }");
        for (var index = 1; index <= AssemblyReferenceResolver.MaxReferenceDepth + 2; index++)
        {
            dependency = AssemblyTestHelper.EmitAssembly(temp, $"DepthNode{index:D2}",
                $"namespace Depth; public sealed class Node{index:D2} {{ public Node{index - 1:D2}? Value; }}", dependency);
        }

        var result = new AssemblyReferenceResolver().Resolve(dependency);

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.ReferenceBoundary);
        Assert.Contains(result.References, reference => reference.ResolutionState == "depth_limit");
        Assert.False(result.IsComplete);
    }

    [Fact]
    public void Resolve_MissingFile_ReturnsErrorDiagnostic()
    {
        using var temp = TestTempDirectory.Create("assembly-reference-missing-file-");

        var result = new AssemblyReferenceResolver().Resolve(temp.GetPath("absent.dll"));

        Assert.False(result.IsComplete);
        Assert.Null(result.Identity);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Severity == AssemblyDiagnosticSeverity.Error);
    }

    [Fact]
    public void Resolve_NativeFile_ReportsMissingMetadataAndManagedRequirement()
    {
        using var temp = TestTempDirectory.Create("assembly-reference-native-");
        var nativePath = temp.GetPath("native.dll");
        File.WriteAllBytes(nativePath, [0x4d, 0x5a, 0x00, 0x01]);

        var result = new AssemblyReferenceResolver().Resolve(nativePath);

        Assert.False(result.IsComplete);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(AssemblyDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("managed .NET .dll or .exe", diagnostic.Message, StringComparison.Ordinal);
    }
}
