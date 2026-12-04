using System.Reflection.PortableExecutable;
using AiNetDecompiler.References;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.Metadata;

namespace AiNetDecompiler.Decompilation;

/// <summary>Writes a whole decompiled project for one assembly into an existing staging directory.</summary>
internal interface IProjectDecompiler
{
    void DecompileProject(string assemblyPath, IReadOnlyList<AssemblyReferenceEdge> references, string stagingDirectory,
        CancellationToken cancellationToken);
}

internal sealed class IcSharpProjectDecompiler : IProjectDecompiler
{
    public void DecompileProject(string assemblyPath, IReadOnlyList<AssemblyReferenceEdge> references, string stagingDirectory,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(stagingDirectory);
        using var module = new PEFile(assemblyPath, PEStreamOptions.PrefetchEntireImage);
        // Assemblies resolve only through ProvenAssemblyDecompilerResolver; this resolver serves multi-module
        // lookups, which read the main module's directory and use neither search directories nor a target framework.
        var moduleResolver = new UniversalAssemblyResolver(assemblyPath, throwOnError: false, targetFramework: null,
            streamOptions: PEStreamOptions.PrefetchEntireImage);
        using var provenResolver = new ProvenAssemblyDecompilerResolver(moduleResolver, references);
        var decompiler = new WholeProjectDecompiler(
            new DecompilerSettings
            {
                RemoveDeadCode = true,
                YieldReturn = true,
                AsyncAwait = true,
            },
            provenResolver,
            projectWriter: null,
            assemblyReferenceClassifier: null,
            debugInfoProvider: null);
        decompiler.DecompileProject(module, stagingDirectory, cancellationToken);
    }
}
