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
    string? ResolutionProvenance = null);

/// <summary>Serialized into diagnostics.json as code, message and isError.</summary>
internal sealed record AssemblyDiagnostic(string Code, string Message, bool IsError = false);

internal sealed record AssemblyFingerprint(string Sha256);

internal sealed record AssemblyReferenceClosure(
    AssemblyIdentity? Identity,
    IReadOnlyList<AssemblyReferenceEdge> References,
    IReadOnlyList<AssemblyDiagnostic> Diagnostics,
    bool IsComplete = true);
