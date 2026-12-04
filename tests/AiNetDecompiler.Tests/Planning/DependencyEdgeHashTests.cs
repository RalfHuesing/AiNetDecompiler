using System.Security.Cryptography;
using AiNetDecompiler.Planning;

namespace AiNetDecompiler.Tests.Planning;

[Trait("Category", "Component")]
public sealed class DependencyEdgeHashTests
{
    [Fact]
    public void Plan_EdgeContentHashIsTheHashOfTheFileAtItsResolvedPathWhenSameIdentityFilesDiffer()
    {
        using var temp = TestTempDirectory.Create("export-edge-hash-");
        var sources = temp.CreateSubdirectory("sources");
        var variantA = AssemblyTestHelper.EmitAssembly(temp, "Shared", "namespace Contoso { public class Api { public int Read() => 1; } }");
        var root = AssemblyTestHelper.EmitAssembly(temp, "Root", "public class Root { public Contoso.Api Value = new(); }", variantA);
        File.Move(variantA, Path.Combine(sources, "Shared.dll"));
        File.Move(root, Path.Combine(sources, "Root.dll"));
        var variantB = AssemblyTestHelper.EmitAssembly(temp, "Shared", "namespace Contoso { public class Api { public int Read() => 2; } }");
        Directory.CreateDirectory(Path.Combine(sources, "other"));
        File.Move(variantB, Path.Combine(sources, "other", "Shared.dll"));
        Directory.CreateDirectory(Path.Combine(sources, "alias"));
        File.Copy(Path.Combine(sources, "Shared.dll"), Path.Combine(sources, "alias", "Shared.dll"));
        Assert.NotEqual(Sha256(Path.Combine(sources, "Shared.dll")), Sha256(Path.Combine(sources, "other", "Shared.dll")));

        var plan = ExportPlanner.Create(new(temp.GetPath("dump"), [sources]) { Includes = ["*.dll"] });

        Assert.Equal(2, plan.Assemblies.Count(item => item.Identity.Name == "Shared"));
        var rootItem = Assert.Single(plan.Assemblies, item => item.Identity.Name == "Root");
        var shared = Assert.Single(rootItem.DecompilationReferences, edge => edge.Name == "Shared");
        Assert.Equal(Sha256(Path.Combine(sources, "Shared.dll")), shared.ContentHash);
        foreach (var edge in plan.Assemblies.SelectMany(item => item.Closure.References.Concat(item.DecompilationReferences))
                     .Where(edge => edge.ResolvedPath is not null))
            Assert.Equal(Sha256(edge.ResolvedPath!), edge.ContentHash);
    }

    private static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
