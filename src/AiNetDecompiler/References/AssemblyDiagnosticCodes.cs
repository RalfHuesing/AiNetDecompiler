namespace AiNetDecompiler.References;

/// <summary>Diagnostic codes are part of the dump's diagnostics.json contract.</summary>
internal static class AssemblyDiagnosticCodes
{
    internal const string DecompilationFailed = "assembly-decompilation-failed";
    internal const string DecompilationCancelled = "assembly-decompilation-cancelled";
    internal const string DocumentEmpty = "assembly-type-decompilation-empty";
    internal const string DocumentUnreadable = "assembly-type-decompilation-failed";
    internal const string ProjectMissing = "assembly-decompilation-project-missing";
    internal const string PathMissing = "assembly-path-missing";
    internal const string FingerprintFailed = "assembly-fingerprint-failed";
    internal const string MetadataMissing = "assembly-metadata-missing";
    internal const string MetadataReadFailed = "assembly-metadata-read-failed";
    internal const string ReferenceUnresolved = "assembly-reference-unresolved";
    internal const string ReferenceIdentityMismatch = "assembly-reference-identity-mismatch";
    internal const string ReferenceEnumerationFailed = "assembly-reference-enumeration-failed";
    internal const string ReferenceInvalid = "assembly-reference-invalid";
    internal const string ReferenceCandidateInvalid = "assembly-reference-candidate-invalid";
}
