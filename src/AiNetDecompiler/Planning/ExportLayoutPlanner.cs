using System.Security.Cryptography;

namespace AiNetDecompiler.Planning;

internal static class ExportLayoutPlanner
{
    internal const string MiscOwnerDirectory = "_misc";

    private const int MaxAssemblyChildrenPerDirectory = 64;

    internal static string GetOwnerDirectory(string sourcePath)
    {
        var stem = Path.GetFileNameWithoutExtension(sourcePath);
        var dotIndex = stem.IndexOf('.');
        if (dotIndex > 0)
        {
            var owner = stem[..dotIndex].Trim();
            if (owner.Length > 0 && IsSafeDirectorySegment(owner)) return owner;
        }
        return MiscOwnerDirectory;
    }

    internal static Dictionary<string, string> PlanChildRelativePaths(IReadOnlyList<PlannedAssembly> assemblies,
        IReadOnlySet<PlannedAssembly> basenameCollisions)
    {
        var owners = assemblies.GroupBy(item => GetOwnerDirectory(item.SourcePath), StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .ToArray();
        var relativePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var owner in owners)
        {
            var ownerName = owner.Select(item => GetOwnerDirectory(item.SourcePath))
                .Order(StringComparer.OrdinalIgnoreCase).ThenBy(value => value, StringComparer.Ordinal).First();
            var entries = owner.Select(item => new LayoutEntry(item, GetAdditionalSegments(item.SourcePath))).ToArray();
            Assign(entries, ownerName, 0);
        }
        return relativePaths;

        void Assign(IReadOnlyList<LayoutEntry> entries, string parent, int startSegment)
        {
            if (entries.Count <= MaxAssemblyChildrenPerDirectory)
            {
                AddLeaves(entries, parent);
                return;
            }

            var maxSegment = entries.Max(entry => entry.Segments.Length);
            for (var segmentIndex = startSegment; segmentIndex < maxSegment; segmentIndex++)
            {
                var groups = entries.Where(entry => segmentIndex < entry.Segments.Length)
                    .GroupBy(entry => entry.Segments[segmentIndex], StringComparer.OrdinalIgnoreCase)
                    .Select(group => new SegmentGroup(CanonicalSegment(group.Select(entry => entry.Segments[segmentIndex])),
                        group.ToList())).ToArray();
                var missing = entries.Where(entry => segmentIndex >= entry.Segments.Length).ToList();

                // A shared segment does not add a useful directory, so inspect the next one.
                if (groups.Length == 1 && missing.Count == 0) continue;

                // The first differing segment bounds the prefix. Do not skip all-singleton
                // buckets and group unrelated entries by a later suffix.
                foreach (var group in groups.OrderBy(group => group.Name, StringComparer.OrdinalIgnoreCase)
                             .ThenBy(group => group.Name, StringComparer.Ordinal))
                {
                    if (IsSafeDirectorySegment(group.Name))
                    {
                        if (group.Entries.Count == 1)
                        {
                            AddLeaf(group.Entries[0], parent);
                            continue;
                        }
                        var groupPath = Path.Combine(parent, group.Name);
                        if (group.Entries.Count > MaxAssemblyChildrenPerDirectory)
                            Assign(group.Entries, groupPath, segmentIndex + 1);
                        else
                            AddLeaves(group.Entries, groupPath);
                    }
                    else if (group.Entries.Count > MaxAssemblyChildrenPerDirectory)
                    {
                        // Unsafe tokens cannot name directories; recurse within that token's
                        // own bucket so later safe segments can still reduce a large group.
                        Assign(group.Entries, parent, segmentIndex + 1);
                    }
                    else
                    {
                        AddLeaves(group.Entries, parent);
                    }
                }
                AddLeaves(missing, parent);
                return;
            }

            AddLeaves(entries, parent);
        }

        void AddLeaves(IEnumerable<LayoutEntry> entries, string parent)
        {
            foreach (var entry in entries) AddLeaf(entry, parent);
        }

        void AddLeaf(LayoutEntry entry, string parent)
        {
            var relativePath = basenameCollisions.Contains(entry.Assembly)
                ? Path.Combine(parent, Path.GetFileName(entry.Assembly.SourcePath), VariantKey(entry.Assembly))
                : Path.Combine(parent, Path.GetFileName(entry.Assembly.SourcePath));
            relativePaths.Add(entry.Assembly.SourcePath, relativePath);
        }
    }

    private static string[] GetAdditionalSegments(string sourcePath) =>
        Path.GetFileNameWithoutExtension(sourcePath).Split('.').Skip(1).ToArray();

    private static string CanonicalSegment(IEnumerable<string> segments) =>
        segments.Order(StringComparer.OrdinalIgnoreCase).ThenBy(value => value, StringComparer.Ordinal).First();

    private static bool IsSafeDirectorySegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment) || segment is "." or ".."
            || segment.EndsWith(' ') || segment.EndsWith('.')
            || segment.Any(character => character <= '\u001f')
            || segment.IndexOfAny(['<', '>', ':', '"', '/', '\\', '|', '?', '*']) >= 0)
            return false;

        var deviceName = segment.Split('.')[0];
        if (deviceName.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || deviceName.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || deviceName.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || deviceName.Equals("NUL", StringComparison.OrdinalIgnoreCase)) return false;
        if (deviceName.Length == 4 && (deviceName.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || deviceName.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && (deviceName[3] is >= '1' and <= '9' or '¹' or '²' or '³')) return false;
        return true;
    }

    private sealed record LayoutEntry(PlannedAssembly Assembly, string[] Segments);
    private sealed record SegmentGroup(string Name, List<LayoutEntry> Entries);

    private static string VariantKey(PlannedAssembly item)
    {
        var origin = item.SourcePath.Contains(Path.Combine("assembly", "GAC_32"), StringComparison.OrdinalIgnoreCase) ? "gac32"
                : item.SourcePath.Contains(Path.Combine("assembly", "GAC_64"), StringComparison.OrdinalIgnoreCase) ? "gac64"
                : item.SourcePath.Contains("GAC_MSIL", StringComparison.OrdinalIgnoreCase) ? "gacmsil" : "local";
        var hashInput = System.Text.Encoding.UTF8.GetBytes(string.Join("|", item.Identity.Name, item.Identity.Version,
            item.Identity.Culture, item.Identity.PublicKeyToken, item.ContentHash));
        return origin + "-" + Convert.ToHexStringLower(SHA256.HashData(hashInput));
    }
}
