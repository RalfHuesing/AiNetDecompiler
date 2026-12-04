using System.Text;
using AiNetDecompiler.Output;

namespace AiNetDecompiler.Tests.Output;

[Trait("Category", "Component")]
public sealed class DumpOwnershipTests
{
    [Fact]
    public void Reset_DeletesMarkedContentsAndKeepsExactMarker()
    {
        using var temp = TestTempDirectory.Create("dump-reset-owned-");
        var dump = temp.GetPath("dump");
        var ownership = new DumpOwnership(dump);
        ownership.Reset();
        Directory.CreateDirectory(Path.Combine(dump, "foreign"));
        File.WriteAllText(Path.Combine(dump, "foreign", "data.txt"), "old data");
        File.WriteAllText(Path.Combine(dump, "old-report.json"), "old report");

        ownership.Reset();

        Assert.False(Directory.Exists(Path.Combine(dump, "foreign")));
        Assert.False(File.Exists(Path.Combine(dump, "old-report.json")));
        Assert.Equal(Encoding.UTF8.GetBytes(DumpOwnership.MarkerContent),
            File.ReadAllBytes(Path.Combine(dump, DumpOwnership.MarkerName)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reset_RejectsMissingOrAlteredMarkerWithoutDeletingContents(bool alterMarker)
    {
        using var temp = TestTempDirectory.Create("dump-reset-marker-");
        var dump = temp.GetPath("dump");
        var ownership = new DumpOwnership(dump);
        ownership.Reset();
        var marker = Path.Combine(dump, DumpOwnership.MarkerName);
        var sentinel = Path.Combine(dump, "keep.txt");
        File.WriteAllText(sentinel, "keep");
        if (alterMarker) File.WriteAllText(marker, DumpOwnership.MarkerContent + "extra");
        else File.Delete(marker);

        Assert.Throws<InvalidOperationException>(ownership.Reset);
        Assert.Equal("keep", File.ReadAllText(sentinel));
    }

    [Fact]
    public void Reset_RejectsVolumeRoot()
    {
        using var temp = TestTempDirectory.Create("dump-reset-volume-");
        var volumeRoot = Path.GetPathRoot(Path.GetFullPath(temp.DirectoryPath))
            ?? throw new InvalidOperationException("Temp directory has no root.");

        Assert.Throws<InvalidOperationException>(() => new DumpOwnership(volumeRoot).Reset());
    }

    [Fact]
    public void Reset_BusyChildFailsWithoutLosingOwnershipAndNextResetSucceeds()
    {
        using var temp = TestTempDirectory.Create("dump-reset-busy-");
        var dump = temp.GetPath("dump");
        var ownership = new DumpOwnership(dump);
        ownership.Reset();
        var marker = Path.Combine(dump, DumpOwnership.MarkerName);
        var busy = Path.Combine(dump, "busy.txt");
        File.WriteAllText(Path.Combine(dump, "other.txt"), "other");
        File.WriteAllText(busy, "busy");

        using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var failure = Record.Exception(ownership.Reset);

            Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
            Assert.Equal(Encoding.UTF8.GetBytes(DumpOwnership.MarkerContent), File.ReadAllBytes(marker));
            Assert.True(Directory.Exists(dump));
        }

        ownership.Reset();

        Assert.False(File.Exists(busy));
        Assert.False(File.Exists(Path.Combine(dump, "other.txt")));
        Assert.Equal(Encoding.UTF8.GetBytes(DumpOwnership.MarkerContent), File.ReadAllBytes(marker));
    }

    [Fact]
    public void Reset_RejectsReparseDescendantWithoutDeletingOutsideTarget()
    {
        using var temp = TestTempDirectory.Create("dump-reset-reparse-");
        var dump = temp.GetPath("dump");
        var ownership = new DumpOwnership(dump);
        ownership.Reset();
        var outside = temp.GetPath("outside");
        Directory.CreateDirectory(outside);
        var sentinel = Path.Combine(outside, "keep.txt");
        File.WriteAllText(sentinel, "keep");
        var junction = Path.Combine(dump, "redirect");
        DirectoryJunction.Create(junction, outside);
        try
        {
            Assert.Throws<InvalidOperationException>(ownership.Reset);
            Assert.Equal("keep", File.ReadAllText(sentinel));
        }
        finally { Directory.Delete(junction); }
    }

    [Fact]
    public void ValidateRoot_RejectsOutputBehindReparseAncestor()
    {
        using var temp = TestTempDirectory.Create("dump-root-ancestor-");
        var outside = temp.GetPath("outside");
        Directory.CreateDirectory(outside);
        var junction = temp.GetPath("redirect");
        DirectoryJunction.Create(junction, outside);
        try
        {
            Assert.Throws<InvalidOperationException>(() => new DumpOwnership(Path.Combine(junction, "dump")).ValidateRoot());
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        }
        finally { Directory.Delete(junction); }
    }

    [Fact]
    public void RunLock_RejectsSecondOwnerUntilFirstLeaseIsDisposed()
    {
        using var temp = TestTempDirectory.Create("dump-run-lock-");
        var dump = temp.GetPath("dump");
        using (RunLock.Acquire(dump))
        {
            Assert.Throws<InvalidOperationException>(() => RunLock.Acquire(dump));
            Assert.False(Directory.Exists(dump));
        }

        using var nextRun = RunLock.Acquire(dump);
    }
}
