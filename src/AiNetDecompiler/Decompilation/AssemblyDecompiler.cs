using System.Reflection.PortableExecutable;
using System.Text;
using AiNetDecompiler.References;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace AiNetDecompiler.Decompilation;

internal sealed record DecompilationResult(
    IReadOnlyList<string> SourcePaths,
    IReadOnlyList<AssemblyDiagnostic> Diagnostics,
    bool IsComplete,
    string? ProjectFilePath = null);

internal static class AssemblyDecompiler
{
    internal const string CurrentDecompilerVersion = "10.0.1.8346";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(180);

    internal static DecompilationResult Decompile(string assemblyPath, string stagingDirectory,
        AssemblyReferenceResolution references, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new List<AssemblyDiagnostic>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        try
        {
            deadline.CancelAfter(Timeout);
            return DecompileProject(assemblyPath, references, stagingDirectory, deadline.Token, diagnostics);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            diagnostics.Add(new AssemblyDiagnostic(
                AssemblyDiagnosticCodes.DecompilationCancelled,
                "Full decompilation was aborted due to the configured timeout.",
                AssemblyDiagnosticSeverity.Error));
            return new DecompilationResult([], diagnostics.ToList(), false);
        }
        catch (Exception ex) when (AssemblyProjectExporter.IsRecoverableFailure(ex))
        {
            diagnostics.Add(new AssemblyDiagnostic(
                AssemblyDiagnosticCodes.DecompilationFailed,
                ex is BadImageFormatException or MetadataFileNotSupportedException
                    ? $"{AssemblyReferenceResolver.NativeMetadataFailureMessage} Note: a managed .NET .dll or .exe with IL is required."
                    : $"Full decompilation failed: {ex.Message}",
                AssemblyDiagnosticSeverity.Error));
            return ReadProjectOutput(stagingDirectory, diagnostics, CancellationToken.None, false);
        }
    }

    private static DecompilationResult DecompileProject(
        string assemblyPath,
        AssemblyReferenceResolution references,
        string stagingDirectory,
        CancellationToken cancellationToken,
        ICollection<AssemblyDiagnostic> diagnostics)
    {
        Directory.CreateDirectory(stagingDirectory);
        using var module = new PEFile(assemblyPath, PEStreamOptions.PrefetchEntireImage);
        var targetFrameworkId = module.DetectTargetFrameworkId();
        var resolver = new UniversalAssemblyResolver(
            assemblyPath,
            throwOnError: false,
            targetFrameworkId,
            streamOptions: PEStreamOptions.PrefetchEntireImage);
        var assemblyDirectory = Path.GetDirectoryName(assemblyPath);
        if (!string.IsNullOrWhiteSpace(assemblyDirectory)) resolver.AddSearchDirectory(assemblyDirectory);
        var extraDirectories = references.References
            .Where(reference => reference.Resolved && !string.IsNullOrWhiteSpace(reference.ResolvedPath))
            .Select(reference => Path.GetDirectoryName(reference.ResolvedPath))
            .Where(dir => !string.IsNullOrWhiteSpace(dir))
            .Select(dir => dir!)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var extraDirectory in extraDirectories)
        {
            resolver.AddSearchDirectory(extraDirectory);
        }

        using var provenResolver = new ProvenAssemblyDecompilerResolver(resolver, references.References);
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
        return ReadProjectOutput(stagingDirectory, diagnostics, cancellationToken, true);
    }

    private static DecompilationResult ReadProjectOutput(
        string stagingDirectory,
        ICollection<AssemblyDiagnostic> diagnostics,
        CancellationToken cancellationToken,
        bool initiallyComplete)
    {
        var projectFilePath = Directory.Exists(stagingDirectory)
            ? Directory.EnumerateFiles(stagingDirectory, "*.csproj", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()
            : null;
        if (projectFilePath is null)
        {
            diagnostics.Add(new AssemblyDiagnostic(
                AssemblyDiagnosticCodes.ProjectMissing,
                "Full decompilation produced no .csproj file.",
                AssemblyDiagnosticSeverity.Error));
            return new DecompilationResult([], diagnostics.ToList(), false);
        }

        var sourcePaths = new List<string>();
        foreach (var path in Directory.EnumerateFiles(stagingDirectory, "*.cs", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relativePath = Path.GetRelativePath(stagingDirectory, path).Replace('\\', '/');
            try
            {
                var source = File.ReadAllText(path, new UTF8Encoding(false, true));
                if (string.IsNullOrWhiteSpace(source))
                {
                    diagnostics.Add(new AssemblyDiagnostic(
                        AssemblyDiagnosticCodes.DocumentEmpty,
                        $"The decompiled file '{relativePath}' is empty.",
                        AssemblyDiagnosticSeverity.Warning));
                }
                else
                {
                    var syntaxErrors = CSharpSyntaxTree.ParseText(source)
                        .GetDiagnostics(cancellationToken)
                        .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                        .Take(3)
                        .ToList();
                    if (syntaxErrors.Count > 0)
                    {
                        diagnostics.Add(new AssemblyDiagnostic(
                            AssemblyDiagnosticCodes.DocumentEmpty,
                            $"The decompiled file '{relativePath}' contains syntax errors: {string.Join("; ", syntaxErrors.Select(diagnostic => diagnostic.Id + " " + diagnostic.GetMessage()))}.",
                            AssemblyDiagnosticSeverity.Warning));
                    }
                }

                sourcePaths.Add(path);
            }
            catch (IOException ex)
            {
                diagnostics.Add(new AssemblyDiagnostic(
                    AssemblyDiagnosticCodes.DocumentUnreadable,
                    $"The decompiled file '{relativePath}' could not be read: {ex.Message}",
                    AssemblyDiagnosticSeverity.Warning));
            }
        }

        var hasErrors = diagnostics.Any(diagnostic => diagnostic.Severity == AssemblyDiagnosticSeverity.Error);
        return new DecompilationResult(sourcePaths, diagnostics.ToList(), initiallyComplete && !hasErrors, projectFilePath);
    }
}
