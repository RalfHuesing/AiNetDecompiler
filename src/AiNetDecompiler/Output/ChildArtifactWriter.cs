using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiNetDecompiler.Decompilation;
using AiNetDecompiler.FileSystem;
using AiNetDecompiler.Planning;
using AiNetDecompiler.References;

namespace AiNetDecompiler.Output;

/// <summary>Writes the solution file and the manifest with its detail files next to a staged project.</summary>
internal static class ChildArtifactWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>The project GUID is derived from the assembly identity and content hash, so the same input yields the same solution bytes.</summary>
    internal static void WriteSolution(string stage, string relativeProject, AssemblyIdentity identity, string contentHash)
    {
        if (Path.IsPathRooted(relativeProject)) throw new InvalidDataException("Project entry must be relative to staging.");
        var project = Path.GetFullPath(Path.Combine(stage, relativeProject));
        if (!PathSafety.IsWithin(project, stage) || !File.Exists(project))
            throw new InvalidDataException("Generated project entry escaped staging or is missing.");
        PathSafety.RejectReparseAncestors(project);
        var projectName = Path.GetFileNameWithoutExtension(relativeProject);
        var solution = $$"""
            Microsoft Visual Studio Solution File, Format Version 12.00
            # Visual Studio Version 17
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "{{projectName}}", "{{relativeProject.Replace('/', '\\')}}", "{{ProjectGuid(identity, contentHash).ToString("B").ToUpperInvariant()}}"
            EndProject
            Global
            EndGlobal
            """;
        var solutionPath = Path.Combine(stage, projectName + ".sln");
        PathSafety.RejectReparseAncestors(solutionPath);
        using var stream = new FileStream(solutionPath, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        // Visual Studio writes CRLF; normalizing keeps the output independent of this source file's line endings.
        writer.Write(solution.ReplaceLineEndings("\r\n") + "\r\n");
    }

    // Name-based GUID (RFC 9562 version 8 layout) over SHA-256; version 5 would need SHA-1, which the build analyzers reject.
    private static Guid ProjectGuid(AssemblyIdentity identity, string contentHash)
    {
        var name = string.Join("|", "AiNetDecompiler.Project", identity.Name, identity.Version, identity.Culture,
            identity.PublicKeyToken, contentHash);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(name)).AsSpan(0, 16).ToArray();
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    /// <param name="childPaths">Planned child relative path by source path, used to link dependencies to their children.</param>
    internal static void WriteManifest(PlannedAssembly item, string stage, AssemblyProjectExportResult result,
        string runId, AssemblyState state, IReadOnlyDictionary<string, string> childPaths)
    {
        var directLinks = item.DecompilationReferences
            .Select(edge =>
            {
                var child = edge.ResolvedPath is not null && childPaths.TryGetValue(edge.ResolvedPath, out var relativePath)
                    ? relativePath : null;
                return new
                {
                    edge.Name,
                    edge.Version,
                    edge.Culture,
                    edge.ResolutionState,
                    edge.ResolutionProvenance,
                    edge.Diagnostic,
                    childRelativePath = child,
                };
            }).ToArray();

        const string sourceFilesPath = "source-files.json";
        // Runtime-provenance files come from the tool's install directory: their path and bytes are not facts about the analyzed product.
        var filteredEdges = item.FilteredReferences
            .Select(filtered => filtered.Reference.IsRuntime
                ? filtered with { Reference = filtered.Reference with { ResolvedPath = null, ContentHash = null } }
                : filtered)
            .ToArray();
        var dependenciesPath = directLinks.Length > 0 || item.FilteredReferences.Count > 0 ? "dependencies.json" : null;
        var diagnosticsPath = item.Closure.Diagnostics.Count > 0 || result.Diagnostics.Count > 0 ? "diagnostics.json" : null;
        WriteJson(Path.Combine(stage, sourceFilesPath), result.SourceRelativePaths);
        if (dependenciesPath is not null)
            WriteJson(Path.Combine(stage, dependenciesPath), new { dependencies = directLinks, filteredEdges });
        if (diagnosticsPath is not null)
            WriteJson(Path.Combine(stage, diagnosticsPath), new { referenceClosure = item.Closure.Diagnostics, decompilation = result.Diagnostics });

        WriteJson(Path.Combine(stage, "export-manifest.json"), new
        {
            schemaVersion = 2,
            runId,
            sourcePath = item.SourcePath,
            identity = item.Identity,
            childRelativePath = item.ChildRelativePath,
            contentHash = result.ContentHash ?? item.ContentHash,
            decompilerVersion = result.DecompilerVersion,
            isExplicit = item.IsExplicit,
            completionState = state.ToWireString(),
            projectPath = result.ProjectRelativePath,
            counts = new
            {
                sourceFiles = result.SourceRelativePaths.Count,
                dependencies = directLinks.Length,
                filteredEdges = item.FilteredReferences.Count,
                referenceClosureDiagnostics = item.Closure.Diagnostics.Count,
                decompilationDiagnostics = result.Diagnostics.Count,
            },
            sourceFilesPath,
            dependenciesPath,
            diagnosticsPath,
        });
    }

    private static void WriteJson<T>(string path, T value)
    {
        PathSafety.RejectReparseAncestors(path);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, value, JsonOptions);
    }
}
