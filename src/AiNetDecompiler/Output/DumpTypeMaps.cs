using System.Text;
using AiNetDecompiler.FileSystem;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AiNetDecompiler.Output;

internal sealed record DumpTypeEntry(string Namespace, string Symbol, string SourcePath);

internal static class DumpTypeMaps
{
    internal static IReadOnlyList<DumpTypeEntry> Read(string stage, string childRelativePath,
        IEnumerable<string> sourcePaths, CancellationToken cancellationToken)
    {
        var entries = new HashSet<DumpTypeEntry>();
        foreach (var relativePath in sourcePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = Path.GetFullPath(Path.Combine(stage, relativePath));
            if (Path.IsPathRooted(relativePath) || !PathSafety.IsWithin(source, stage))
                throw new InvalidDataException("Type map source escaped staging.");
            PathSafety.RejectReparseAncestors(source);
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(source),
                new CSharpParseOptions(LanguageVersion.Preview), cancellationToken: cancellationToken);
            var path = Path.Combine(childRelativePath, relativePath).Replace('\\', '/');
            foreach (var declaration in tree.GetRoot(cancellationToken).DescendantNodes()
                .Where(node => node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ancestors = declaration.Ancestors().Reverse().ToArray();
                var ns = string.Join('.', ancestors.OfType<BaseNamespaceDeclarationSyntax>()
                    .Select(node => string.Join('.', node.Name.DescendantTokens()
                        .Where(token => token.IsKind(SyntaxKind.IdentifierToken)).Select(token => token.ValueText))));
                var types = ancestors.OfType<TypeDeclarationSyntax>().Append<SyntaxNode>(declaration).Select(Describe).ToArray();
                if (types.Any(type => type.Identifier.IsMissing)) continue;
                var name = string.Join('+', types.Select(type => type.Identifier.ValueText
                    + (type.Arity > 0 ? "`" + type.Arity : "")));
                entries.Add(new(ns, string.IsNullOrEmpty(ns) ? name : ns + "." + name, path));
            }
        }
        return entries.ToArray();
    }

    private static (SyntaxToken Identifier, int Arity) Describe(SyntaxNode declaration) => declaration switch
    {
        TypeDeclarationSyntax type => (type.Identifier, type.TypeParameterList?.Parameters.Count ?? 0),
        DelegateDeclarationSyntax @delegate => (@delegate.Identifier, @delegate.TypeParameterList?.Parameters.Count ?? 0),
        EnumDeclarationSyntax @enum => (@enum.Identifier, 0),
        _ => throw new ArgumentException("Not a type declaration.", nameof(declaration)),
    };

    internal static void Write(DumpOwnership owner, string root, IEnumerable<DumpTypeEntry> entries)
    {
        var ordered = entries.Distinct().OrderBy(entry => entry.Namespace, StringComparer.Ordinal)
            .ThenBy(entry => entry.Symbol, StringComparer.Ordinal).ThenBy(entry => entry.SourcePath, StringComparer.Ordinal).ToArray();
        owner.ValidateRoot();
        WriteMap(Path.Combine(root, "namespace-map.md"), "Namespace map", writer =>
        {
            foreach (var group in ordered.GroupBy(entry => entry.Namespace))
            {
                writer.WriteLine();
                writer.WriteLine("## " + (group.Key.Length == 0 ? "<global>" : group.Key));
                writer.WriteLine();
                foreach (var entry in group) WriteEntry(writer, entry);
            }
        });
        owner.ValidateRoot();
        WriteMap(Path.Combine(root, "symbol-map.md"), "Type symbol map", writer =>
        {
            foreach (var entry in ordered.OrderBy(entry => entry.Symbol, StringComparer.Ordinal)
                .ThenBy(entry => entry.SourcePath, StringComparer.Ordinal)) WriteEntry(writer, entry);
        });
    }

    private static void WriteMap(string path, string title, Action<TextWriter> writeEntries)
    {
        PathSafety.RejectReparseAncestors(path);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n" };
        writer.WriteLine("# " + title);
        writer.WriteLine();
        writer.WriteLine("Type declarations (class, record, record struct, struct, interface, enum, delegate) from published C# files. Paths are relative to this dump root and use `/`. Nested types use `+`; generic types use a backtick followed by their own parameter count. Multiple paths preserve partial declarations and assembly variants. `<global>` is the global namespace. These syntax indexes include recognizable declarations in partial source; consult `assemblies.json`, `last-run.log`, and the child manifest for completeness.");
        writer.WriteLine();
        writeEntries(writer);
    }

    private static void WriteEntry(TextWriter writer, DumpTypeEntry entry) =>
        writer.WriteLine($"- ``{entry.Symbol}`` -> ``{entry.SourcePath}``");
}
