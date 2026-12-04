using System.Text;
using System.Text.Json;
using AiNetDecompiler.FileSystem;
using AiNetDecompiler.Planning;

namespace AiNetDecompiler.Output;

internal sealed record PublishedAssembly(PlannedAssembly Item, AssemblyState State);

internal static class DumpNavigationArtifacts
{
    internal const string CatalogName = "assemblies.json";
    internal const string PendingCatalogName = ".assemblies.json.tmp";

    private static readonly string[] Columns =
        ["name", "version", "culture", "publicKeyToken", "childRelativePath", "completionState"];

    internal static void WriteReadme(DumpOwnership owner, string root)
    {
        const string readme = """
            # Assembly source dump

            Map: `assemblies.json` lists published assemblies (`columns` names each row position, `childRelativePath` is relative to this root); each child holds C# and `export-manifest.json`; `namespace-map.md` and `symbol-map.md` map class names to paths; `last-run.log` ends with the run summary.

            Run from this root; replace the placeholders:

            ```powershell
            rg --files -g '*.cs' | rg -i '<domain-term>|<synonym>'
            rg -l -i -g '*.cs' '<domain-term>|<synonym>' . | Select-Object -First 50
            rg -n -i '<assembly-term>' assemblies.json
            rg -n -F '<namespace-or-class>' namespace-map.md symbol-map.md
            rg -n '^(RUN |INPUT FAILURE|FAILURE |CLOSURE LIMITATION)' last-run.log
            rg -l -i -g '*.cs' '<symbol>' '<childRelativePath>'
            Get-Content -LiteralPath '<childRelativePath>/export-manifest.json' -Raw
            ```

            Formats, completeness rules and exit codes: `AiNetDecompiler.exe --doc guide`. This marked directory is disposable and replaced on every export.
            """;
        owner.ValidateRoot();
        WriteNewText(Path.Combine(root, "README.md"), readme.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
    }

    internal static void WriteCatalog(DumpOwnership owner, string root, string runId, RunState runState,
        int selected, int partial, int failed, IEnumerable<PublishedAssembly> published)
    {
        var entries = published.OrderBy(entry => entry.Item.ChildRelativePath, StringComparer.Ordinal).ToArray();
        var content = new StringBuilder();
        content.Append("{\n\"schemaVersion\":1,\"runId\":").Append(JsonSerializer.Serialize(runId))
            .Append(",\"runState\":").Append(JsonSerializer.Serialize(runState.ToWireString()))
            .Append(",\"selected\":").Append(selected).Append(",\"exported\":").Append(entries.Length)
            .Append(",\"partial\":").Append(partial).Append(",\"failed\":").Append(failed)
            .Append(",\n\"columns\":").Append(JsonSerializer.Serialize(Columns)).Append(",\n\"rows\":[\n");
        for (var index = 0; index < entries.Length; index++)
        {
            var entry = entries[index];
            var identity = entry.Item.Identity;
            string[] row = [identity.Name, identity.Version, identity.Culture, identity.PublicKeyToken,
                entry.Item.ChildRelativePath, entry.State.ToWireString()];
            content.Append(JsonSerializer.Serialize(row));
            if (index < entries.Length - 1) content.Append(',');
            content.Append('\n');
        }
        content.Append("]\n}\n");
        owner.ValidateRoot();
        var path = Path.Combine(root, CatalogName);
        var pendingPath = Path.Combine(root, PendingCatalogName);
        WriteNewText(pendingPath, content.ToString());
        PathSafety.RejectReparseAncestors(path);
        File.Move(pendingPath, path, overwrite: true);
    }

    private static void WriteNewText(string path, string content)
    {
        PathSafety.RejectReparseAncestors(path);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }
}
