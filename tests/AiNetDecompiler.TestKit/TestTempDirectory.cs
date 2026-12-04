namespace AiNetDecompiler.TestKit;

/// <summary>Isolated, uniquely named directory below the repository's <c>temp</c> folder, deleted on dispose.</summary>
public sealed class TestTempDirectory : IDisposable
{
    private static readonly TimeSpan[] DeleteRetryDelays =
    [
        TimeSpan.FromMilliseconds(25),
        TimeSpan.FromMilliseconds(50),
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(200),
    ];

    private TestTempDirectory(string directoryPath) => DirectoryPath = directoryPath;

    public string DirectoryPath { get; }

    public static TestTempDirectory Create(string prefix = "ainet-test-")
    {
        var path = Path.Combine(SolutionRootLocator.Find(), "temp", prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return new TestTempDirectory(path);
    }

    public string GetPath(string relativePath) => Path.GetFullPath(Path.Combine(DirectoryPath, relativePath));

    public string CreateSubdirectory(string relativePath)
    {
        var path = GetPath(relativePath);
        Directory.CreateDirectory(path);
        return path;
    }

    public static implicit operator string(TestTempDirectory directory) => directory.DirectoryPath;

    public override string ToString() => DirectoryPath;

    public void Dispose()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                ClearReadOnlyAttributes(DirectoryPath);
                Directory.Delete(DirectoryPath, recursive: true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              && attempt < DeleteRetryDelays.Length)
            {
                Thread.Sleep(DeleteRetryDelays[attempt]);
            }
        }
    }

    private static void ClearReadOnlyAttributes(string path)
    {
        if (!Directory.Exists(path)) return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories))
            File.SetAttributes(entry, FileAttributes.Normal);
    }
}
