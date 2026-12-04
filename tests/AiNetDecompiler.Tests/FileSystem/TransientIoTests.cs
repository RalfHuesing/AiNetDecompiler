using AiNetDecompiler.FileSystem;

namespace AiNetDecompiler.Tests.FileSystem;

[Trait("Category", "Unit")]
public sealed class TransientIoTests
{
    [Fact]
    public void Run_RetriesTransientFailuresUntilTheOperationSucceeds()
    {
        var attempts = 0;

        TransientIo.Run(() =>
        {
            attempts++;
            if (attempts < 3) throw new IOException("sharing violation");
        });

        Assert.Equal(3, attempts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Run_PropagatesPersistentFailureAfterBoundedAttempts(bool ioFailure)
    {
        var attempts = 0;

        var failure = Record.Exception(() => TransientIo.Run(() =>
        {
            attempts++;
            throw ioFailure ? new IOException("persistent") : new UnauthorizedAccessException("persistent");
        }));

        Assert.Equal(ioFailure ? typeof(IOException) : typeof(UnauthorizedAccessException), failure?.GetType());
        Assert.Equal("persistent", failure?.Message);
        Assert.InRange(attempts, 2, 10);
    }

    [Fact]
    public void Run_DoesNotRetryOtherFailures()
    {
        var attempts = 0;

        Assert.Throws<InvalidOperationException>(() => TransientIo.Run(() =>
        {
            attempts++;
            throw new InvalidOperationException("not transient");
        }));

        Assert.Equal(1, attempts);
    }
}
