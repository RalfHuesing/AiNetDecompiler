using AiNetDecompiler.Decompilation;
using AiNetDecompiler.Output;
using AiNetDecompiler.Planning;

namespace AiNetDecompiler.Tests.Output;

internal sealed record RunResult(int ExitCode, string Output, string Errors, string Log)
{
    internal string Describe() => $"stdout:{Environment.NewLine}{Output}{Environment.NewLine}"
        + $"stderr:{Environment.NewLine}{Errors}{Environment.NewLine}last-run.log:{Environment.NewLine}{Log}";
}

internal static class ExportRunnerHarness
{
    /// <summary>Runs the export and fails with stdout, stderr and the run log when the exit code differs.</summary>
    internal static async Task<RunResult> RunAsync(ExportPlan plan, int expectedExitCode,
        Func<PlannedAssembly, string, CancellationToken, Task<AssemblyProjectExportResult>>? export = null,
        CancellationToken cancellationToken = default, int? maxDegreeOfParallelism = null)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var exitCode = await ExportRunner.RunAsync(plan, output, errors, cancellationToken, export, maxDegreeOfParallelism);
        var logPath = Path.Combine(plan.OutputDirectory, DumpOwnership.RunLogName);
        var result = new RunResult(exitCode, output.ToString(), errors.ToString(),
            File.Exists(logPath) ? await File.ReadAllTextAsync(logPath, CancellationToken.None) : "<no last-run.log>");
        Assert.True(exitCode == expectedExitCode, $"Expected exit code {expectedExitCode}, got {exitCode}.{Environment.NewLine}{result.Describe()}");
        return result;
    }
}
