using System.CommandLine;
using System.CommandLine.Invocation;
using System.Globalization;
using AiNetDecompiler.Decompilation;
using AiNetDecompiler.Planning;

namespace AiNetDecompiler.CommandLine;

internal static class ExportCommandLine
{
    private const string GuideResourceName = "AiNetDecompiler.Documentation.usage.md";
    private const string SaveGuideCommand = "AiNetDecompiler.exe --doc guide > usage.md";

    // The largest timeout CancellationTokenSource.CancelAfter accepts is uint.MaxValue - 1 milliseconds.
    internal const int MaxTimeoutSeconds = 4_294_967;

    internal static async Task<int> InvokeAsync(string[] args, Func<ExportArguments, Task<int>> runAsync,
        TextWriter output, TextWriter errors)
    {
        var command = CreateCommand(out var readArguments);
        command.SetAction(parseResult => runAsync(readArguments(parseResult)));
        var result = command.Parse(args);
        var exitCode = await result.InvokeAsync(new InvocationConfiguration { Output = output, Error = errors }).ConfigureAwait(false);
        return result.Errors.Count > 0 && exitCode == 1 ? 2 : exitCode;
    }

    private static RootCommand CreateCommand(out Func<ParseResult, ExportArguments> readArguments)
    {
        var output = Values("--output", "Marked output dump directory (required exactly once for export).", single: true);
        var source = Values("--source", "Source file or recursively searched directory (required for export); repeat for multiple sources.");
        var include = Values("--include", "Filename glob for source directories (* and ?); repeat to select more patterns.", glob: true);
        var exclude = Values("--exclude", "Filename glob excluded from all exports, including dependencies; repeat for more patterns.", glob: true);
        var dependencies = Values("--dependencies", "Additional referenced assemblies: all (default) or none.", single: true);
        dependencies.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<string[]>()?.Any(value => value is not ("all" or "none")) == true)
                result.AddError("--dependencies must be 'all' or 'none'.");
        });
        var timeout = new Option<int>("--timeout")
        {
            Description = "Per-assembly decompilation timeout in seconds (positive integer).",
            HelpName = "seconds",
            DefaultValueFactory = _ => (int)AssemblyDecompiler.DefaultTimeout.TotalSeconds,
            CustomParser = result =>
            {
                var text = result.Tokens is [var token] ? token.Value : null;
                if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds is >= 1 and <= MaxTimeoutSeconds)
                    return seconds;
                result.AddError($"--timeout must be an integer from 1 to {MaxTimeoutSeconds} seconds.");
                return 0;
            },
        };
        var dryRun = new Option<bool>("--dry-run") { Description = "Show selection, exclusions and issues without writing or replacing the dump." };
        var documentation = new Option<string>("--doc")
        {
            Description = "Read embedded documentation: topics lists available topics; guide prints the guide.",
            Arity = ArgumentArity.ExactlyOne,
            HelpName = "topic",
        };
        documentation.Action = new DocumentationAction(documentation);
        var command = new RootCommand("Export readable source from selected managed assemblies without executing them. " +
            "Explore with --doc topics, then --doc guide. Documentation can be long; consider saving it to a file: " +
            SaveGuideCommand)
        {
            output, source, include, exclude, dependencies, timeout, dryRun, documentation,
        };
        command.Validators.Add(result =>
        {
            if (result.GetResult(documentation) is not null)
            {
                if (new Option[] { output, source, include, exclude, dependencies, timeout, dryRun }.Any(option => result.GetResult(option) is not null))
                    result.AddError("--doc cannot be combined with export options. Run documentation and export separately.");
                return;
            }
            if (result.GetResult(output) is null) result.AddError("Option '--output' is required for export.");
            if (result.GetResult(source) is null) result.AddError("Option '--source' is required for export.");
        });
        readArguments = result => new ExportArguments(ValidatedOutput(result.GetValue(output)), result.GetValue(source) ?? [])
        {
            Includes = result.GetValue(include) ?? [],
            Excludes = result.GetValue(exclude) ?? [],
            Dependencies = result.GetValue(dependencies)?.FirstOrDefault() == "none" ? ExportDependencyMode.None : ExportDependencyMode.All,
            DryRun = result.GetValue(dryRun),
            DecompilationTimeout = TimeSpan.FromSeconds(result.GetValue(timeout)),
        };
        return command;
    }

    // The option validators have already rejected anything but exactly one non-empty value.
    private static string ValidatedOutput(string[]? values) =>
        values is [var directory]
            ? directory
            : throw new InvalidOperationException("--output must be specified exactly once.");

    private sealed class DocumentationAction(Option<string> option) : SynchronousCommandLineAction
    {
        public override bool Terminating => true;
        public override bool ClearsParseErrors => false;

        public override int Invoke(ParseResult parseResult)
        {
            if (parseResult.Errors.Count > 0)
            {
                foreach (var error in parseResult.Errors)
                    parseResult.InvocationConfiguration.Error.WriteLine(error.Message);
                return 2;
            }
            var topic = parseResult.GetValue(option);
            var output = parseResult.InvocationConfiguration.Output;
            if (topic == "topics")
            {
                output.WriteLine("Embedded documentation topics:");
                output.WriteLine("  guide   Assembly selection, dependency policies, disposable output, agent navigation and exit codes.");
                output.WriteLine("Read with --doc guide. Documentation can be long; consider saving it to a file:");
                output.WriteLine("  " + SaveGuideCommand);
                return 0;
            }

            if (topic != "guide")
            {
                parseResult.InvocationConfiguration.Error.WriteLine($"Unknown documentation topic '{topic}'. Run --doc topics to list available topics.");
                return 2;
            }

            using var stream = typeof(ExportCommandLine).Assembly.GetManifestResourceStream(GuideResourceName)
                ?? throw new InvalidOperationException("Embedded usage documentation is missing.");
            using var reader = new StreamReader(stream);
            output.WriteLine("Documentation can be long; consider saving it to a file:");
            output.WriteLine("  " + SaveGuideCommand);
            output.WriteLine();
            output.Write(reader.ReadToEnd());
            return 0;
        }
    }

    private static Option<string[]> Values(string name, string description, bool single = false, bool glob = false)
    {
        var option = new Option<string[]>(name)
        {
            Description = description,
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
        };
        option.Validators.Add(result =>
        {
            var values = result.GetValueOrDefault<string[]>() ?? [];
            if (single && values.Length != 1) result.AddError($"{name} must be specified exactly once.");
            if (values.Any(string.IsNullOrWhiteSpace)) result.AddError($"{name} requires a non-empty value.");
            if (glob && values.Any(value => !ExportFilenamePattern.IsValid(value)))
                result.AddError($"{name} accepts filename globs with * and ? only, without paths, ** or invalid filename characters.");
        });
        return option;
    }
}
