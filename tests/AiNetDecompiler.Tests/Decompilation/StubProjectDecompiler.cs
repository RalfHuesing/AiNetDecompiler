using AiNetDecompiler.Decompilation;
using AiNetDecompiler.References;

namespace AiNetDecompiler.Tests.Decompilation;

/// <summary>Replaces the ICSharpCode decompiler at the <see cref="IProjectDecompiler"/> boundary.</summary>
internal sealed class StubProjectDecompiler(Action<string, CancellationToken> run) : IProjectDecompiler
{
    public void DecompileProject(string assemblyPath, IReadOnlyList<AssemblyReferenceEdge> references, string stagingDirectory,
        string publishedDirectory, CancellationToken cancellationToken) => run(stagingDirectory, cancellationToken);
}
