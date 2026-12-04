using AiNetDecompiler.Output;
using AiNetDecompiler.References;

namespace AiNetDecompiler.Planning;

internal static class ExportPlanner
{
    private const int MaxReferenceDepth = 128;
    private const int MaxReferenceNodes = 4096;

    internal static ExportPlan Create(ExportArguments arguments,
        Func<string, Func<AssemblyReferenceDto, bool>, ExportReferenceClosure>? resolve = null)
    {
        resolve ??= (path, traverse) => ExportReferenceResolver.Resolve(path, traverse);
        var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(arguments.OutputDirectory));
        ValidateSourceOutputOverlap(arguments.Sources, output);
        var fileInfo = new Dictionary<string, ExportSourceDiscovery.AssemblyFileInfo>(StringComparer.OrdinalIgnoreCase);
        var exclusions = new Dictionary<string, ExcludedExportAssembly>(StringComparer.OrdinalIgnoreCase);
        var expanded = ExportSourceDiscovery.ExpandDetailed(arguments, fileInfo, exclusions);
        var issues = expanded.Issues.ToList();
        var selection = SelectExplicitSources(expanded, fileInfo, issues);
        var nodes = CollectReferenceClosures(arguments, output, selection, resolve, fileInfo, exclusions, issues);
        var assemblies = BuildPlannedAssemblies(arguments, nodes, selection.Selected, issues);
        var deduplicated = DeduplicateAssemblies(assemblies, output, fileInfo, issues);
        var normalizedAssemblies = PlanLayout(deduplicated, output);
        return CreatePlan(arguments, output, expanded.Paths, normalizedAssemblies, issues, exclusions);
    }

    private static ExplicitSelection SelectExplicitSources(
        (IReadOnlyList<string> Paths, IReadOnlySet<string> RecursivePaths, IReadOnlySet<string> DirectPaths, IReadOnlyList<ExportPlanIssue> Issues) expanded,
        Dictionary<string, ExportSourceDiscovery.AssemblyFileInfo> fileInfo, List<ExportPlanIssue> issues)
    {
        var explicitPaths = expanded.Paths;
        foreach (var path in explicitPaths)
        {
            try { _ = ExportSourceDiscovery.GetFileInfo(path, fileInfo); }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException
                                             or BadImageFormatException or InvalidOperationException)
            {
                issues.Add(new(path, path, Path.GetFileName(path), exception.Message));
            }
        }
        var validPaths = explicitPaths.Where(fileInfo.ContainsKey).ToArray();
        var expandedCandidates = expanded.RecursivePaths.Where(fileInfo.ContainsKey).ToArray();
        var directExplicitPaths = expanded.DirectPaths;
        var preferredVersions = expandedCandidates.Select(path => (Path: path, Identity: fileInfo[path].Identity))
            .GroupBy(item => Path.GetFileName(item.Path), StringComparer.OrdinalIgnoreCase)
            .SelectMany(group =>
            {
                var highest = group.Max(item => Version.Parse(item.Identity.Version));
                return group.Where(item => Version.Parse(item.Identity.Version) == highest).Select(item => item.Path);
            }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedExplicit = validPaths.Where(path => directExplicitPaths.Contains(path)
            || !expandedCandidates.Contains(path, StringComparer.OrdinalIgnoreCase)
            || preferredVersions.Contains(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(validPaths, selectedExplicit);
    }

    private static Dictionary<string, PlannedNode> CollectReferenceClosures(ExportArguments arguments, string output,
        ExplicitSelection selection,
        Func<string, Func<AssemblyReferenceDto, bool>, ExportReferenceClosure> resolve,
        Dictionary<string, ExportSourceDiscovery.AssemblyFileInfo> fileInfo,
        Dictionary<string, ExcludedExportAssembly> exclusions, List<ExportPlanIssue> issues)
    {
        var queue = new Queue<(string Path, int Depth)>(selection.ValidPaths.Where(selection.Selected.Contains).Select(path => (path, 0)));
        var nodeDepths = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var nodes = new Dictionary<string, PlannedNode>(StringComparer.OrdinalIgnoreCase);
        var blockedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.TryDequeue(out var queued))
        {
            string source;
            try { source = Path.GetFullPath(queued.Path); }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                issues.Add(new(queued.Path, queued.Path, Path.GetFileName(queued.Path), exception.Message));
                continue;
            }
            if (nodeDepths.TryGetValue(source, out var priorDepth) && priorDepth <= queued.Depth) continue;
            if (queued.Depth > MaxReferenceDepth)
            {
                issues.Add(new(source, source, Path.GetFileName(source), $"Reference closure reached the maximum depth of {MaxReferenceDepth}.", BlocksAssembly: false));
                blockedPaths.Add(source);
                continue;
            }
            if (!nodes.ContainsKey(source) && nodes.Count >= MaxReferenceNodes)
            {
                issues.Add(new(source, source, Path.GetFileName(source), $"Reference closure reached the maximum of {MaxReferenceNodes} assemblies.", BlocksAssembly: false));
                blockedPaths.Add(source);
                continue;
            }
            nodeDepths[source] = queued.Depth;
            try
            {
                ExportDumpOwnership.RejectReparseAncestors(source);
                if (ExportDumpOwnership.IsWithin(source, output))
                    throw new InvalidOperationException($"Source DLL is inside the output dump: {source}");
                var info = ExportSourceDiscovery.GetFileInfo(source, fileInfo, includeHash: true);
                var closure = resolve(source, _ => false);
                if (closure.Identity is null)
                    throw new InvalidOperationException($"Reference closure could not establish the root identity: {string.Join("; ", closure.Diagnostics.Select(item => item.Message))}");
                nodes[source] = new(source, info.Identity, info.ContentHash!, closure);
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException
                                             or BadImageFormatException or InvalidOperationException)
            {
                issues.Add(new(source, source, Path.GetFileName(source), exception.Message));
                continue;
            }
            foreach (var reference in nodes[source].DirectClosure.References
                         .Where(reference => reference.Resolved && reference.ResolvedPath is not null)
                         .OrderBy(reference => reference.ResolvedPath, StringComparer.OrdinalIgnoreCase))
            {
                var excluded = ExportSourceDiscovery.MatchExclusion(reference, arguments.Excludes);
                if (excluded is not null)
                    ExportSourceDiscovery.RecordExclusion(reference.ResolvedPath!, excluded, exclusions);
                else if (arguments.Dependencies == ExportDependencyMode.All && AutomaticExportFilter.Match(reference.Name) is null)
                    queue.Enqueue((reference.ResolvedPath!, queued.Depth + 1));
            }
        }

        foreach (var source in blockedPaths)
            foreach (var parent in nodes.Values)
                foreach (var edge in parent.DirectClosure.References.Where(edge => edge.ResolvedPath is not null))
                    if (Path.GetFullPath(edge.ResolvedPath!).Equals(source, StringComparison.OrdinalIgnoreCase)) parent.LimitEdges.Add(source);

        return nodes;
    }

    private static List<PlannedAssembly> BuildPlannedAssemblies(ExportArguments arguments,
        Dictionary<string, PlannedNode> nodes, IReadOnlySet<string> selectedExplicit, List<ExportPlanIssue> issues)
    {
        var assemblies = new List<PlannedAssembly>();
        foreach (var node in nodes.Values.OrderBy(node => node.SourcePath, StringComparer.OrdinalIgnoreCase))
        {
            var references = node.DirectClosure.References.Select(edge =>
                edge.ResolvedPath is not null && node.LimitEdges.Contains(Path.GetFullPath(edge.ResolvedPath))
                    ? edge with { Resolved = false, ResolvedPath = null, ResolutionState = "boundary_limit",
                        Diagnostic = $"Reference closure reached the configured depth or node limit at '{edge.ResolvedPath}'." }
                    : edge).ToArray();
            var closureDiagnostics = node.DirectClosure.Diagnostics.ToList();
            if (node.LimitEdges.Count > 0)
                closureDiagnostics.Add(new("assembly-reference-boundary", $"Reference closure reached the configured depth or node limit from '{node.SourcePath}'.", true));
            var closure = new ExportReferenceClosure(node.Identity, references, closureDiagnostics,
                node.DirectClosure.IsComplete && node.LimitEdges.Count == 0);
            if (!closure.IsComplete)
                issues.Add(new(node.SourcePath, node.SourcePath, Path.Combine(ExportLayoutPlanner.GetOwnerDirectory(node.SourcePath), Path.GetFileName(node.SourcePath)),
                    $"Incomplete reference closure: {string.Join("; ", closure.Diagnostics.Select(item => item.Message))}", BlocksAssembly: false));
            var filtered = references.Select(reference => (reference, rule: ExportSourceDiscovery.MatchExclusion(reference, arguments.Excludes)
                ?? AutomaticExportFilter.Match(reference.Name)
                ?? (arguments.Dependencies == ExportDependencyMode.None ? "dependencies:none" : null)))
                .Where(item => item.rule is not null).Select(item => new FilteredExportReference(item.reference, item.rule!)).ToArray();
            assemblies.Add(new(node.SourcePath, "", node.Identity, selectedExplicit.Contains(node.SourcePath), closure, filtered)
                { ContentHash = node.ContentHash });
        }

        return assemblies;
    }

    private static DeduplicatedAssemblies DeduplicateAssemblies(List<PlannedAssembly> assemblies, string output,
        Dictionary<string, ExportSourceDiscovery.AssemblyFileInfo> fileInfo, List<ExportPlanIssue> issues)
    {
        var canonicalReferences = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var aliasRepresentatives = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var invalidAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in assemblies)
        {
            foreach (var reference in item.Closure.References.Where(edge => edge.ResolvedPath is not null)
                         .OrderBy(edge => edge.ResolvedPath, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var path = Path.GetFullPath(reference.ResolvedPath!);
                    ExportDumpOwnership.RejectReparseAncestors(path);
                    if (ExportDumpOwnership.IsWithin(path, output))
                        throw new InvalidOperationException($"Resolved dependency is inside the output dump: {path}");
                    var info = ExportSourceDiscovery.GetFileInfo(path, fileInfo, includeHash: true);
                    var identity = info.Identity;
                    var hash = info.ContentHash!;
                    var aliasKey = IdentityHashKey(identity, hash);
                    if (!aliasRepresentatives.TryGetValue(aliasKey, out var representativePath))
                    {
                        representativePath = assemblies.FirstOrDefault(candidate => IdentityHashKey(candidate.Identity, candidate.ContentHash) == aliasKey)?.SourcePath ?? path;
                        aliasRepresentatives[aliasKey] = representativePath;
                    }
                    canonicalReferences[path] = representativePath;
                }
                catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException
                                                 or BadImageFormatException or InvalidOperationException)
                {
                    invalidAssemblies.Add(item.SourcePath);
                    issues.Add(new(item.SourcePath, item.SourcePath, Path.Combine(ExportLayoutPlanner.GetOwnerDirectory(item.SourcePath), Path.GetFileName(item.SourcePath)),
                        $"Resolved dependency could not be checked ({reference.Name}): {exception.Message}"));
                }
            }
        }
        var deduplicated = new List<PlannedAssembly>();
        var identityHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in assemblies.Where(item => !invalidAssemblies.Contains(item.SourcePath)))
        {
            var key = IdentityHashKey(item.Identity, item.ContentHash);
            if (identityHashes.Add(key)) deduplicated.Add(item);
        }

        return new(deduplicated, canonicalReferences);
    }

    private static PlannedAssembly[] PlanLayout(DeduplicatedAssemblies deduplicated, string output)
    {
        var collisions = deduplicated.Assemblies.GroupBy(item => Path.GetFileName(item.SourcePath), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).SelectMany(group => group).ToHashSet();
        var relativePaths = ExportLayoutPlanner.PlanChildRelativePaths(deduplicated.Assemblies, collisions);
        return deduplicated.Assemblies.Select(item => item with
        {
            ChildPath = Path.Combine(output, relativePaths[item.SourcePath]),
            DecompilationReferences = item.Closure.References.Select(edge => edge.ResolvedPath is not null
                && deduplicated.CanonicalReferences.TryGetValue(Path.GetFullPath(edge.ResolvedPath), out var canonicalPath)
                ? edge with { ResolvedPath = canonicalPath } : edge).ToArray(),
        }).Select(item => item with { ChildRelativePath = relativePaths[item.SourcePath] })
            .OrderBy(item => item.ChildPath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static ExportPlan CreatePlan(ExportArguments arguments, string output, IReadOnlyList<string> explicitPaths,
        PlannedAssembly[] normalizedAssemblies, List<ExportPlanIssue> issues,
        Dictionary<string, ExcludedExportAssembly> exclusions)
    {
        var finalPathsBySource = normalizedAssemblies.ToDictionary(item => item.SourcePath, item => item.ChildRelativePath,
            StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < issues.Count; index++)
            if (issues[index].SourcePath is { } source && finalPathsBySource.TryGetValue(source, out var relativePath))
                issues[index] = issues[index] with { ChildRelativePath = relativePath };
        if (normalizedAssemblies.Select(item => item.ChildPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalizedAssemblies.Length)
            throw new InvalidOperationException("Assembly export planning produced colliding child paths.");
        if (normalizedAssemblies.Length == 0)
            issues.Add(new("selection", null, "", "No managed assemblies remain in the export selection."));
        var plan = new ExportPlan(arguments, output, explicitPaths, normalizedAssemblies, issues)
        {
            Exclusions = exclusions.Values.OrderBy(item => item.SourcePath, StringComparer.OrdinalIgnoreCase).ToArray(),
        };
        var owner = new ExportDumpOwnership(plan);
        owner.ValidateRootPreflight();
        return plan;
    }

    private static string IdentityHashKey(AssemblyIdentityDto identity, string hash) =>
        string.Join("|", identity.Name, identity.Version, identity.Culture, identity.PublicKeyToken, hash);

    private static void ValidateSourceOutputOverlap(IReadOnlyList<string> sources, string output)
    {
        foreach (var source in sources)
        {
            if (source.IndexOfAny(['*', '?']) >= 0)
                throw new ArgumentException($"Source must be an exact file or directory; use --include for filename patterns: {source}");
            var full = Path.GetFullPath(source);
            if (Directory.Exists(full))
            {
                if (ExportDumpOwnership.IsWithin(output, full) || ExportDumpOwnership.IsWithin(full, output))
                    throw new InvalidOperationException($"Source directory overlaps the output dump: {full}");
                continue;
            }
            if (ExportDumpOwnership.IsWithin(full, output))
            {
                throw new InvalidOperationException($"Source file is inside the output dump: {full}");
            }
        }
    }

    private sealed record ExplicitSelection(IReadOnlyList<string> ValidPaths, IReadOnlySet<string> Selected);

    private sealed record DeduplicatedAssemblies(List<PlannedAssembly> Assemblies, Dictionary<string, string> CanonicalReferences);

    private sealed class PlannedNode(string sourcePath, AssemblyIdentityDto identity, string contentHash,
        ExportReferenceClosure directClosure)
    {
        internal string SourcePath { get; } = sourcePath;
        internal AssemblyIdentityDto Identity { get; } = identity;
        internal string ContentHash { get; } = contentHash;
        internal ExportReferenceClosure DirectClosure { get; } = directClosure;
        internal HashSet<string> LimitEdges { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
