using AiNetDecompiler.Output;
using AiNetDecompiler.Planning;

namespace AiNetDecompiler.Tests.Output;

[Trait("Category", "Component")]
public sealed class StagingPublisherTests
{
    private sealed class Fixture : IDisposable
    {
        internal Fixture(string prefix)
        {
            Temp = TestTempDirectory.Create(prefix);
            var source = AssemblyTestHelper.EmitAssembly(Temp, "Root", "public class Root { }");
            Plan = ExportPlanner.Create(new(Temp.GetPath("dump"), [source]));
            var ownership = new DumpOwnership(Plan.OutputDirectory);
            ownership.Reset();
            Staging = new StagingPublisher(ownership, Plan);
            Staging.CreateTemporaryRoot();
        }

        internal TestTempDirectory Temp { get; }
        internal ExportPlan Plan { get; }
        internal StagingPublisher Staging { get; }
        internal string Dump => Plan.OutputDirectory;
        internal string TemporaryRoot => Path.Combine(Dump, StagingPublisher.TemporaryRootName);
        internal string Child => Plan.Assemblies[0].ChildPath;

        public void Dispose() => Temp.Dispose();
    }

    [Fact]
    public void TemporaryRoot_RequiresItsExactMarkerForStageOperationsAndCleanup()
    {
        using var fixture = new Fixture("staging-marker-");
        var marker = Path.Combine(fixture.TemporaryRoot, StagingPublisher.TemporaryMarkerName);
        var stage = fixture.Staging.CreateStagingPath();
        Assert.True(Guid.TryParseExact(Path.GetFileName(stage)[StagingPublisher.StagePrefix.Length..], "N", out _));
        Assert.Throws<InvalidOperationException>(() => fixture.Staging.ValidateStagingPath(
            Path.Combine(fixture.Dump, Path.GetFileName(stage))));
        Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(stage, "partial.txt"), "staged");
        File.WriteAllText(marker, "changed marker");

        Assert.Throws<InvalidOperationException>(() => fixture.Staging.ValidateStagingPath(stage));
        Assert.Throws<InvalidOperationException>(() => fixture.Staging.DeleteStaging(stage));
        Assert.Throws<InvalidOperationException>(fixture.Staging.DeleteTemporaryRoot);
        Assert.True(File.Exists(Path.Combine(stage, "partial.txt")));
    }

    [Fact]
    public void DeleteTemporaryRoot_RemovesOnlyTheMarkedTemporaryTree()
    {
        using var fixture = new Fixture("staging-delete-");
        Directory.CreateDirectory(Path.Combine(fixture.TemporaryRoot, StagingPublisher.StagePrefix + Guid.NewGuid().ToString("N")));

        fixture.Staging.DeleteTemporaryRoot();

        Assert.False(Directory.Exists(fixture.TemporaryRoot));
        Assert.True(File.Exists(Path.Combine(fixture.Dump, DumpOwnership.MarkerName)));
    }

    [Fact]
    public void DeleteTemporaryRoot_BusyStageFileKeepsTemporaryMarkerSoCleanupCanBeRepeated()
    {
        using var fixture = new Fixture("staging-busy-");
        var stage = fixture.Staging.CreateStagingPath();
        Directory.CreateDirectory(stage);
        var busy = Path.Combine(stage, "busy.cs");
        File.WriteAllText(busy, "busy");

        using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var failure = Record.Exception(fixture.Staging.DeleteTemporaryRoot);

            Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
            Assert.True(File.Exists(Path.Combine(fixture.TemporaryRoot, StagingPublisher.TemporaryMarkerName)));
        }

        fixture.Staging.DeleteTemporaryRoot();

        Assert.False(Directory.Exists(fixture.TemporaryRoot));
    }

    [Fact]
    public void Publish_MovesStageToItsPlannedChild()
    {
        using var fixture = new Fixture("staging-publish-");
        var stage = fixture.Staging.CreateStagingPath();
        Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(stage, "Root.cs"), "public class Root { }");

        fixture.Staging.Publish(stage, fixture.Child);

        Assert.False(Directory.Exists(stage));
        Assert.True(File.Exists(Path.Combine(fixture.Child, "Root.cs")));
    }

    [Fact]
    public void Publish_RejectsChildThatIsNotPlannedOrAlreadyExists()
    {
        using var fixture = new Fixture("staging-unplanned-");
        var stage = fixture.Staging.CreateStagingPath();
        Directory.CreateDirectory(stage);

        Assert.Throws<InvalidOperationException>(() => fixture.Staging.Publish(stage, Path.Combine(fixture.Dump, "Unplanned.dll")));
        Directory.CreateDirectory(fixture.Child);
        Assert.Throws<InvalidOperationException>(() => fixture.Staging.Publish(stage, fixture.Child));
        Assert.True(Directory.Exists(stage));
    }

    [Fact]
    public void Publish_RejectsOwnerDirectoryThatIsAJunctionWithoutWritingOutside()
    {
        using var fixture = new Fixture("staging-owner-junction-");
        var stage = fixture.Staging.CreateStagingPath();
        Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(stage, "Root.cs"), "public class Root { }");
        var outside = fixture.Temp.CreateSubdirectory("outside");
        var ownerDirectory = Path.GetDirectoryName(fixture.Child)
            ?? throw new InvalidOperationException("Child has no owner directory.");
        DirectoryJunction.Create(ownerDirectory, outside);
        try
        {
            Assert.Throws<InvalidOperationException>(() => fixture.Staging.Publish(stage, fixture.Child));

            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
            Assert.True(File.Exists(Path.Combine(stage, "Root.cs")));
        }
        finally { Directory.Delete(ownerDirectory); }
    }

    [Fact]
    public void Publish_RejectsStageContainingAJunctionWithoutTouchingItsTarget()
    {
        using var fixture = new Fixture("staging-stage-junction-");
        var stage = fixture.Staging.CreateStagingPath();
        Directory.CreateDirectory(stage);
        var outside = fixture.Temp.CreateSubdirectory("outside");
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
        var junction = Path.Combine(stage, "redirect");
        DirectoryJunction.Create(junction, outside);
        try
        {
            Assert.Throws<InvalidOperationException>(() => fixture.Staging.Publish(stage, fixture.Child));
            Assert.Throws<InvalidOperationException>(() => fixture.Staging.DeleteStaging(stage));

            Assert.False(Directory.Exists(fixture.Child));
            Assert.Equal("keep", File.ReadAllText(Path.Combine(outside, "keep.txt")));
        }
        finally { Directory.Delete(junction); }
    }
}
