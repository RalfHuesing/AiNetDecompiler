using AiNetDecompiler.CommandLine;
using AiNetDecompiler.Planning;

namespace AiNetDecompiler.Tests.CommandLine;

[Trait("Category", "Component")]
public sealed class ExportCommandTests
{
    [Fact]
    public async Task DryRun_ListsSelectionWithoutCreatingTheDump()
    {
        using var temp = TestTempDirectory.Create("export-command-dry-");
        var source = AssemblyTestHelper.EmitAssembly(temp, "OwnApp", "public class Root { }");
        var dump = temp.GetPath("dump");

        var result = await ExecuteAsync(new(dump, [source]) { DryRun = true });

        Assert.Equal(ExportCommand.Succeeded, result.ExitCode);
        Assert.Empty(result.Errors);
        Assert.Contains($"Dry run: 1 assemblies selected; output: {dump}", result.Output, StringComparison.Ordinal);
        Assert.Contains($"Selected (source): {source}", result.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(dump));
    }

    [Fact]
    public async Task DryRun_ReportsPlanIssuesAndFailsWithPreflightExitCode()
    {
        using var temp = TestTempDirectory.Create("export-command-dry-issue-");
        var source = AssemblyTestHelper.EmitAssembly(temp, "OwnApp", "public class Root { }");
        var native = temp.GetPath("native.dll");
        await File.WriteAllTextAsync(native, "not managed");

        var result = await ExecuteAsync(new(temp.GetPath("dump"), [source, native]) { DryRun = true });

        Assert.Equal(ExportCommand.PreflightFailed, result.ExitCode);
        Assert.Contains($"Selected (source): {source}", result.Output, StringComparison.Ordinal);
        Assert.Contains($"Plan issue: {native}:", result.Errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "No managed assemblies remain selected.")]
    [InlineData(false, "No managed assemblies remain selected. The existing dump was not replaced.")]
    public async Task EmptySelection_FailsWithPreflightExitCodeAndLeavesTheDumpAbsent(bool dryRun, string expected)
    {
        using var temp = TestTempDirectory.Create("export-command-empty-");
        var native = temp.GetPath("native.dll");
        await File.WriteAllTextAsync(native, "not managed");
        var dump = temp.GetPath("dump");

        var result = await ExecuteAsync(new(dump, [native]) { DryRun = dryRun });

        Assert.Equal(ExportCommand.PreflightFailed, result.ExitCode);
        Assert.Contains(expected, result.Errors, StringComparison.Ordinal);
        Assert.Contains($"Plan issue: {native}:", result.Errors, StringComparison.Ordinal);
        Assert.False(Directory.Exists(dump));
    }

    [Fact]
    public async Task UnownedOutputDirectory_FailsPreflightWithoutTouchingIt()
    {
        using var temp = TestTempDirectory.Create("export-command-unowned-");
        var source = AssemblyTestHelper.EmitAssembly(temp, "OwnApp", "public class Root { }");
        var dump = temp.CreateSubdirectory("dump");
        var keep = Path.Combine(dump, "keep.txt");
        await File.WriteAllTextAsync(keep, "keep");

        var result = await ExecuteAsync(new(dump, [source]));

        Assert.Equal(ExportCommand.PreflightFailed, result.ExitCode);
        Assert.Contains("Export preflight failed", result.Errors, StringComparison.Ordinal);
        Assert.Equal("keep", await File.ReadAllTextAsync(keep));
        Assert.Equal([keep], Directory.GetFileSystemEntries(dump));
    }

    [Fact]
    public async Task Export_ReturnsSuccessWhenEveryAssemblyIsExported()
    {
        using var temp = TestTempDirectory.Create("export-command-run-");
        var source = AssemblyTestHelper.EmitAssembly(temp, "OwnApp", "public class Root { }");
        var dump = temp.GetPath("dump");

        var result = await ExecuteAsync(new(dump, [source]) { Dependencies = ExportDependencyMode.None });

        Assert.True(result.ExitCode == ExportCommand.Succeeded, result.Output + result.Errors);
        Assert.Contains("RUN COMPLETE exported=1 partial=0 failed=0", result.Output, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(dump, "_misc", "OwnApp.dll", "export-manifest.json")));
    }

    private static async Task<(int ExitCode, string Output, string Errors)> ExecuteAsync(ExportArguments arguments)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var exitCode = await ExportCommand.ExecuteAsync(arguments, output, errors, TestContext.Current.CancellationToken);
        return (exitCode, output.ToString(), errors.ToString());
    }
}
