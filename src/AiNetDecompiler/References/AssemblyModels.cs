namespace AiNetDecompiler.References;

internal sealed record AssemblyIdentityDto(
    string Name,
    string Version,
    string Culture,
    string PublicKeyToken);

internal sealed record AssemblyReferenceDto(
    string Name,
    string Version,
    string Culture,
    bool Resolved,
    string? ResolvedPath = null,
    string ResolutionState = "resolved",
    int Depth = 1,
    string? Diagnostic = null,
    string? SourceProjectPath = null,
    string PublicKeyToken = "",
    string? ContentHash = null,
    string? SourceAssemblyPath = null,
    string? ResolutionProvenance = null);

internal enum AssemblyDiagnosticSeverity
{
    Warning,
    Error,
}

internal sealed record AssemblyDiagnostic(
    string Code,
    string Message,
    AssemblyDiagnosticSeverity Severity = AssemblyDiagnosticSeverity.Warning);

internal sealed record AssemblyFingerprint(string CanonicalPath, string Sha256);

internal sealed record AssemblyReferenceResolution(
    AssemblyIdentityDto? Identity,
    IReadOnlyList<AssemblyReferenceDto> References,
    IReadOnlyList<AssemblyDiagnostic> Diagnostics,
    bool IsComplete = true);
