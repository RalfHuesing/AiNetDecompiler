namespace AiNetDecompiler.Output;

internal enum RunState { Running, Complete, Failed, Interrupted }

internal enum AssemblyState { Complete, Partial, Failed }

/// <summary>The serialized state strings are part of the dump contract (catalog runState, manifest completionState).</summary>
internal static class ExportStateNames
{
    internal static string ToWireString(this RunState state) => state switch
    {
        RunState.Running => "running",
        RunState.Complete => "complete",
        RunState.Failed => "failed",
        RunState.Interrupted => "interrupted",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    internal static string ToWireString(this AssemblyState state) => state switch
    {
        AssemblyState.Complete => "complete",
        AssemblyState.Partial => "partial",
        AssemblyState.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    internal static string ToLogLabel(this RunState state) => state switch
    {
        RunState.Complete => "RUN COMPLETE",
        RunState.Failed => "RUN FAILED",
        RunState.Interrupted => "RUN INTERRUPTED",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };
}
