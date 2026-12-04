using AiNetDecompiler.CommandLine;
using AiNetDecompiler.Planning;

namespace AiNetDecompiler;

internal static class Program
{
    internal static Task<int> Main(string[] args) => ExportCommandLine.InvokeAsync(args, RunAsync, Console.Out, Console.Error);

    private static async Task<int> RunAsync(ExportArguments parsed)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) => { eventArgs.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += handler;
        try { return await ExportCommand.ExecuteAsync(parsed, Console.Out, Console.Error, cancellation.Token).ConfigureAwait(false); }
        finally { Console.CancelKeyPress -= handler; }
    }
}
