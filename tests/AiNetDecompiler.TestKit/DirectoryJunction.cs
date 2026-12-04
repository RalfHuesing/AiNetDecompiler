using System.Diagnostics;

namespace AiNetDecompiler.TestKit;

/// <summary>Creates NTFS directory junctions, which need no elevated privileges.</summary>
public static class DirectoryJunction
{
    public static void Create(string path, string target)
    {
        var start = new ProcessStartInfo("cmd.exe")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "/c", "mklink", "/J", path, target }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start cmd.exe.");
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"mklink /J failed with exit code {process.ExitCode}: {output}");
    }
}
