namespace AiNetDecompiler.References;

internal sealed record ExportReferenceDiagnostic(string Code, string Message, bool IsError);

internal sealed record ExportReferenceClosure(
    AssemblyIdentityDto? Identity,
    IReadOnlyList<AssemblyReferenceDto> References,
    IReadOnlyList<ExportReferenceDiagnostic> Diagnostics,
    bool IsComplete);

internal static class ExportReferenceResolver
{
    internal static ExportReferenceClosure Resolve(string assemblyPath,
        Func<AssemblyReferenceDto, bool>? traverseReference = null,
        int maxDepth = AssemblyReferenceResolver.MaxReferenceDepth, int maxNodes = AssemblyReferenceResolver.MaxReferenceNodes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxDepth);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxNodes, 1);
        var result = new AssemblyReferenceResolver(traverseReference: traverseReference,
            maxDepth: maxDepth, maxNodes: maxNodes).Resolve(assemblyPath);
        return new(result.Identity, result.References,
            result.Diagnostics.Select(diagnostic => new ExportReferenceDiagnostic(diagnostic.Code,
                diagnostic.Message, diagnostic.Severity == AssemblyDiagnosticSeverity.Error)).ToList(), result.IsComplete);
    }
}
