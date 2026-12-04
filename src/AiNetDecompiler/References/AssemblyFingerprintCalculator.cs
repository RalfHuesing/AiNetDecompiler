using System.Security.Cryptography;

namespace AiNetDecompiler.References;

internal static class AssemblyFingerprintCalculator
{
    internal static AssemblyFingerprint Create(string assemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        var canonicalPath = Canonicalize(assemblyPath);
        if (!File.Exists(canonicalPath))
        {
            throw new FileNotFoundException("Assembly file not found.", canonicalPath);
        }

        using var stream = new FileStream(canonicalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return new AssemblyFingerprint(canonicalPath, Convert.ToHexString(SHA256.HashData(stream)));
    }

    internal static bool TryCreate(string? assemblyPath, out AssemblyFingerprint? fingerprint, out AssemblyDiagnostic? diagnostic)
    {
        fingerprint = null;
        diagnostic = null;
        if (string.IsNullOrWhiteSpace(assemblyPath))
        {
            diagnostic = new(AssemblyDiagnosticCodes.PathMissing, "Assembly path is missing or empty.", AssemblyDiagnosticSeverity.Error);
            return false;
        }

        try
        {
            fingerprint = Create(assemblyPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            diagnostic = new(AssemblyDiagnosticCodes.FingerprintFailed, $"Assembly fingerprint could not be calculated: {ex.Message}", AssemblyDiagnosticSeverity.Error);
            return false;
        }
    }

    internal static string Canonicalize(string assemblyPath)
    {
        var fullPath = Path.GetFullPath(assemblyPath);
        return Path.TrimEndingDirectorySeparator(fullPath);
    }
}
