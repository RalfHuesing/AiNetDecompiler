using System.Text;
using AiNetDecompiler.FileSystem;

namespace AiNetDecompiler.Output;

/// <summary>The ownership marker that makes an output directory disposable, and the reset that empties it.</summary>
internal sealed class DumpOwnership(string outputDirectory)
{
    internal const string MarkerName = ".ainetdecompiler";
    internal const string MarkerContent = "AiNetDecompiler:1\n";
    internal const string RunLogName = "last-run.log";

    internal string OutputDirectory => outputDirectory;

    private string MarkerPath => Path.Combine(outputDirectory, MarkerName);

    /// <summary>Rejects an unusable output root; an existing directory must carry the exact marker.</summary>
    internal void ValidateRoot()
    {
        RejectVolumeRoot();
        PathSafety.RejectReparseAncestors(outputDirectory);
        if (File.Exists(outputDirectory)) throw new InvalidOperationException("Output root is a file.");
        if (Directory.Exists(outputDirectory)) ValidateMarker(MarkerPath, MarkerContent);
        var logPath = Path.Combine(outputDirectory, RunLogName);
        PathSafety.RejectReparseAncestors(logPath);
        if (Directory.Exists(logPath)) throw new InvalidOperationException("Run log path is a directory.");
    }

    /// <summary>
    /// Empties a marked root or creates it with its marker. The root and its marker are never deleted,
    /// so a busy child or a process using the directory cannot leave a dump without ownership.
    /// </summary>
    internal void Reset()
    {
        ValidateRoot();
        if (Directory.Exists(outputDirectory))
        {
            OwnedTree.DeleteContents(outputDirectory, keep: MarkerPath);
            return;
        }
        Directory.CreateDirectory(outputDirectory);
        WriteMarker(MarkerPath, MarkerContent);
    }

    internal static void ValidateMarker(string path, string content)
    {
        PathSafety.RejectReparseAncestors(path);
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.Directory) != 0
            || !File.ReadAllBytes(path).SequenceEqual(Encoding.UTF8.GetBytes(content)))
            throw new InvalidOperationException($"Directory has no valid ownership marker: {Path.GetDirectoryName(path)}");
    }

    internal static void WriteMarker(string path, string content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(Encoding.UTF8.GetBytes(content));
    }

    private void RejectVolumeRoot()
    {
        var canonical = Path.GetFullPath(outputDirectory);
        var root = Path.GetPathRoot(canonical);
        if (root is not null && string.Equals(Path.TrimEndingDirectorySeparator(canonical),
                Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Output root cannot be a volume root: {canonical}");
    }
}
