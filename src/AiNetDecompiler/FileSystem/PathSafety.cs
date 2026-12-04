namespace AiNetDecompiler.FileSystem;

/// <summary>Path containment and reparse-point checks shared by planning, decompilation and output.</summary>
internal static class PathSafety
{
    internal static bool IsWithin(string path, string root) => path.Equals(root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks the path itself; a missing path is not a reparse point.</summary>
    internal static void RejectReparsePoint(string path)
    {
        // FileSystemInfo reports (FileAttributes)-1 for a missing path instead of throwing.
        var attributes = new FileInfo(path).Attributes;
        if (attributes != (FileAttributes)(-1) && (attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException($"Reparse point is unsafe for dump access: {path}");
    }

    internal static void RejectReparseAncestors(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            RejectReparsePoint(current);
    }

    /// <summary>Checks the path, its ancestors and every entry below it.</summary>
    internal static void RejectReparseTree(string path)
    {
        RejectReparseAncestors(path);
        if (!Directory.Exists(path)) return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories))
            RejectReparsePoint(entry);
    }
}
