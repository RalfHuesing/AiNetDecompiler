namespace AiNetDecompiler.FileSystem;

/// <summary>Deletes directory trees the caller owns, refusing to touch anything behind a reparse point.</summary>
internal static class OwnedTree
{
    /// <summary>
    /// Deletes everything below <paramref name="directory"/> except the optional <paramref name="keep"/> entry,
    /// which is a direct child. The directory itself stays. Reparse points are rejected up front and re-checked per entry.
    /// </summary>
    internal static void DeleteContents(string directory, string? keep = null)
    {
        PathSafety.RejectReparseTree(directory);
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory).ToArray())
        {
            if (keep is not null && string.Equals(entry, keep, StringComparison.OrdinalIgnoreCase)) continue;
            DeleteEntry(entry);
        }
    }

    /// <summary>Deletes <paramref name="directory"/> and everything below it.</summary>
    internal static void Delete(string directory)
    {
        DeleteContents(directory);
        TransientIo.Run(() => Directory.Delete(directory, recursive: false));
    }

    private static void DeleteEntry(string entry)
    {
        PathSafety.RejectReparsePoint(entry);
        if (!Directory.Exists(entry))
        {
            TransientIo.Run(() => File.Delete(entry));
            return;
        }
        foreach (var child in Directory.EnumerateFileSystemEntries(entry).ToArray()) DeleteEntry(child);
        TransientIo.Run(() => Directory.Delete(entry, recursive: false));
    }
}
