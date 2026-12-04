namespace AiNetDecompiler.TestKit;

public static class SolutionRootLocator
{
    private const string SolutionFileName = "AiNetDecompiler.slnx";

    public static string Find()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFileName)))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException($"The root directory containing '{SolutionFileName}' was not found.");
    }
}
