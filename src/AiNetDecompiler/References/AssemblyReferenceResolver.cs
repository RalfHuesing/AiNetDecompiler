using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Microsoft.CodeAnalysis;

namespace AiNetDecompiler.References;

internal sealed class AssemblyReferenceResolver
{
    private const string CoreLibraryName = "mscorlib";
    private const string FrameworkBaseLibraryName = "System";
    private static readonly string[] VersionTolerantFrameworkPrefixes =
    [
        "System.",
        "Microsoft.",
        "WindowsBase",
    ];

    internal const int MaxReferenceDepth = 128;
    internal const int MaxReferenceNodes = 4096;
    internal const string BoundaryDiagnosticCode = "assembly-reference-boundary";
    internal const string NativeMetadataFailureMessage = "The file does not contain .NET metadata.";

    private static FileStream OpenReadShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private readonly AssemblyGacCandidateSource gac;
    private readonly AssemblyFrameworkCandidateSource framework;
    private readonly IReadOnlyList<string> trustedPaths;
    private readonly Func<AssemblyReferenceDto, bool>? traverseReference;
    private readonly int maxDepth;
    private readonly int maxNodes;

    internal AssemblyReferenceResolver(AssemblyGacCandidateSource? gac = null,
        IReadOnlyList<string>? trustedPaths = null,
        Func<AssemblyReferenceDto, bool>? traverseReference = null,
        int maxDepth = MaxReferenceDepth, int maxNodes = MaxReferenceNodes,
        AssemblyFrameworkCandidateSource? framework = null)
    {
        this.gac = gac ?? new AssemblyGacCandidateSource();
        this.framework = framework ?? new AssemblyFrameworkCandidateSource();
        this.trustedPaths = trustedPaths ?? GetTrustedPlatformAssemblyPaths();
        this.traverseReference = traverseReference;
        this.maxDepth = maxDepth;
        this.maxNodes = maxNodes;
    }

    internal AssemblyReferenceResolution Resolve(string assemblyPath)
    {
        var canonicalPath = AssemblyFingerprintCalculator.Canonicalize(assemblyPath);
        try
        {
            using var stream = OpenReadShared(canonicalPath);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
            {
                return FailedResolution(AssemblyDiagnosticCodes.MetadataMissing, NativeMetadataFailureMessage);
            }
            var diagnostics = new List<AssemblyDiagnostic>();
            var metadata = ReadMetadata(peReader.GetMetadataReader(), canonicalPath);
            var graph = BuildReferenceGraph(canonicalPath, metadata, diagnostics);
            var loadablePaths = FindLoadablePaths(graph.Paths, diagnostics);
            var references = graph.References.Select(reference => NormalizeReference(reference, loadablePaths)).ToList();
            return new AssemblyReferenceResolution(metadata.Identity, references, diagnostics,
                !diagnostics.Any(diagnostic => diagnostic.Code is BoundaryDiagnosticCode or "assembly-gac-candidate-failed"
                    or "assembly-framework-candidate-failed")
                && !references.Any(reference => reference.ResolutionState is "ambiguous" or "invalid")
                && graph.Paths.All(loadablePaths.Contains));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException or ArgumentException)
        {
            return FailedResolution(AssemblyDiagnosticCodes.MetadataReadFailed, $"Assembly metadata could not be read: {ex.Message}");
        }
    }

    private ReferenceGraph BuildReferenceGraph(
        string canonicalPath,
        AssemblyMetadata metadata,
        ICollection<AssemblyDiagnostic> diagnostics)
    {
        var graph = new ReferenceGraph(canonicalPath, metadata);
        VisitNode(canonicalPath, trustedPaths, graph, diagnostics);
        return graph;
    }

    private void VisitNode(
        string path,
        IReadOnlyList<string> trustedPaths,
        ReferenceGraph graph,
        ICollection<AssemblyDiagnostic> diagnostics)
    {
        var node = graph.Nodes[path];
        foreach (var reference in node.Metadata.References)
        {
            var resolution = FindReferencePath(reference, node.Path, trustedPaths, diagnostics,
                node.Metadata.UsesLegacyFramework);
            var candidate = CreateCandidate(node, reference, resolution, graph, diagnostics, out var shouldTraverse);
            if (!graph.TryAdd(candidate)) continue;
            if (candidate.ResolutionState is not "resolved" || candidate.ResolvedPath is null) continue;
            if (!shouldTraverse)
            {
                graph.AddPath(candidate.ResolvedPath);
                continue;
            }
            VisitChild(candidate, node, trustedPaths, graph, diagnostics);
        }
    }

