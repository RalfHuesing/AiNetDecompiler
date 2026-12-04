using AiNetDecompiler.References;
using ICSharpCode.Decompiler.Metadata;

namespace AiNetDecompiler.Decompilation;

/// <summary>
/// Reports references taken from the tool's own runtime as GAC assemblies, for which the project writer omits the
/// <c>HintPath</c>: that path points into the tool's install directory and means nothing on another machine.
/// </summary>
internal sealed class RuntimeReferenceClassifier(IReadOnlyList<AssemblyReferenceEdge> references) : AssemblyReferenceClassifier
{
    public override bool IsGacAssembly(IAssemblyReference reference) =>
        references.Any(edge => edge.IsRuntime && ProvenAssemblyDecompilerResolver.IdentityMatches(edge, reference))
        || base.IsGacAssembly(reference);
}
