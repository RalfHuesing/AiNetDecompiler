using System.Reflection.PortableExecutable;
using AiNetDecompiler.References;
using ICSharpCode.Decompiler.Metadata;

namespace AiNetDecompiler.Decompilation;

/// <summary>Resolves references only to the files proven by the reference closure; never searches by filename.</summary>
internal sealed class ProvenAssemblyDecompilerResolver(
    IAssemblyResolver fallback, IReadOnlyList<AssemblyReferenceEdge> references) : IAssemblyResolver, IDisposable
{
    private readonly Dictionary<string, PEFile> files = new(StringComparer.OrdinalIgnoreCase);

    public MetadataFile? Resolve(IAssemblyReference reference) => ResolveCore(reference);

    internal static bool IdentityMatches(AssemblyReferenceEdge candidate, IAssemblyReference reference) =>
        string.Equals(candidate.Name, reference.Name, StringComparison.OrdinalIgnoreCase)
        && string.Equals(candidate.Version, reference.Version?.ToString(), StringComparison.Ordinal)
        && string.Equals(candidate.Culture == "neutral" ? "" : candidate.Culture, reference.Culture ?? "", StringComparison.OrdinalIgnoreCase)
        && string.Equals(candidate.PublicKeyToken, Convert.ToHexString(reference.PublicKeyToken ?? []), StringComparison.OrdinalIgnoreCase);

    private MetadataFile? ResolveCore(IAssemblyReference reference)
    {
        var paths = references.Where(candidate => candidate.Resolved && candidate.ResolvedPath is not null
            && IdentityMatches(candidate, reference))
            .Select(candidate => candidate.ResolvedPath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count != 1) return null;
        lock (files)
        {
            if (!files.TryGetValue(paths[0], out var file))
            {
                file = new PEFile(paths[0], PEStreamOptions.PrefetchEntireImage);
                files.Add(paths[0], file);
            }
            return file;
        }
    }

    /// <summary>Holds nothing: proven paths come from the reference closure, not from file-system probing.</summary>
    public IDisposable? BeginSnapshot() => null;

    public MetadataFile? ResolveModule(MetadataFile mainModule, string moduleName) => fallback.ResolveModule(mainModule, moduleName);
    public Task<MetadataFile?> ResolveAsync(IAssemblyReference reference) => Task.FromResult(ResolveCore(reference));
    public Task<MetadataFile?> ResolveModuleAsync(MetadataFile mainModule, string moduleName) => fallback.ResolveModuleAsync(mainModule, moduleName);

    public void Dispose()
    {
        foreach (var file in files.Values) file.Dispose();
        files.Clear();
    }
}
