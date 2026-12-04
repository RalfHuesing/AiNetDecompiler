using System.Text;
using AiNetDecompiler.Decompilation;
using AiNetDecompiler.Diagnostics;
using AiNetDecompiler.Planning;
using ExportAssemblyAsync = System.Func<AiNetDecompiler.Planning.PlannedAssembly, string, System.Threading.CancellationToken,
    System.Threading.Tasks.Task<AiNetDecompiler.Decompilation.AssemblyProjectExportResult>>;

namespace AiNetDecompiler.Output;

internal static class ExportRunner
{
    internal static async Task<int> RunAsync(ExportPlan plan, TextWriter output, TextWriter errors,
        CancellationToken cancellationToken = default,
        ExportAssemblyAsync? export = null,
        int? maxDegreeOfParallelism = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(errors);
        var degree = maxDegreeOfParallelism ?? Math.Max(1, Environment.ProcessorCount - 2);
        if (degree < 1) throw new ArgumentOutOfRangeException(nameof(maxDegreeOfParallelism));

        var decompiler = new AssemblyDecompiler(timeout: plan.Arguments.DecompilationTimeout);
        export ??= (item, stage, token) => AssemblyProjectExporter.ExportAsync(item.SourcePath, stage,
            item.Identity, item.ContentHash, item.DecompilationReferences, token, decompiler, item.ChildPath);

        var ownership = new DumpOwnership(plan.OutputDirectory);
        var staging = new StagingPublisher(ownership, plan);
        using var runLock = RunLock.Acquire(plan.OutputDirectory);
        ownership.Reset();
        staging.CreateTemporaryRoot();
        var temporaryCleanupAttempted = false;
        try
        {
            await using var logStream = new FileStream(Path.Combine(plan.OutputDirectory, DumpOwnership.RunLogName),
                FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            await using var log = new StreamWriter(logStream, new UTF8Encoding(false)) { AutoFlush = true };
            using var logGate = new SemaphoreSlim(1, 1);

            var childPaths = plan.Assemblies.ToDictionary(item => item.SourcePath, item => item.ChildRelativePath,
                StringComparer.OrdinalIgnoreCase);
            var run = new RunContext(plan, ownership, staging, new RunReporter(log, logGate, output, errors),
                Guid.NewGuid().ToString("N"), degree, childPaths);
            await StartRunAsync(run).ConfigureAwait(false);
            var outcome = await ExportAssembliesAsync(run, export, cancellationToken).ConfigureAwait(false);
            await PublishStagesAsync(run, outcome.Results).ConfigureAwait(false);

            temporaryCleanupAttempted = true;
            var cleanupFailure = await DeleteTemporaryRootAsync(run).ConfigureAwait(false);
            return await FinishRunAsync(run, outcome, cleanupFailure).ConfigureAwait(false);
        }
        finally
        {
            if (!temporaryCleanupAttempted) staging.DeleteTemporaryRoot();
        }
    }

    private static async Task StartRunAsync(RunContext run)
    {
        var plan = run.Plan;
        DumpNavigationArtifacts.WriteReadme(run.Ownership, plan.OutputDirectory);
        DumpNavigationArtifacts.WriteCatalog(run.Ownership, plan.OutputDirectory, run.RunId, RunState.Running, run.Count, 0, 0, []);
        await run.Reporter.WriteOutputAsync($"RUN START selected={run.Count} workers={run.Workers}").ConfigureAwait(false);
        foreach (var issue in plan.Issues)
        {
            var label = issue.BlocksAssembly ? "INPUT FAILURE" : "CLOSURE LIMITATION";
            await run.Reporter.WriteErrorAsync($"{label}: {ShortPath(issue.Input)}: {ShortMessage(issue.Error)}").ConfigureAwait(false);
        }
    }

    private static async Task<ExportOutcome> ExportAssembliesAsync(RunContext run, ExportAssemblyAsync export,
        CancellationToken cancellationToken)
    {
        var results = new WorkResult?[run.Count];
        var interrupted = false;
        string? runFailure = null;
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, run.Count),
                new ParallelOptions { MaxDegreeOfParallelism = run.Workers, CancellationToken = cancellationToken },
                async (index, token) => { results[index] = await ExportOneAsync(run, index, export, token).ConfigureAwait(false); })
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            interrupted = true;
        }
        catch (Exception exception) when (FailurePolicy.IsRecoverable(exception))
        {
            runFailure = exception.Message;
            await run.Reporter.WriteErrorAsync($"RUN ERROR: {ShortMessage(exception.Message)}").ConfigureAwait(false);
        }

        return new(results, interrupted, runFailure);
    }

    /// <summary>Exports one assembly into its own stage. Failures become a failed result; cancellation is rethrown after cleanup.</summary>
    private static async Task<WorkResult> ExportOneAsync(RunContext run, int index, ExportAssemblyAsync export,
        CancellationToken token)
    {
        var item = run.Plan.Assemblies[index];
        var label = $"[{index + 1}/{run.Count}] {ShortPath(item.SourcePath)}";
        await run.Reporter.WriteOutputAsync($"START {label}").ConfigureAwait(false);
        if (run.BlockingIssues.TryGetValue(item.SourcePath, out var issue))
            return await FailAsync(run, item, label, null, issue.Error).ConfigureAwait(false);

        string? stage = null;
        try
        {
            stage = run.Staging.CreateStagingPath();
            Directory.CreateDirectory(stage);
            token.ThrowIfCancellationRequested();
            var result = await export(item, stage, token).ConfigureAwait(false);
            if (result.ProjectRelativePath is null || result.SourceRelativePaths.Count == 0)
            {
                var details = string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message));
                throw new InvalidDataException(string.IsNullOrWhiteSpace(details)
                    ? "Decompilation produced no usable project or C# source files."
                    : details);
            }

            run.Staging.ValidateStagingPath(stage);
            AssemblyProjectExporter.ValidateArtifacts(stage, result.ProjectRelativePath, result.SourceRelativePaths);
            ChildArtifactWriter.WriteSolution(stage, result.ProjectRelativePath, item.Identity, result.ContentHash ?? item.ContentHash);
            var state = IsPartial(item, result) ? AssemblyState.Partial : AssemblyState.Complete;
            ChildArtifactWriter.WriteManifest(item, stage, result, run.RunId, state, run.ChildPaths);
            var types = DumpTypeMaps.Read(stage, item.ChildRelativePath, result.SourceRelativePaths, token);
            return new(item, stage, state, null, types);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await FailAsync(run, item, label, stage, "Export interrupted.").ConfigureAwait(false);
            throw;
        }
        catch (Exception exception) when (FailurePolicy.IsRecoverable(exception))
        {
            return await FailAsync(run, item, label, stage, exception.Message).ConfigureAwait(false);
        }
    }

    private static async Task<WorkResult> FailAsync(RunContext run, PlannedAssembly item, string label, string? stage, string error)
    {
        var cleanup = stage is null ? null : TryDeleteStaging(run.Staging, stage);
        var message = cleanup is null ? error : $"{error}; {cleanup}";
        await run.Reporter.WriteErrorAsync($"FAILURE {label}: {ShortMessage(message)}").ConfigureAwait(false);
        return new(item, null, AssemblyState.Failed, message, []);
    }

    // Publish successful stages serially in deterministic plan order.
    private static async Task PublishStagesAsync(RunContext run, WorkResult?[] results)
    {
        for (var index = 0; index < run.Count; index++)
        {
            var result = results[index];
            if (result?.StagePath is not { } stage) continue;
            try
            {
                run.Staging.Publish(stage, result.Item.ChildPath);
                await run.Reporter.WriteOutputAsync($"PUBLISHED [{index + 1}/{run.Count}] {ShortPath(result.Item.ChildPath)} ({result.State.ToWireString()})")
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (FailurePolicy.IsRecoverable(exception))
            {
                results[index] = result with { State = AssemblyState.Failed, Error = exception.Message };
                await run.Reporter.WriteErrorAsync($"FAILURE [{index + 1}/{run.Count}] {ShortPath(result.Item.SourcePath)}: {ShortMessage(exception.Message)}")
                    .ConfigureAwait(false);
            }
        }
    }

    private static async Task<string?> DeleteTemporaryRootAsync(RunContext run)
    {
        string? cleanupFailure = null;
        try { run.Staging.DeleteTemporaryRoot(); }
        catch (Exception exception) when (FailurePolicy.IsRecoverable(exception))
        {
            cleanupFailure = exception.Message;
            await run.Reporter.WriteErrorAsync($"TEMP CLEANUP FAILURE: {ShortMessage(exception.Message)}").ConfigureAwait(false);
        }

        return cleanupFailure;
    }

    private static async Task<int> FinishRunAsync(RunContext run, ExportOutcome outcome, string? cleanupFailure)
    {
        var results = outcome.Results;
        var failed = results.Count(result => result is null or { State: AssemblyState.Failed })
            + CountUnattributedIssues(run.Plan)
            + (outcome.RunFailure is null ? 0 : 1) + (cleanupFailure is null ? 0 : 1);
        var published = results.OfType<WorkResult>().Where(result => result.State != AssemblyState.Failed).ToArray();
        var partial = published.Count(result => result.State == AssemblyState.Partial);
        DumpTypeMaps.Write(run.Ownership, run.Plan.OutputDirectory, published.SelectMany(result => result.Types));
        var runState = outcome.Interrupted ? RunState.Interrupted : failed > 0 ? RunState.Failed : RunState.Complete;
        DumpNavigationArtifacts.WriteCatalog(run.Ownership, run.Plan.OutputDirectory, run.RunId, runState, run.Count, partial, failed,
            published.Select(result => new PublishedAssembly(result.Item, result.State)));
        await run.Reporter.WriteOutputAsync($"{runState.ToLogLabel()} exported={published.Length} partial={partial} failed={failed}")
            .ConfigureAwait(false);
        return runState == RunState.Complete ? 0 : 1;
    }

    // Blocking issues of planned assemblies are already counted through their failed results.
    private static int CountUnattributedIssues(ExportPlan plan) =>
        plan.Issues.Count(issue => !issue.BlocksAssembly || issue.SourcePath is null
            || !plan.Assemblies.Any(item => item.SourcePath.Equals(issue.SourcePath, StringComparison.OrdinalIgnoreCase)));

    private static bool IsPartial(PlannedAssembly item, AssemblyProjectExportResult result) =>
        !result.IsComplete || !item.Closure.IsComplete || result.Diagnostics.Count > 0
        || item.Closure.References.Any(reference => !reference.Resolved);

    private static string? TryDeleteStaging(StagingPublisher staging, string stage)
    {
        try
        {
            staging.DeleteStaging(stage);
            return null;
        }
        catch (Exception exception) when (FailurePolicy.IsRecoverable(exception))
        {
            // Continue only while the root, temporary marker, and remaining stage tree still validate.
            staging.ValidateStagingPath(stage);
            return $"staging cleanup failed: {ShortMessage(exception.Message)}";
        }
    }

    private static string ShortPath(string path)
    {
        var fileName = Path.GetFileName(path);
        var parent = Path.GetFileName(Path.GetDirectoryName(path));
        return string.IsNullOrEmpty(parent) ? fileName : Path.Combine(parent, fileName);
    }

    private static string ShortMessage(string message)
    {
        var oneLine = string.Join(' ', message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return oneLine.Length <= 240 ? oneLine : oneLine[..237] + "...";
    }

    private sealed record WorkResult(PlannedAssembly Item, string? StagePath, AssemblyState State,
        string? Error, IReadOnlyList<DumpTypeEntry> Types);

    private sealed record ExportOutcome(WorkResult?[] Results, bool Interrupted, string? RunFailure);

    private sealed class RunContext(ExportPlan plan, DumpOwnership ownership, StagingPublisher staging,
        RunReporter reporter, string runId, int workers, IReadOnlyDictionary<string, string> childPaths)
    {
        internal ExportPlan Plan { get; } = plan;
        internal DumpOwnership Ownership { get; } = ownership;
        internal StagingPublisher Staging { get; } = staging;
        internal RunReporter Reporter { get; } = reporter;
        internal string RunId { get; } = runId;
        internal int Workers { get; } = workers;
        /// <summary>Planned child relative path by source path, used to link dependencies to their children.</summary>
        internal IReadOnlyDictionary<string, string> ChildPaths { get; } = childPaths;
        internal int Count => Plan.Assemblies.Count;

        /// <summary>The last blocking issue per planned source path.</summary>
        internal IReadOnlyDictionary<string, ExportPlanIssue> BlockingIssues { get; } = IndexBlockingIssues(plan);

        private static Dictionary<string, ExportPlanIssue> IndexBlockingIssues(ExportPlan plan)
        {
            var index = new Dictionary<string, ExportPlanIssue>(StringComparer.OrdinalIgnoreCase);
            foreach (var issue in plan.Issues)
                if (issue.BlocksAssembly && issue.SourcePath is { } path) index[path] = issue;
            return index;
        }
    }

    private sealed class RunReporter(StreamWriter log, SemaphoreSlim gate, TextWriter output, TextWriter errors)
    {
        internal Task WriteOutputAsync(string line) => WriteLineAsync(output, line);

        internal Task WriteErrorAsync(string line) => WriteLineAsync(errors, line);

        private async Task WriteLineAsync(TextWriter destination, string line)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await log.WriteLineAsync(line).ConfigureAwait(false);
                await destination.WriteLineAsync(line).ConfigureAwait(false);
            }
            finally { gate.Release(); }
        }
    }
}
