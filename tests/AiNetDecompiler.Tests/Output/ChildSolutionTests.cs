using AiNetDecompiler.Output;
using AiNetDecompiler.References;

namespace AiNetDecompiler.Tests.Output;

[Trait("Category", "Component")]
public sealed class ChildSolutionTests
{
    private static readonly AssemblyIdentity Identity = new("Contoso.Root", "1.0.0.0", "neutral", "");
    private static readonly string Hash = new('A', 64);

    [Fact]
    public void WriteSolution_SameInputYieldsIdenticalBytes()
    {
        using var temp = TestTempDirectory.Create("solution-same-");

        var first = Write(temp, "first", Identity, Hash);
        var second = Write(temp, "second", Identity, Hash);

        Assert.Equal(first, second);
    }

    [Fact]
    public void WriteSolution_DifferentContentHashOrIdentityYieldsDifferentProjectGuid()
    {
        using var temp = TestTempDirectory.Create("solution-different-");

        var baseline = Write(temp, "baseline", Identity, Hash);
        var otherHash = Write(temp, "hash", Identity, new string('B', 64));
        var otherVersion = Write(temp, "version", Identity with { Version = "2.0.0.0" }, Hash);

        Assert.Equal(3, new[] { baseline, otherHash, otherVersion }.Distinct().Count());
        Assert.Matches(@"""\{[0-9A-F]{8}-[0-9A-F]{4}-8[0-9A-F]{3}-[89AB][0-9A-F]{3}-[0-9A-F]{12}\}""\r\n", baseline);
    }

    private static string Write(TestTempDirectory temp, string name, AssemblyIdentity identity, string contentHash)
    {
        var stage = temp.CreateSubdirectory(name);
        File.WriteAllText(Path.Combine(stage, "Contoso.Root.csproj"), "<Project />");
        ChildArtifactWriter.WriteSolution(stage, "Contoso.Root.csproj", identity, contentHash);
        return File.ReadAllText(Path.Combine(stage, "Contoso.Root.sln"));
    }
}
