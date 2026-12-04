using System.Reflection.PortableExecutable;
using System.Text;
using AiNetDecompiler.Decompilation;

namespace AiNetDecompiler.Tests.Decompilation;

[Trait("Category", "Component")]
public sealed class PortablePdbDecompilationTests
{
    private const string Source = """
        namespace Contoso.Orders;
        public class Report
        {
            public int Summarize(int[] values)
            {
                var runningTotal = 0;
                foreach (var amount in values) runningTotal += amount;
                var averageValue = values.Length == 0 ? 0 : runningTotal / values.Length;
                if (averageValue > 100) averageValue = 100;
                return averageValue;
            }
        }
        """;

    // Same shape and local count as Source, different local names.
    private const string OtherSource = """
        namespace Contoso.Orders;
        public class Report
        {
            public int Summarize(int[] values)
            {
                var balance = 0;
                foreach (var entry in values) balance += entry;
                var meanBalance = values.Length == 0 ? 0 : balance / values.Length;
                if (meanBalance > 100) meanBalance = 100;
                return meanBalance;
            }
        }
        """;

    private static readonly string[] SourceNames = ["runningTotal", "amount", "averageValue"];

    [Fact]
    public void Decompile_SidecarPortablePdbRestoresLocalNamesAndLeavesInputsUntouched()
    {
        using var temp = TestTempDirectory.Create("pdb-sidecar-");
        var assembly = AssemblyTestHelper.EmitAssemblyWithPortablePdb(temp, "Contoso.Orders", Source, embedded: false);
        var pdbPath = Path.ChangeExtension(assembly, ".pdb");
        var assemblyBytes = File.ReadAllBytes(assembly);
        var pdbBytes = File.ReadAllBytes(pdbPath);

        var text = Decompile(assembly, temp.GetPath("stage"));

        foreach (var name in SourceNames) Assert.Contains(name, text, StringComparison.Ordinal);
        Assert.Equal(assemblyBytes, File.ReadAllBytes(assembly));
        Assert.Equal(pdbBytes, File.ReadAllBytes(pdbPath));
        File.Delete(pdbPath);
        Assert.False(File.Exists(pdbPath));
    }

    [Fact]
    public void Decompile_EmbeddedPortablePdbRestoresLocalNames()
    {
        using var temp = TestTempDirectory.Create("pdb-embedded-");
        var assembly = AssemblyTestHelper.EmitAssemblyWithPortablePdb(temp, "Contoso.Orders", Source, embedded: true);

        var text = Decompile(assembly, temp.GetPath("stage"));

        Assert.False(File.Exists(Path.ChangeExtension(assembly, ".pdb")));
        foreach (var name in SourceNames) Assert.Contains(name, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Decompile_WithoutPdbKeepsGeneratedNames()
    {
        using var temp = TestTempDirectory.Create("pdb-none-");
        var assembly = AssemblyTestHelper.EmitAssemblyWithPortablePdb(temp, "Contoso.Orders", Source, embedded: false);
        File.Delete(Path.ChangeExtension(assembly, ".pdb"));

        var text = Decompile(assembly, temp.GetPath("stage"));

        foreach (var name in SourceNames) Assert.DoesNotContain(name, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Decompile_SidecarWithOtherPdbIdIsIgnored()
    {
        using var temp = TestTempDirectory.Create("pdb-mismatch-");
        var foreign = AssemblyTestHelper.EmitAssemblyWithPortablePdb(temp, "Contoso.Orders", Source, embedded: false, "foreign");
        var assembly = AssemblyTestHelper.EmitAssemblyWithPortablePdb(temp, "Contoso.Orders", OtherSource, embedded: false, "target");
        var ownPdb = Path.ChangeExtension(assembly, ".pdb");
        File.Delete(ownPdb);
        var withoutPdb = Decompile(assembly, temp.GetPath("stage-without"));
        File.Copy(Path.ChangeExtension(foreign, ".pdb"), ownPdb);

        var withMismatchedPdb = Decompile(assembly, temp.GetPath("stage-mismatch"));

        Assert.Equal(withoutPdb, withMismatchedPdb);
        foreach (var name in SourceNames) Assert.DoesNotContain(name, withMismatchedPdb, StringComparison.Ordinal);
    }

    [Fact]
    public void Decompile_ClassicWindowsPdbIsIgnored()
    {
        using var temp = TestTempDirectory.Create("pdb-classic-");
        var assembly = AssemblyTestHelper.EmitAssemblyWithPortablePdb(temp, "Contoso.Orders", Source, embedded: false);
        var pdbPath = Path.ChangeExtension(assembly, ".pdb");
        File.Delete(pdbPath);
        var withoutPdb = Decompile(assembly, temp.GetPath("stage-without"));
        File.WriteAllBytes(pdbPath, [.. Encoding.ASCII.GetBytes("Microsoft C/C++ MSF 7.00\r\n\u001aDS\0\0\0"), .. new byte[4096]]);

        var withClassicPdb = Decompile(assembly, temp.GetPath("stage-classic"));

        Assert.Equal(withoutPdb, withClassicPdb);
    }

    [Fact]
    public void Decompile_CorruptEmbeddedPdbIsIgnored()
    {
        using var temp = TestTempDirectory.Create("pdb-embedded-corrupt-");
        var assembly = AssemblyTestHelper.EmitAssemblyWithPortablePdb(temp, "Contoso.Orders", Source, embedded: true);
        var bytes = File.ReadAllBytes(assembly);
        using (var reader = new PEReader(new MemoryStream(bytes)))
        {
            var entry = reader.ReadDebugDirectory().Single(candidate => candidate.Type == DebugDirectoryEntryType.EmbeddedPortablePdb);
            // Keep the 8 byte header (signature and size) so that the compressed body itself is what is invalid.
            for (var offset = 8; offset < entry.DataSize; offset++) bytes[entry.DataPointer + offset] = 0xFF;
        }

        File.WriteAllBytes(assembly, bytes);

        var text = Decompile(assembly, temp.GetPath("stage"));

        foreach (var name in SourceNames) Assert.DoesNotContain(name, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Decompile_LockedSidecarPdbIsIgnored()
    {
        using var temp = TestTempDirectory.Create("pdb-sidecar-locked-");
        var assembly = AssemblyTestHelper.EmitAssemblyWithPortablePdb(temp, "Contoso.Orders", Source, embedded: false);
        using var locked = new FileStream(Path.ChangeExtension(assembly, ".pdb"), FileMode.Open, FileAccess.Read, FileShare.None);

        var text = Decompile(assembly, temp.GetPath("stage"));

        foreach (var name in SourceNames) Assert.DoesNotContain(name, text, StringComparison.Ordinal);
    }

    private static string Decompile(string assemblyPath, string stagingDirectory)
    {
        var result = new AssemblyDecompiler().Decompile(assemblyPath, stagingDirectory, [], CancellationToken.None);
        Assert.True(result.IsComplete, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.Empty(result.Diagnostics);
        var report = Assert.Single(result.SourcePaths, path => Path.GetFileName(path) == "Report.cs");
        return File.ReadAllText(report);
    }
}