    private void VisitChild(
        AssemblyReferenceDto candidate,
        ReferenceNode parent,
        IReadOnlyList<string> trustedPaths,
        ReferenceGraph graph,
        ICollection<AssemblyDiagnostic> diagnostics)
    {
        if (graph.Visited.Count >= maxNodes)
        {
            diagnostics.Add(new(BoundaryDiagnosticCode, $"Reference resolution reached the limit of {maxNodes} assemblies.", AssemblyDiagnosticSeverity.Warning));
            graph.ReplaceLast(candidate with { Resolved = false, ResolvedPath = null, ResolutionState = "node_limit" });
            return;
        }

        if (!TryReadMetadata(candidate.ResolvedPath!, out var metadata, diagnostics))
        {
            graph.ReplaceLast(candidate with
            {
                Resolved = false,
                ResolvedPath = null,
                ResolutionState = "invalid",
                Diagnostic = $"Metadata of '{candidate.ResolvedPath}' could not be read.",
            });
            return;
        }

        graph.AddPath(candidate.ResolvedPath!);
        var ancestors = new HashSet<string>(parent.Ancestors, StringComparer.OrdinalIgnoreCase) { candidate.ResolvedPath! };
        graph.Nodes.Add(candidate.ResolvedPath!, new ReferenceNode(candidate.ResolvedPath!, metadata, candidate.Depth, ancestors));
        VisitNode(candidate.ResolvedPath!, trustedPaths, graph, diagnostics);
    }

    private AssemblyReferenceDto CreateCandidate(
        ReferenceNode node,
        AssemblyReferenceDto reference,
        ReferencePathResolution resolution,
        ReferenceGraph graph,
        ICollection<AssemblyDiagnostic> diagnostics,
        out bool shouldTraverse)
    {
        string? contentHash = null;
        AssemblyDiagnostic? fingerprintDiagnostic = null;
        if (resolution.Path is not null
            && AssemblyFingerprintCalculator.TryCreate(resolution.Path, out var fingerprint, out fingerprintDiagnostic))
        {
            contentHash = fingerprint?.Sha256;
        }
        var candidate = reference with
        {
            Resolved = resolution.Path is not null && contentHash is not null,
            ResolvedPath = contentHash is null ? null : resolution.Path,
            Depth = node.Depth + 1,
            ContentHash = contentHash,
            ResolutionProvenance = resolution.Provenance,
        };
        shouldTraverse = traverseReference?.Invoke(candidate) != false;
        var state = !shouldTraverse && resolution.Path is not null
            ? "resolved" : DetermineState(node, resolution, graph);
        var diagnostic = resolution.Diagnostic;
        if (state is "depth_limit" or "cycle")
        {
            diagnostic = state == "depth_limit"
                ? $"Reference '{reference.Name}' exceeds the maximum reference depth {maxDepth}."
                : $"Cyclic reference detected: '{reference.Name}' references '{resolution.Path}'.";
            diagnostics.Add(new(state == "cycle" ? "assembly-reference-cycle" : BoundaryDiagnosticCode, diagnostic, AssemblyDiagnosticSeverity.Warning));
        }
        if (resolution.Path is not null && contentHash is null)
        {
            diagnostic ??= fingerprintDiagnostic?.Message ?? $"Reference candidate could not be fingerprinted: {resolution.Path}.";
            diagnostics.Add(new(AssemblyDiagnosticCodes.FingerprintFailed, diagnostic, AssemblyDiagnosticSeverity.Warning));
            state = "invalid";
        }
        return candidate with
        {
            Resolved = candidate.Resolved && state is ("resolved" or "cycle" or "deduplicated"),
            ResolutionState = state,
            Diagnostic = diagnostic,
        };
    }

    private string DetermineState(ReferenceNode node, ReferencePathResolution resolution, ReferenceGraph graph) =>
        resolution.Path is null
            ? resolution.State
            : node.Ancestors.Contains(resolution.Path)
                ? "cycle"
                : graph.Visited.Contains(resolution.Path)
                    ? "deduplicated"
                    : node.Depth >= maxDepth
                        ? "depth_limit"
                        : "resolved";

