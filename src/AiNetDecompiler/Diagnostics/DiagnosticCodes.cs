namespace AiNetDecompiler.Diagnostics;

/// <summary>Diagnostic codes written to diagnostics.json; the string values are part of the dump contract.</summary>
internal static class DiagnosticCodes
{
    internal const string DecompilationFailed = "assembly-decompilation-failed";
    internal const string DecompilationTimedOut = "assembly-decompilation-cancelled";
    internal const string DecompilationProjectMissing = "assembly-decompilation-project-missing";
    internal const string DecompiledFileEmptyOrInvalid = "assembly-type-decompilation-empty";
    internal const string DecompiledFileUnreadable = "assembly-type-decompilation-failed";
    internal const string ExportValidationFailed = "assembly-export-validation-failed";
    internal const string ExportProjectRepaired = "assembly-export-project-repaired";
    internal const string AssemblyPathMissing = "assembly-path-missing";
    internal const string FingerprintFailed = "assembly-fingerprint-failed";
    internal const string MetadataMissing = "assembly-metadata-missing";
    internal const string MetadataReadFailed = "assembly-metadata-read-failed";
    internal const string ReferenceUnresolved = "assembly-reference-unresolved";
    internal const string ReferenceAmbiguous = "assembly-reference-ambiguous";
    internal const string ReferenceIdentityMismatch = "assembly-reference-identity-mismatch";
    internal const string ReferenceEnumerationFailed = "assembly-reference-enumeration-failed";
    internal const string ReferenceInvalid = "assembly-reference-invalid";
    internal const string ReferenceCandidateInvalid = "assembly-reference-candidate-invalid";
    internal const string ReferenceCycle = "assembly-reference-cycle";
    internal const string ReferenceBoundary = "assembly-reference-boundary";
    internal const string GacCandidateFailed = "assembly-gac-candidate-failed";
    internal const string FrameworkCandidateFailed = "assembly-framework-candidate-failed";
}
