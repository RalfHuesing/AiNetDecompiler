namespace AiNetDecompiler.FileSystem;

/// <summary>Path containment and reparse-point checks shared by planning, decompilation and output.</summary>
internal static class PathSafety
{
    internal static bool IsWithin(string path, string root) => path.Equals(root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    internal static void RejectReparseAncestors(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            // FileSystemInfo reports (FileAttributes)-1 for a missing path instead of throwing.
            var attributes = new FileInfo(current).Attributes;
            if (attributes != (FileAttributes)(-1) && (attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Reparse point is unsafe for dump access: {current}");
        }
    }
}
