using System.IO.Enumeration;
using System.Reflection;
using System.Security.Cryptography;
using AiNetDecompiler.FileSystem;
using AiNetDecompiler.References;

namespace AiNetDecompiler.Planning;

internal static class ExportSourceDiscovery
{
    internal static IReadOnlyList<string> Expand(ExportArguments arguments)
    {
        var expanded = ExpandDetailed(arguments, new Dictionary<string, AssemblyFileInfo>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, ExcludedExportAssembly>(StringComparer.OrdinalIgnoreCase), continueOnErrors: false);
        if (expanded.Issues.Count > 0) throw new ArgumentException(expanded.Issues[0].Error);
        return expanded.Paths;
    }

    internal static (IReadOnlyList<string> Paths, IReadOnlySet<string> RecursivePaths, IReadOnlySet<string> DirectPaths, IReadOnlyList<ExportPlanIssue> Issues) ExpandDetailed(
        ExportArguments arguments, IDictionary<string, AssemblyFileInfo> fileInfo,
        IDictionary<string, ExcludedExportAssembly> exclusions, bool continueOnErrors = true)
    {
        ValidateFilenamePatterns(arguments.Includes);
        ValidateFilenamePatterns(arguments.Excludes);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recursivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var issues = new List<ExportPlanIssue>();
        foreach (var source in arguments.Sources)
        {
            try
            {
                if (source.IndexOfAny(['*', '?']) >= 0)
                    throw new ArgumentException($"Source must be an exact file or directory; use --include for filename patterns: {source}");
                var full = Path.GetFullPath(source);
                var recursiveSelection = Directory.Exists(full);
                IReadOnlyList<string> matches;
                if (recursiveSelection)
                {
                    Action<string, string>? reportSearchIssue = continueOnErrors
                        ? (path, message) => issues.Add(new(path, null, path, message))
                        : null;
                    matches = FindManagedFiles(full, arguments.Includes.Count == 0 ? ["*"] : arguments.Includes,
                        arguments.Excludes, fileInfo, exclusions, reportSearchIssue);
                }
                else if (File.Exists(full))
                {
                    var excluded = MatchExclusion(full, arguments.Excludes);
                    if (excluded is not null)
                    {
                        RecordExclusion(full, excluded, exclusions);
                        continue;
                    }
                    PathSafety.RejectReparseAncestors(full);
                    _ = GetFileInfo(full, fileInfo);
                    matches = [full];
                }
                else
                    throw new ArgumentException($"Source file or directory does not exist: {source}");
                foreach (var match in matches)
                {
                    paths.Add(match);
                    if (recursiveSelection) recursivePaths.Add(match);
                    else directPaths.Add(match);
                }
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException
                                             or BadImageFormatException or InvalidOperationException)
            {
                if (!continueOnErrors) throw;
                issues.Add(new(source, null, source, exception.Message));
            }
        }
        return (paths.Order(StringComparer.OrdinalIgnoreCase).ToArray(), recursivePaths, directPaths, issues);
    }

    internal static string? MatchExclusion(string path, IReadOnlyList<string> patterns)
    {
        var filename = Path.GetFileName(path);
        var pattern = patterns.FirstOrDefault(value => FileSystemName.MatchesSimpleExpression(value, filename, ignoreCase: true));
        return pattern is null ? null : "exclude:" + pattern;
    }

    internal static string? MatchExclusion(AssemblyReferenceDto reference, IReadOnlyList<string> patterns) =>
        reference.ResolvedPath is { } path
            ? MatchExclusion(path, patterns)
            : null;

    internal static void RecordExclusion(string path, string rule, IDictionary<string, ExcludedExportAssembly> exclusions)
    {
        var full = Path.GetFullPath(path);
        exclusions.TryAdd(full, new(full, rule));
    }

    internal static AssemblyFileInfo GetFileInfo(string path, IDictionary<string, AssemblyFileInfo> fileInfo)
    {
        var canonicalPath = Path.GetFullPath(path);
        if (!fileInfo.TryGetValue(canonicalPath, out var info))
        {
            info = new(ReadManagedIdentity(canonicalPath));
            fileInfo.Add(canonicalPath, info);
        }
        return info;
    }

