namespace AiNetDecompiler.References;

internal static class ExportReferenceResolver
{
    internal static AssemblyReferenceClosure Resolve(string assemblyPath,
        Func<AssemblyReferenceEdge, bool>? traverseReference = null,
        int maxDepth = AssemblyReferenceResolver.MaxReferenceDepth, int maxNodes = AssemblyReferenceResolver.MaxReferenceNodes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxDepth);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxNodes, 1);
        return new AssemblyReferenceResolver(traverseReference: traverseReference,
            maxDepth: maxDepth, maxNodes: maxNodes).Resolve(assemblyPath);
    }
}