    private static AssemblyReferenceDto NormalizeReference(
        AssemblyReferenceDto reference,
        IReadOnlySet<string> successfulPaths) =>
        reference with
        {
            Resolved = reference.Resolved && reference.ResolvedPath is not null && reference.ContentHash is not null && successfulPaths.Contains(reference.ResolvedPath),
            ResolvedPath = reference.Resolved && reference.ResolvedPath is not null && reference.ContentHash is not null && successfulPaths.Contains(reference.ResolvedPath)
                ? reference.ResolvedPath
                : null,
        };

    private ReferencePathResolution FindReferencePath(
        AssemblyReferenceDto reference,
        string referringPath,
        IReadOnlyList<string> trustedPlatformAssemblies,
        ICollection<AssemblyDiagnostic> diagnostics,
        bool usesLegacyFramework)
    {
        var directory = Path.GetDirectoryName(referringPath);
        var candidates = EnumerateCandidatePaths(reference.Name, directory, trustedPlatformAssemblies, diagnostics);
        var mismatches = new List<string>();
        var frameworkChecked = false;
        foreach (var candidate in candidates)
        {
            var adjacent = string.Equals(Path.GetDirectoryName(candidate), directory, StringComparison.OrdinalIgnoreCase);
            if (!adjacent && usesLegacyFramework && !frameworkChecked)
            {
                frameworkChecked = true;
                if (framework.Find(reference, referringPath, diagnostics) is { } frameworkPath)
                    return new(frameworkPath, "resolved", null, "framework");
            }
            if (!TryReadIdentity(candidate, out var identity, diagnostics)) continue;
            if (IdentityMatches(reference, identity)) return new(candidate, "resolved", null,
                adjacent ? "adjacent" : "runtime");
            mismatches.Add($"{candidate} ({identity.Version}, {identity.Culture})");
        }

        if (usesLegacyFramework && !frameworkChecked
            && framework.Find(reference, referringPath, diagnostics) is { } installedFrameworkPath)
            return new(installedFrameworkPath, "resolved", null, "framework");

        var gacCandidates = gac.Find(reference, referringPath, diagnostics);
        if (gacCandidates.Count == 1) return new(gacCandidates[0], "resolved", null, "gac");
        if (gacCandidates.Count > 1)
        {
            var ambiguity = $"Multiple compatible GAC candidates for '{reference.Name}': {string.Join(", ", gacCandidates)}.";
            diagnostics.Add(new("assembly-reference-ambiguous", ambiguity, AssemblyDiagnosticSeverity.Warning));
            return new(null, "ambiguous", ambiguity);
        }

        if (mismatches.Count > 0)
        {
            var diagnostic = $"No identity-matching candidate found for '{reference.Name}'. Expected: Version {reference.Version}, Culture {reference.Culture}; checked: {string.Join(", ", mismatches.Take(5))}.";
            diagnostics.Add(new(
                AssemblyDiagnosticCodes.ReferenceIdentityMismatch,
                diagnostic,
                AssemblyDiagnosticSeverity.Warning));
            return new(null, "version_mismatch", diagnostic);
        }

        var missing = $"Dependency not resolvable: {reference.Name}, Version {reference.Version}, Culture {reference.Culture}.";
        diagnostics.Add(new(
            AssemblyDiagnosticCodes.ReferenceUnresolved,
            missing,
            AssemblyDiagnosticSeverity.Warning));
        return new(null, "missing", missing);
    }