    internal static HashedAssemblyFile GetHashedFileInfo(string path, IDictionary<string, AssemblyFileInfo> fileInfo)
    {
        var info = GetFileInfo(path, fileInfo);
        if (info.ContentHash is not { } contentHash)
        {
            using var stream = File.OpenRead(Path.GetFullPath(path));
            contentHash = Convert.ToHexStringLower(SHA256.HashData(stream));
            info.ContentHash = contentHash;
        }
        return new(info.Identity, contentHash);
    }

    private static void ValidateFilenamePatterns(IReadOnlyList<string> patterns)
    {
        foreach (var pattern in patterns)
            if (!ExportFilenamePattern.IsValid(pattern))
                throw new ArgumentException($"Only filename patterns with * and ? are supported: {pattern}");
    }

    private static IReadOnlyList<string> FindManagedFiles(string root, IReadOnlyList<string> filePatterns,
        IReadOnlyList<string> excludes, IDictionary<string, AssemblyFileInfo> fileInfo,
        IDictionary<string, ExcludedExportAssembly> exclusions,
        Action<string, string>? reportIssue = null)
    {
        var matches = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            try { PathSafety.RejectReparseAncestors(directory); }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (reportIssue is null) throw;
                reportIssue?.Invoke(directory, exception.Message);
                continue;
            }
            string[] entries;
            try { entries = Directory.EnumerateFileSystemEntries(directory).Order(StringComparer.OrdinalIgnoreCase).ToArray(); }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (reportIssue is null) throw;
                reportIssue?.Invoke(directory, exception.Message);
                continue;
            }
            foreach (var entry in entries)
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(entry); }
                catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
                {
                    reportIssue?.Invoke(entry, exception.Message);
                    continue;
                }
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        if (reportIssue is null)
                            throw new InvalidOperationException($"Reparse-point source directory cannot be searched: {entry}");
                        reportIssue?.Invoke(entry, $"Reparse-point source directory cannot be searched: {entry}");
                        continue;
                    }
                    pending.Push(entry);
                    continue;
                }
                if (!IsSupportedExtension(entry)) continue;
                var excluded = MatchExclusion(entry, excludes);
                if (excluded is not null)
                {
                    RecordExclusion(entry, excluded, exclusions);
                    continue;
                }
                var name = Path.GetFileName(entry);
                var matchingPatterns = new List<int>();
                for (var patternIndex = 0; patternIndex < filePatterns.Count; patternIndex++)
                    if (FileSystemName.MatchesSimpleExpression(filePatterns[patternIndex], name, ignoreCase: true))
                        matchingPatterns.Add(patternIndex);
                if (matchingPatterns.Count == 0) continue;
                try
                {
                    PathSafety.RejectReparseAncestors(entry);
                    _ = GetFileInfo(entry, fileInfo);
                }
                catch (BadImageFormatException) { continue; }
                catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    if (reportIssue is null) throw;
                    reportIssue?.Invoke(entry, exception.Message);
                    continue;
                }
                matches.Add(Path.GetFullPath(entry));
            }
        }
        return matches;
    }

    private static bool IsSupportedExtension(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static AssemblyIdentityDto ReadManagedIdentity(string path)
    {
        if (!IsSupportedExtension(path))
            throw new ArgumentException($"Input must be a managed DLL or EXE: {path}");
        var name = AssemblyName.GetAssemblyName(path);
        if (name.Name is not { } simpleName || name.Version is not { } version)
            throw new BadImageFormatException($"Assembly identity is incomplete: {path}");
        return new(simpleName, version.ToString(), string.IsNullOrEmpty(name.CultureName) ? "neutral" : name.CultureName,
            Convert.ToHexStringLower(name.GetPublicKeyToken() ?? []));
    }

    internal sealed class AssemblyFileInfo(AssemblyIdentityDto identity)
    {
        internal AssemblyIdentityDto Identity { get; } = identity;
        internal string? ContentHash { get; set; }
    }

    internal sealed record HashedAssemblyFile(AssemblyIdentityDto Identity, string ContentHash);
}
