using AiNetDecompiler.Diagnostics;
using AiNetDecompiler.Output;
using AiNetDecompiler.Planning;

namespace AiNetDecompiler.CommandLine;

/// <summary>Runs a parsed export request: preflight, dry-run report or export, and the exit code mapping.</summary>
internal static class ExportCommand
{
    internal const int Succeeded = 0;
    internal const int ExportFailed = 1;
    internal const int PreflightFailed = 2;

    internal static async Task<int> ExecuteAsync(ExportArguments parsed, TextWriter output, TextWriter errors,
        CancellationToken cancellationToken)
    {
        ExportPlan plan;
        try
        {
            plan = ExportPlanner.Create(parsed);
            new DumpOwnership(plan.OutputDirectory).ValidateRoot();
        }
        catch (Exception exception) when (FailurePolicy.IsExpected(exception))
        {
            await errors.WriteLineAsync($"Export preflight failed: {exception.Message}").ConfigureAwait(false);
            return PreflightFailed;
        }

        if (parsed.DryRun) return await ReportDryRunAsync(plan, output, errors).ConfigureAwait(false);

        if (plan.Assemblies.Count == 0)
        {
            await errors.WriteLineAsync("No managed assemblies remain selected. The existing dump was not replaced.").ConfigureAwait(false);
            foreach (var issue in plan.Issues) await WriteIssueAsync(errors, issue).ConfigureAwait(false);
            return PreflightFailed;
        }

        try { return await ExportRunner.RunAsync(plan, output, errors, cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) when (FailurePolicy.IsExpected(exception))
        {
            await errors.WriteLineAsync($"Export failed: {exception.Message}").ConfigureAwait(false);
            return ExportFailed;
        }
    }

    private static async Task<int> ReportDryRunAsync(ExportPlan plan, TextWriter output, TextWriter errors)
    {
        await output.WriteLineAsync($"Dry run: {plan.Assemblies.Count} assemblies selected; output: {plan.OutputDirectory}").ConfigureAwait(false);
        foreach (var item in plan.Assemblies)
        {
            await output.WriteLineAsync($"Selected ({(item.IsExplicit ? "source" : "dependency")}): {item.SourcePath}").ConfigureAwait(false);
            foreach (var reference in item.FilteredReferences)
                await output.WriteLineAsync($"Filtered reference: {reference.Reference.Name} ({reference.Rule})").ConfigureAwait(false);
        }

        foreach (var exclusion in plan.Exclusions)
            await output.WriteLineAsync($"Excluded: {exclusion.SourcePath} ({exclusion.Rule})").ConfigureAwait(false);
        foreach (var issue in plan.Issues) await WriteIssueAsync(errors, issue).ConfigureAwait(false);
        if (plan.Assemblies.Count == 0)
            await errors.WriteLineAsync("No managed assemblies remain selected.").ConfigureAwait(false);
        return plan.Assemblies.Count == 0 || plan.Issues.Count > 0 ? PreflightFailed : Succeeded;
    }

    private static Task WriteIssueAsync(TextWriter errors, ExportPlanIssue issue) =>
        errors.WriteLineAsync($"Plan issue: {issue.Input}: {issue.Error}");
}
