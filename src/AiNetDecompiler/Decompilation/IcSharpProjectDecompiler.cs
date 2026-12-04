using System.Reflection.PortableExecutable;
using AiNetDecompiler.References;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.Metadata;

namespace AiNetDecompiler.Decompilation;

/// <summary>Writes a whole decompiled project for one assembly into an existing staging directory.</summary>
internal interface IProjectDecompiler
{
    /// <param name="publishedDirectory">Directory the staged project is moved to; paths inside the project file are relative to it.</param>
    void DecompileProject(string assemblyPath, IReadOnlyList<AssemblyReferenceEdge> references, string stagingDirectory,
        string publishedDirectory, CancellationToken cancellationToken);
}

internal sealed class IcSharpProjectDecompiler : IProjectDecompiler
{
    public void DecompileProject(string assemblyPath, IReadOnlyList<AssemblyReferenceEdge> references, string stagingDirectory,
        string publishedDirectory, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(stagingDirectory);
        using var module = new PEFile(assemblyPath, PEStreamOptions.PrefetchEntireImage);
        // Assemblies resolve only through ProvenAssemblyDecompilerResolver; this resolver serves multi-module
        // lookups, which read the main module's directory and use neither search directories nor a target framework.
        var moduleResolver = new UniversalAssemblyResolver(assemblyPath, throwOnError: false, targetFramework: null,
            streamOptions: PEStreamOptions.PrefetchEntireImage);
        using var provenResolver = new ProvenAssemblyDecompilerResolver(moduleResolver, references);
        using var debugInfo = PortablePdbDebugInfoProvider.TryOpen(module.Reader, Path.GetFullPath(assemblyPath));
        var published = Path.GetFullPath(publishedDirectory);
        var decompiler = new FaultIsolatingProjectDecompiler(
            new DecompilerSettings
            {
                RemoveDeadCode = true,
                YieldReturn = true,
                AsyncAwait = true,
            },
            provenResolver, new HintPathReferenceClassifier(references, published), published, debugInfo);
        decompiler.Decompile(module, stagingDirectory, cancellationToken);
    }
}
