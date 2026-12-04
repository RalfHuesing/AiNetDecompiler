using AiNetDecompiler.Decompilation;
using AiNetDecompiler.References;
using ICSharpCode.Decompiler.Metadata;

namespace AiNetDecompiler.Tests.Decompilation;

[Trait("Category", "Unit")]
public sealed class HintPathReferenceClassifierTests
{
    [Theory]
    [InlineData(@"C:\lib\Contoso.dll", @"C:\dump\child", false)]
    [InlineData(@"c:\lib\Contoso.dll", @"C:\dump\child", false)]
    [InlineData(@"D:\lib\Contoso.dll", @"C:\dump\child", true)]
    [InlineData(@"\\server\share\Contoso.dll", @"C:\dump\child", true)]
    [InlineData(@"\\server\share\lib\Contoso.dll", @"\\server\share\dump\child", false)]
    [InlineData(@"\\server\other\Contoso.dll", @"\\server\share\dump\child", true)]
    public void OmitsHintPath_IsTrueOnlyWhenThePathHasADifferentRootThanThePublishedChild(string referencePath, string published, bool omitted)
    {
        Assert.Equal(omitted, HintPathReferenceClassifier.OmitsHintPath(Edge(referencePath), published));
    }

    [Fact]
    public void OmitsHintPath_AlwaysOmitsRuntimeReferencesAndKeepsUnresolvedOnes()
    {
        Assert.True(HintPathReferenceClassifier.OmitsHintPath(
            Edge(@"C:\lib\Contoso.dll") with { ResolutionProvenance = AssemblyReferenceEdge.RuntimeProvenance }, @"C:\dump\child"));
        Assert.False(HintPathReferenceClassifier.OmitsHintPath(Edge(null), @"C:\dump\child"));
    }

    [Fact]
    public void IsGacAssembly_ReportsOnlyTheReferencesWithoutAPortableHintPath()
    {
        var classifier = new HintPathReferenceClassifier([Edge(@"D:\lib\Contoso.dll"), Edge(@"C:\lib\Other.dll", "Other")], @"C:\dump\child");

        Assert.True(classifier.IsGacAssembly(new Reference("Contoso")));
        Assert.False(classifier.IsGacAssembly(new Reference("Other")));
    }

    private sealed record Reference(string Name) : IAssemblyReference
    {
        public string FullName => Name + ", Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
        public Version Version { get; } = new(1, 0, 0, 0);
        public string? Culture => null;
        public byte[]? PublicKeyToken => null;
        public bool IsWindowsRuntime => false;
        public bool IsRetargetable => false;
    }

    private static AssemblyReferenceEdge Edge(string? resolvedPath, string name = "Contoso") =>
        new(name, "1.0.0.0", "neutral", resolvedPath is not null, resolvedPath);
}
