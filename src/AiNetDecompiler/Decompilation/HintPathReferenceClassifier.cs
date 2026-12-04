using AiNetDecompiler.References;
using ICSharpCode.Decompiler.Metadata;

namespace AiNetDecompiler.Decompilation;

/// <summary>
/// Reports references whose path cannot be written as a portable <c>HintPath</c> as GAC assemblies, for which the project
/// writer omits the <c>HintPath</c>: runtime references point into the tool's install directory, and a path on another
/// root (volume or share) than the published child has no relative form, so the writer would emit a machine path.
/// </summary>
internal sealed class HintPathReferenceClassifier(IReadOnlyList<AssemblyReferenceEdge> references, string publishedDirectory)
    : AssemblyReferenceClassifier
{
    public override bool IsGacAssembly(IAssemblyReference reference) =>
        references.Any(edge => ProvenAssemblyDecompilerResolver.IdentityMatches(edge, reference) && OmitsHintPath(edge, publishedDirectory))
        || base.IsGacAssembly(reference);

    internal static bool OmitsHintPath(AssemblyReferenceEdge edge, string publishedDirectory) =>
        edge.IsRuntime || (edge.ResolvedPath is { } path
            && !string.Equals(Path.GetPathRoot(path), Path.GetPathRoot(publishedDirectory), StringComparison.OrdinalIgnoreCase));
}
