using AiNetDecompiler.Decompilation;

namespace AiNetDecompiler.Planning;

internal enum ExportDependencyMode { All, None }

internal sealed record ExportArguments(string OutputDirectory, IReadOnlyList<string> Sources)
{
    internal IReadOnlyList<string> Includes { get; init; } = [];
    internal IReadOnlyList<string> Excludes { get; init; } = [];
    internal ExportDependencyMode Dependencies { get; init; } = ExportDependencyMode.All;
    internal bool DryRun { get; init; }
    /// <summary>Per-assembly decompilation timeout.</summary>
    internal TimeSpan DecompilationTimeout { get; init; } = AssemblyDecompiler.DefaultTimeout;
}
