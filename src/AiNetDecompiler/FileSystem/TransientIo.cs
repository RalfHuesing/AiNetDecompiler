namespace AiNetDecompiler.FileSystem;

internal static class TransientIo
{
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromMilliseconds(25),
        TimeSpan.FromMilliseconds(50),
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(200),
    ];

    /// <summary>
    /// Runs a rename or delete, retrying a bounded number of times: antivirus and indexer handles on freshly written
    /// files briefly cause sharing violations on Windows. A persistent failure propagates unchanged.
    /// </summary>
    internal static void Run(Action operation)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                operation();
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              && attempt < RetryDelays.Length)
            {
                Thread.Sleep(RetryDelays[attempt]);
            }
        }
    }
}
