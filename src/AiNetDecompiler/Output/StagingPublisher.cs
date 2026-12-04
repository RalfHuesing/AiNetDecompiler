using AiNetDecompiler.FileSystem;
using AiNetDecompiler.Planning;

namespace AiNetDecompiler.Output;

/// <summary>Owns the marked temporary root inside the dump: per-assembly stages and their atomic publication as children.</summary>
internal sealed class StagingPublisher(DumpOwnership ownership, ExportPlan plan)
{
    internal const string TemporaryRootName = ".ainetdecompiler-temp";
    internal const string TemporaryMarkerName = ".ainetdecompiler-tmp";
    internal const string TemporaryMarkerContent = "AiNetDecompiler.Temporary:1\n";
    internal const string StagePrefix = ".ainetdecompiler-stage-";

    private string TemporaryRoot => Path.Combine(ownership.OutputDirectory, TemporaryRootName);
    private string TemporaryMarkerPath => Path.Combine(TemporaryRoot, TemporaryMarkerName);

    internal void CreateTemporaryRoot()
    {
        ownership.ValidateRoot();
        if (Directory.Exists(TemporaryRoot) || File.Exists(TemporaryRoot)) DeleteTemporaryRoot();
        Directory.CreateDirectory(TemporaryRoot);
        DumpOwnership.WriteMarker(TemporaryMarkerPath, TemporaryMarkerContent);
    }

    internal string CreateStagingPath()
    {
        var path = Path.Combine(TemporaryRoot, StagePrefix + Guid.NewGuid().ToString("N"));
        ValidateStagingPath(path);
        return path;
    }

    internal void ValidateStagingPath(string path)
    {
        var canonical = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(canonical);
        if (!string.Equals(parent, TemporaryRoot, StringComparison.OrdinalIgnoreCase)
            || !IsUuidStageName(Path.GetFileName(canonical))
            || plan.Assemblies.Any(item => PathSafety.IsWithin(canonical, item.ChildPath)))
            throw new InvalidOperationException($"Invalid staging path: {path}");
        ValidateTemporaryRoot();
        PathSafety.RejectReparseTree(canonical);
    }

    internal void DeleteStaging(string path)
    {
        ValidateStagingPath(path);
        if (Directory.Exists(path)) OwnedTree.Delete(path);
    }

    /// <summary>Moves a validated stage to its planned child path; the stage is the only writer of that path.</summary>
    internal void Publish(string stage, string child)
    {
        ValidateStagingPath(stage);
        ValidateSelectedChild(child);
        if (Directory.Exists(child)) throw new InvalidOperationException("Selected child unexpectedly reappeared before publication.");
        if (Path.GetDirectoryName(child) is not { } parent)
            throw new InvalidOperationException($"Selected child has no parent directory: {child}");
        PathSafety.RejectReparseAncestors(parent);
        Directory.CreateDirectory(parent);
        TransientIo.Run(() => Directory.Move(stage, child));
    }

    /// <summary>The marker goes last, so an interrupted deletion leaves a directory the next reset can still clean.</summary>
    internal void DeleteTemporaryRoot()
    {
        ownership.ValidateRoot();
        if (File.Exists(TemporaryRoot)) throw new InvalidOperationException($"Temporary root is a file: {TemporaryRoot}");
        if (!Directory.Exists(TemporaryRoot)) return;
        ValidateTemporaryRoot();
        OwnedTree.DeleteContents(TemporaryRoot, keep: TemporaryMarkerPath);
        TransientIo.Run(() => File.Delete(TemporaryMarkerPath));
        TransientIo.Run(() => Directory.Delete(TemporaryRoot, recursive: false));
    }

    private void ValidateSelectedChild(string path)
    {
        var canonical = Path.GetFullPath(path);
        if (!plan.Assemblies.Any(item => item.ChildPath.Equals(canonical, StringComparison.OrdinalIgnoreCase))
            || !PathSafety.IsWithin(canonical, ownership.OutputDirectory)
            || string.Equals(canonical, ownership.OutputDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Path is not a selected dump child: {path}");
        PathSafety.RejectReparseTree(canonical);
        if (File.Exists(canonical)) throw new InvalidOperationException($"Selected child is a file: {path}");
    }

    private void ValidateTemporaryRoot()
    {
        ownership.ValidateRoot();
        PathSafety.RejectReparseAncestors(TemporaryRoot);
        if (!Directory.Exists(TemporaryRoot) || File.Exists(TemporaryRoot))
            throw new InvalidOperationException($"Temporary root is missing or is not a directory: {TemporaryRoot}");
        DumpOwnership.ValidateMarker(TemporaryMarkerPath, TemporaryMarkerContent);
    }

    private static bool IsUuidStageName(string name) =>
        name.StartsWith(StagePrefix, StringComparison.Ordinal) && Guid.TryParseExact(name[StagePrefix.Length..], "N", out _);
}