    private static bool TryReadMetadata(
        string path,
        [NotNullWhen(true)] out AssemblyMetadata? metadata,
        ICollection<AssemblyDiagnostic> diagnostics)
    {
        try
        {
            using var stream = OpenReadShared(path);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata) throw new BadImageFormatException("No .NET metadata present.");
            metadata = ReadMetadata(peReader.GetMetadataReader(), Path.GetFullPath(path));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException or ArgumentException)
        {
            diagnostics.Add(new(
                AssemblyDiagnosticCodes.ReferenceCandidateInvalid,
                $"Reference candidate could not be statically checked: {path}: {ex.Message}",
                AssemblyDiagnosticSeverity.Warning));
            metadata = null;
            return false;
        }
    }

    private static IReadOnlyList<string> EnumerateCandidatePaths(
        string referenceName,
        string? directory,
        IReadOnlyList<string> trustedPlatformAssemblies,
        ICollection<AssemblyDiagnostic> diagnostics)
    {
        var candidates = new List<string>();
        if (directory is not null && Directory.Exists(directory))
        {
            try
            {
                candidates.AddRange(Directory.EnumerateFiles(directory, referenceName + ".dll", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFullPath)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                diagnostics.Add(new(
                    AssemblyDiagnosticCodes.ReferenceEnumerationFailed,
                    $"Local references could not be enumerated: {directory}: {ex.Message}",
                    AssemblyDiagnosticSeverity.Warning));
            }
        }

        candidates.AddRange(trustedPlatformAssemblies
            .Where(path => string.Equals(Path.GetFileNameWithoutExtension(path), referenceName, StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFullPath)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase));
        return candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // A reference is only usable when Roslyn accepts its image; the loaded reference itself is not kept.
    private static HashSet<string> FindLoadablePaths(
        IEnumerable<string> paths,
        ICollection<AssemblyDiagnostic> diagnostics)
    {
        var loadablePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                _ = MetadataReference.CreateFromFile(path);
                loadablePaths.Add(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or ArgumentException or InvalidOperationException)
            {
                diagnostics.Add(new(AssemblyDiagnosticCodes.ReferenceInvalid, $"Reference could not be loaded: {path}: {ex.Message}", AssemblyDiagnosticSeverity.Warning));
            }
        }

        return loadablePaths;
    }

    private static bool TryReadIdentity(
        string path,
        [NotNullWhen(true)] out AssemblyIdentityDto? identity,
        ICollection<AssemblyDiagnostic> diagnostics)
    {
        try
        {
            using var stream = OpenReadShared(path);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata) throw new BadImageFormatException("No .NET metadata present.");
            identity = ReadIdentity(peReader.GetMetadataReader());
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException or ArgumentException)
        {
            diagnostics.Add(new(AssemblyDiagnosticCodes.ReferenceCandidateInvalid, $"Reference candidate could not be statically checked: {path}: {ex.Message}", AssemblyDiagnosticSeverity.Warning));
            identity = null;
            return false;
        }
    }

    private static AssemblyMetadata ReadMetadata(MetadataReader reader, string assemblyPath)
    {
        var identity = ReadIdentity(reader);
        var references = reader.AssemblyReferences
            .Select(handle => reader.GetAssemblyReference(handle))
            .Select(reference => new AssemblyReferenceDto(
                reader.GetString(reference.Name),
                reference.Version.ToString(),
                NormalizeCulture(reference.Culture.IsNil ? "neutral" : reader.GetString(reference.Culture)),
                false,
                PublicKeyToken: GetPublicKeyToken(reader, reference.PublicKeyOrToken, (reference.Flags & AssemblyFlags.PublicKey) != 0),
                SourceAssemblyPath: assemblyPath))
            .OrderBy(reference => reference.Name, StringComparer.Ordinal)
            .ThenBy(reference => reference.Version, StringComparer.Ordinal)
            .ToList();
        return new AssemblyMetadata(identity, references, ReadTargetFramework(reader));
    }

    private static string? ReadTargetFramework(MetadataReader reader)
    {
        foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            var constructor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (constructor.Parent.Kind != HandleKind.TypeReference) continue;
            var type = reader.GetTypeReference((TypeReferenceHandle)constructor.Parent);
            if (reader.GetString(type.Namespace) != "System.Runtime.Versioning"
                || reader.GetString(type.Name) != "TargetFrameworkAttribute") continue;
            try
            {
                var value = reader.GetBlobReader(attribute.Value);
                return value.RemainingBytes >= sizeof(ushort) && value.ReadUInt16() == 1 ? value.ReadSerializedString() : null;
            }
            catch (BadImageFormatException)
            {
                // Framework detection is optional; malformed attribute data must not discard readable references.
                return null;
            }
        }
        return null;
    }

    internal static AssemblyIdentityDto ReadIdentity(MetadataReader reader)
    {
        var definition = reader.GetAssemblyDefinition();
        return new AssemblyIdentityDto(
            reader.GetString(definition.Name),
            definition.Version.ToString(),
            NormalizeCulture(definition.Culture.IsNil ? "neutral" : reader.GetString(definition.Culture)),
            GetPublicKeyToken(reader, definition));
    }

    private static string GetPublicKeyToken(MetadataReader reader, AssemblyDefinition definition)
    {
        if (definition.PublicKey.IsNil) return string.Empty;
        return GetPublicKeyToken(reader, definition.PublicKey, hasFullPublicKey: true);
    }

    private static string GetPublicKeyToken(MetadataReader reader, BlobHandle publicKeyOrToken, bool hasFullPublicKey)
    {
        if (publicKeyOrToken.IsNil) return string.Empty;
        var publicKey = reader.GetBlobBytes(publicKeyOrToken);
        if (!hasFullPublicKey) return Convert.ToHexString(publicKey);
        var hash = SHA1.HashData(publicKey);
        var token = hash[^8..].Reverse().ToArray();
        return Convert.ToHexString(token);
    }

    internal static bool IdentityMatches(AssemblyReferenceDto expected, AssemblyIdentityDto actual) =>
        string.Equals(expected.Name, actual.Name, StringComparison.OrdinalIgnoreCase)
        && (IsVersionTolerantFrameworkAssembly(expected.Name)
            || string.Equals(expected.Version, actual.Version, StringComparison.Ordinal))
        && string.Equals(NormalizeCulture(expected.Culture), NormalizeCulture(actual.Culture), StringComparison.OrdinalIgnoreCase)
        && string.Equals(expected.PublicKeyToken, actual.PublicKeyToken, StringComparison.OrdinalIgnoreCase);

    private static bool IsVersionTolerantFrameworkAssembly(string name) =>
        string.Equals(name, CoreLibraryName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, FrameworkBaseLibraryName, StringComparison.OrdinalIgnoreCase)
        || VersionTolerantFrameworkPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static string NormalizeCulture(string culture) =>
        string.IsNullOrWhiteSpace(culture) || string.Equals(culture, "neutral", StringComparison.OrdinalIgnoreCase)
            ? "neutral"
            : culture.Trim().ToLowerInvariant();

    private static AssemblyReferenceResolution FailedResolution(string code, string message)
    {
        message = $"{message} Note: a managed .NET .dll or .exe with IL is required.";
        return new AssemblyReferenceResolution(null, [], [new AssemblyDiagnostic(code, message, AssemblyDiagnosticSeverity.Error)], false);
    }

    private static IReadOnlyList<string> GetTrustedPlatformAssemblyPaths() =>
        AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string paths
            ? paths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            : [];

    private sealed record AssemblyMetadata(AssemblyIdentityDto Identity, IReadOnlyList<AssemblyReferenceDto> References,
        string? TargetFramework)
    {
        internal bool UsesLegacyFramework => TargetFramework is not null
            ? TargetFramework.StartsWith(".NETFramework,", StringComparison.OrdinalIgnoreCase)
            : References.Any(reference => reference.Name.Equals(CoreLibraryName, StringComparison.OrdinalIgnoreCase))
                && !References.Any(reference => reference.Name.Equals("System.Private.CoreLib", StringComparison.OrdinalIgnoreCase)
                    || reference.Name.Equals("System.Runtime", StringComparison.OrdinalIgnoreCase)
                    && Version.TryParse(reference.Version, out var version) && version.Major >= 5);
    }

    private sealed record ReferenceNode(
        string Path,
        AssemblyMetadata Metadata,
        int Depth,
        HashSet<string> Ancestors);

    private sealed class ReferenceGraph
    {
        private readonly HashSet<string> edgeKeys = new(StringComparer.OrdinalIgnoreCase);

        internal ReferenceGraph(string canonicalPath, AssemblyMetadata metadata)
        {
            Paths = [canonicalPath];
            Visited = new(StringComparer.OrdinalIgnoreCase) { canonicalPath };
            Nodes = new(StringComparer.OrdinalIgnoreCase)
            {
                [canonicalPath] = new ReferenceNode(canonicalPath, metadata, 0, [canonicalPath]),
            };
        }

        internal List<AssemblyReferenceDto> References { get; } = [];
        internal List<string> Paths { get; }
        internal HashSet<string> Visited { get; }
        internal Dictionary<string, ReferenceNode> Nodes { get; }

        internal void AddPath(string path)
        {
            if (Visited.Add(path)) Paths.Add(path);
        }

        internal bool TryAdd(AssemblyReferenceDto candidate)
        {
            var key = string.Join("|", candidate.SourceAssemblyPath, candidate.Name, candidate.Version,
                candidate.Culture, candidate.ResolvedPath ?? candidate.ResolutionState);
            if (!edgeKeys.Add(key)) return false;
            References.Add(candidate);
            return true;
        }

        internal void ReplaceLast(AssemblyReferenceDto candidate) => References[^1] = candidate;
    }

    private sealed record ReferencePathResolution(
        string? Path,
        string State,
        string? Diagnostic,
        string? Provenance = null);
}
