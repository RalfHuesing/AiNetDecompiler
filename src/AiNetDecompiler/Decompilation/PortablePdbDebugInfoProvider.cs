using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using ICSharpCode.Decompiler.DebugInfo;
using SequencePoint = ICSharpCode.Decompiler.DebugInfo.SequencePoint;

namespace AiNetDecompiler.Decompilation;

/// <summary>
/// Original local variable names from a portable PDB: the embedded one, otherwise a sidecar file next to the assembly
/// whose id matches the assembly's CodeView entry. Classic Windows PDBs and mismatching files are not used.
/// Sequence points and extra type info are not provided; the decompiler only needs names.
/// </summary>
internal sealed class PortablePdbDebugInfoProvider : IDebugInfoProvider, IDisposable
{
    private readonly MetadataReaderProvider readerProvider;
    private readonly MetadataReader metadata;

    private PortablePdbDebugInfoProvider(MetadataReaderProvider readerProvider, string description, string sourceFileName)
    {
        this.readerProvider = readerProvider;
        metadata = readerProvider.GetMetadataReader();
        Description = description;
        SourceFileName = sourceFileName;
    }

    public string Description { get; }

    public string SourceFileName { get; }

    /// <returns>The provider, or null when the assembly has no usable portable PDB. The caller disposes the provider.</returns>
    internal static PortablePdbDebugInfoProvider? TryOpen(PEReader peReader, string assemblyPath)
    {
        MetadataReaderProvider? readerProvider = null;
        try
        {
            var entries = peReader.ReadDebugDirectory();
            foreach (var entry in entries)
            {
                if (entry.Type != DebugDirectoryEntryType.EmbeddedPortablePdb) continue;
                readerProvider = peReader.ReadEmbeddedPortablePdbDebugDirectoryData(entry);
                return new(readerProvider, "Embedded portable PDB", assemblyPath);
            }

            var sidecarPath = Path.ChangeExtension(assemblyPath, ".pdb");
            if (!File.Exists(sidecarPath)) return null;
            readerProvider = TryOpenPortableImage(File.ReadAllBytes(sidecarPath), out var pdbId);
            if (readerProvider is null) return null;
            if (!entries.Any(entry => entry.IsPortableCodeView && MatchesCodeView(peReader, entry, pdbId)))
            {
                readerProvider.Dispose();
                return null;
            }

            return new(readerProvider, "Portable PDB", sidecarPath);
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            // The PDB only improves local names: a corrupt, locked or unreadable one must not fail the assembly.
            readerProvider?.Dispose();
            return null;
        }
    }

    public IList<SequencePoint> GetSequencePoints(MethodDefinitionHandle method) => [];

    public IList<Variable> GetVariables(MethodDefinitionHandle method)
    {
        var variables = new List<Variable>();
        foreach (var scopeHandle in metadata.GetLocalScopes(method))
        {
            foreach (var variableHandle in metadata.GetLocalScope(scopeHandle).GetLocalVariables())
            {
                var variable = metadata.GetLocalVariable(variableHandle);
                var name = metadata.GetString(variable.Name);
                if (name.Length > 0) variables.Add(new Variable(variable.Index, name));
            }
        }

        return variables;
    }

    public bool TryGetName(MethodDefinitionHandle method, int index, out string name)
    {
        foreach (var variable in GetVariables(method))
        {
            if (variable.Index != index) continue;
            name = variable.Name;
            return true;
        }

        name = "";
        return false;
    }

    public bool TryGetExtraTypeInfo(MethodDefinitionHandle method, int index, out PdbExtraTypeInfo extraTypeInfo)
    {
        extraTypeInfo = default;
        return false;
    }

    public void Dispose() => readerProvider.Dispose();

    // A classic Windows PDB (or any other non-portable file) is expected input and simply not used. The image is
    // validated lazily, so the metadata reader must be requested inside the try block.
    private static MetadataReaderProvider? TryOpenPortableImage(byte[] image, out ImmutableArray<byte> id)
    {
        var provider = MetadataReaderProvider.FromPortablePdbImage(ImmutableCollectionsMarshal.AsImmutableArray(image));
        try
        {
            id = provider.GetMetadataReader().DebugMetadataHeader?.Id ?? default;
            if (!id.IsDefault) return provider;
        }
        catch (BadImageFormatException)
        {
            id = default;
        }

        provider.Dispose();
        return null;
    }

    private static bool MatchesCodeView(PEReader peReader, DebugDirectoryEntry entry, ImmutableArray<byte> pdbId) =>
        new BlobContentId(peReader.ReadCodeViewDebugDirectoryData(entry).Guid, entry.Stamp) == new BlobContentId(pdbId);
}
