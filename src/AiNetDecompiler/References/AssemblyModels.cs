namespace AiNetDecompiler.References;

internal sealed record AssemblyIdentity(
    string Name,
    string Version,
    string Culture,
    string PublicKeyToken);

internal sealed record AssemblyReferenceEdge(
    string Name,
    string Version,
    string Culture,
    bool Resolved,
    string? ResolvedPath = null,
    string ResolutionState = "resolved",
    int Depth = 1,
    string? Diagnostic = null,
    string PublicKeyToken = "",
    string? ContentHash = null,
    string? SourceAssemblyPath = null,
    string? ResolutionProvenance = null)
{
    /// <summary>Resolved from the tool's own runtime directory: path and content depend on this machine and tool version.</summary>
    internal const string RuntimeProvenance = "runtime";

    internal bool IsRuntime => ResolutionProvenance == RuntimeProvenance;
}

/// <summary>Serialized into diagnostics.json as code, message and isError.</summary>
internal sealed record AssemblyDiagnostic(string Code, string Message, bool IsError = false);

internal sealed record AssemblyFingerprint(string Sha256);

internal sealed record AssemblyReferenceClosure(
    AssemblyIdentity? Identity,
    IReadOnlyList<AssemblyReferenceEdge> References,
    IReadOnlyList<AssemblyDiagnostic> Diagnostics,
    bool IsComplete = true);
