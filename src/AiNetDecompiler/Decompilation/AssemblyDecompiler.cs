using System.Globalization;
using System.Text;
using AiNetDecompiler.Diagnostics;
using AiNetDecompiler.References;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace AiNetDecompiler.Decompilation;

internal sealed record DecompilationResult(
    IReadOnlyList<string> SourcePaths,
    IReadOnlyList<AssemblyDiagnostic> Diagnostics,
    bool IsComplete,
    string? ProjectFilePath = null);

/// <summary>Turns recoverable decompiler failures and timeouts into diagnostics; caller cancellation and fatal errors propagate.</summary>
internal sealed class AssemblyDecompiler
{
    internal static readonly string CurrentDecompilerVersion = typeof(DecompilerSettings).Assembly.GetName().Version?.ToString()
        ?? throw new InvalidOperationException("ICSharpCode.Decompiler has no assembly version.");
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(180);

    private readonly IProjectDecompiler projectDecompiler;
    private readonly TimeSpan timeout;

    internal AssemblyDecompiler(IProjectDecompiler? projectDecompiler = null, TimeSpan? timeout = null)
    {
        this.projectDecompiler = projectDecompiler ?? new IcSharpProjectDecompiler();
        this.timeout = timeout ?? DefaultTimeout;
    }

    /// <param name="publishedDirectory">Where the stage will be published; the project file's relative paths refer to it. Defaults to the stage.</param>
    internal DecompilationResult Decompile(string assemblyPath, string stagingDirectory,
        IReadOnlyList<AssemblyReferenceEdge> references, CancellationToken cancellationToken, string? publishedDirectory = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new List<AssemblyDiagnostic>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        try
        {
            deadline.CancelAfter(timeout);
            projectDecompiler.DecompileProject(assemblyPath, references, stagingDirectory,
                publishedDirectory ?? stagingDirectory, deadline.Token);
            return ReadProjectOutput(stagingDirectory, diagnostics, deadline.Token, true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            diagnostics.Add(new AssemblyDiagnostic(
                DiagnosticCodes.DecompilationTimedOut,
                "Full decompilation was aborted due to the configured timeout.", IsError: true));
            return new DecompilationResult([], diagnostics.ToList(), false);
        }
        catch (Exception ex) when (FailurePolicy.IsRecoverable(ex))
        {
            diagnostics.Add(new AssemblyDiagnostic(
                DiagnosticCodes.DecompilationFailed,
                ex is BadImageFormatException or MetadataFileNotSupportedException
                    ? $"{AssemblyReferenceResolver.NativeMetadataFailureMessage} Note: a managed .NET .dll or .exe with IL is required."
                    : $"Full decompilation failed: {ex.Message}", IsError: true));
            return ReadProjectOutput(stagingDirectory, diagnostics, CancellationToken.None, false);
        }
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
                DiagnosticCodes.DecompilationProjectMissing,
                "Full decompilation produced no .csproj file.", IsError: true));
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
                        DiagnosticCodes.DecompiledFileEmptyOrInvalid,
                        $"The decompiled file '{relativePath}' is empty."));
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
                            DiagnosticCodes.DecompiledFileEmptyOrInvalid,
                            $"The decompiled file '{relativePath}' contains syntax errors: {string.Join("; ", syntaxErrors.Select(diagnostic => diagnostic.Id + " " + diagnostic.GetMessage(CultureInfo.InvariantCulture)))}."));
                    }
                }

                sourcePaths.Add(path);
            }
            catch (IOException ex)
            {
                diagnostics.Add(new AssemblyDiagnostic(
                    DiagnosticCodes.DecompiledFileUnreadable,
                    $"The decompiled file '{relativePath}' could not be read: {ex.Message}"));
            }
        }

        var hasErrors = diagnostics.Any(diagnostic => diagnostic.IsError);
        return new DecompilationResult(sourcePaths, diagnostics.ToList(), initiallyComplete && !hasErrors, projectFilePath);
    }
}
