using System.Text.Json;
using System.Xml.Linq;
using AiNetDecompiler.Decompilation;
using AiNetDecompiler.Output;
using AiNetDecompiler.Planning;
using AiNetDecompiler.References;
using static AiNetDecompiler.Tests.Output.ExportRunnerHarness;

namespace AiNetDecompiler.Tests.Output;

[Trait("Category", "Component")]
public sealed class ChildProjectReferenceTests
{
    [Fact]
    public async Task Runner_WritesHintPathsRelativeToTheNestedPublishedChildAndOmitsRuntimeOnes()
    {
        using var temp = TestTempDirectory.Create("export-hint-paths-");
        var library = AssemblyTestHelper.EmitAssembly(temp, "ContosoLibrary", "namespace Contoso; public class Api { public int Read() => 42; }");
        var root = AssemblyTestHelper.EmitAssembly(temp, "ContosoRoot",
            "public class Root { public Contoso.Api Value = new(); }", library);
        var planned = ExportPlanner.Create(new(temp.GetPath("dump"), [root]));
        var nested = Path.Combine(planned.OutputDirectory, "Vendor", "Group", "Subgroup", "ContosoRoot.dll");
        var plan = planned with
        {
            Assemblies = planned.Assemblies.Select(item => item.SourcePath == root
                ? item with { ChildPath = nested, ChildRelativePath = Path.GetRelativePath(planned.OutputDirectory, nested) }
                : item).ToArray(),
        };

        await RunAsync(plan, expectedExitCode: 0);

        var project = XDocument.Load(Assert.Single(Directory.GetFiles(nested, "*.csproj")));
        var hint = Assert.Single(HintPaths(project, "ContosoLibrary"));
        Assert.False(Path.IsPathRooted(hint));
        Assert.Equal(library, Path.GetFullPath(Path.Combine(nested, hint)));
        var runtimeReference = Assert.Single(project.Descendants("Reference"), reference => (string?)reference.Attribute("Include") == "System.Private.CoreLib");
        Assert.Null(runtimeReference.Element("HintPath"));

        using var dependencies = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(nested, "dependencies.json")));
        var runtimeEdge = Assert.Single(dependencies.RootElement.GetProperty("filteredEdges").EnumerateArray(),
            edge => edge.GetProperty("reference").GetProperty("name").GetString() == "System.Private.CoreLib")
            .GetProperty("reference");
        Assert.Equal("runtime", runtimeEdge.GetProperty("resolutionProvenance").GetString());
        Assert.Equal("resolved", runtimeEdge.GetProperty("resolutionState").GetString());
        Assert.Equal(JsonValueKind.Null, runtimeEdge.GetProperty("resolvedPath").ValueKind);
        Assert.Equal(JsonValueKind.Null, runtimeEdge.GetProperty("contentHash").ValueKind);
    }

    [Fact]
    public void WriteManifest_NullsPathAndHashOnlyForRuntimeProvenanceEdges()
    {
        using var temp = TestTempDirectory.Create("manifest-runtime-edges-");
        var stage = temp.CreateSubdirectory("stage");
        var identity = new AssemblyIdentity("Contoso.Root", "1.0.0.0", "neutral", "");
        AssemblyReferenceEdge Edge(string name, string provenance) =>
            new(name, "4.0.0.0", "neutral", true, Path.Combine(temp.DirectoryPath, name + ".dll"),
                ContentHash: new string('A', 64), SourceAssemblyPath: temp.GetPath("Contoso.Root.dll"), ResolutionProvenance: provenance);
        var item = new PlannedAssembly(temp.GetPath("Contoso.Root.dll"), temp.GetPath(Path.Combine("dump", "Contoso.Root.dll")), identity, true,
            new AssemblyReferenceClosure(identity, [], []),
            [new(Edge("Contoso.Runtime", "runtime"), "prefix:Contoso."), new(Edge("Contoso.Local", "adjacent"), "prefix:Contoso.")]);
        File.WriteAllText(Path.Combine(stage, "Contoso.Root.csproj"), "<Project />");
        var result = new AssemblyProjectExportResult(true, "Contoso.Root.csproj", ["a.cs"], new string('B', 64), "test", []);

        ChildArtifactWriter.WriteManifest(item, stage, result, "run", AssemblyState.Complete, new Dictionary<string, string>());

        using var dependencies = JsonDocument.Parse(File.ReadAllText(Path.Combine(stage, "dependencies.json")));
        var edges = dependencies.RootElement.GetProperty("filteredEdges").EnumerateArray()
            .ToDictionary(edge => edge.GetProperty("reference").GetProperty("name").GetString()!, edge => edge.GetProperty("reference"));
        Assert.Equal(JsonValueKind.Null, edges["Contoso.Runtime"].GetProperty("resolvedPath").ValueKind);
        Assert.Equal(JsonValueKind.Null, edges["Contoso.Runtime"].GetProperty("contentHash").ValueKind);
        Assert.Equal("runtime", edges["Contoso.Runtime"].GetProperty("resolutionProvenance").GetString());
        Assert.Equal(item.FilteredReferences[1].Reference.ResolvedPath, edges["Contoso.Local"].GetProperty("resolvedPath").GetString());
        Assert.Equal(new string('A', 64), edges["Contoso.Local"].GetProperty("contentHash").GetString());
        Assert.Equal(temp.GetPath("Contoso.Root.dll"), edges["Contoso.Runtime"].GetProperty("sourceAssemblyPath").GetString());
    }

    private static IEnumerable<string> HintPaths(XDocument project, string reference) =>
        project.Descendants("Reference").Where(element => (string?)element.Attribute("Include") == reference)
            .Select(element => element.Element("HintPath")?.Value).OfType<string>();
}
