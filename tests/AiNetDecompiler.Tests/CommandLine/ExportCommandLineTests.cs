using AiNetDecompiler.CommandLine;
using AiNetDecompiler.Planning;

namespace AiNetDecompiler.Tests.CommandLine;

[Trait("Category", "Component")]
public sealed class ExportCommandLineTests
{
    [Theory]
    [InlineData()]
    [InlineData("output")]
    [InlineData("--output", "dump")]
    [InlineData("--source", "input")]
    [InlineData("--output", "dump", "--source")]
    [InlineData("--output", "dump", "--source", "input", "--unknown")]
    [InlineData("--output", "dump", "--output", "other", "--source", "input")]
    [InlineData("--output", "dump", "--source", "input", "--dependencies", "other")]
    [InlineData("--output", "dump", "--source", "input", "--dependencies", "all", "--dependencies", "none")]
    [InlineData("--output", "dump", "--source", "input", "--include", "folder/*.dll")]
    [InlineData("--output", "dump", "--source", "input", "--exclude", "C:\\folder\\*.dll")]
    [InlineData("--output", "dump", "--source", "input", "--exclude", "bad|name.dll")]
    [InlineData("--output", "dump", "--source", "input", "--exclude", "DevExpress**.dll")]
    [InlineData("--output", "dump", "--source", "input", "--include", "bad\u0001.dll")]
    [InlineData("--output", "dump", "--source", "input", "--exclude", "")]
    [InlineData("--output", "dump", "--source", "input", "--timeout")]
    [InlineData("--output", "dump", "--source", "input", "--timeout", "0")]
    [InlineData("--output", "dump", "--source", "input", "--timeout", "-5")]
    [InlineData("--output", "dump", "--source", "input", "--timeout", "abc")]
    [InlineData("--output", "dump", "--source", "input", "--timeout", "1.5")]
    [InlineData("--output", "dump", "--source", "input", "--timeout", "")]
    [InlineData("--output", "dump", "--source", "input", "--timeout", "4294968")]
    [InlineData("--output", "dump", "--source", "input", "--timeout", "99999999999")]
    [InlineData("--output", "dump", "--source", "input", "--timeout", "10", "--timeout", "20")]
    [InlineData("--output", "dump", "--source", "input", "extra")]
    [InlineData("--output", "dump", "--source", " ")]
    public async Task InvokeAsync_RejectsInvalidArgumentsWithUsageErrorWithoutRunningExport(params string[] args)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var called = false;

        var exitCode = await ExportCommandLine.InvokeAsync(args, _ => { called = true; return Task.FromResult(0); }, output, errors);

        Assert.Equal(2, exitCode);
        Assert.False(called);
        Assert.NotEmpty(errors.ToString());
    }

    [Fact]
    public async Task InvokeAsync_PassesNamedOptionsRegardlessOfOrder()
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        ExportArguments? parsed = null;

        var exitCode = await ExportCommandLine.InvokeAsync([
            "--exclude", "DevExpress*.dll", "--source", @"C:\VendorA", "--include", "Product?.dll",
            "--output", "dump", "--source", @"C:\VendorB\Product.exe", "--include", "Own*.dll",
            "--exclude", "Other*.dll", "--dependencies", "none", "--dry-run"],
            arguments => { parsed = arguments; return Task.FromResult(0); }, output, errors);

        Assert.Equal(0, exitCode);
        Assert.Empty(errors.ToString());
        var arguments = Assert.IsType<ExportArguments>(parsed);
        Assert.Equal("dump", arguments.OutputDirectory);
        Assert.Equal([@"C:\VendorA", @"C:\VendorB\Product.exe"], arguments.Sources);
        Assert.Equal(["Product?.dll", "Own*.dll"], arguments.Includes);
        Assert.Equal(["DevExpress*.dll", "Other*.dll"], arguments.Excludes);
        Assert.Equal(ExportDependencyMode.None, arguments.Dependencies);
        Assert.True(arguments.DryRun);
    }

    [Theory]
    [InlineData("30", 30)]
    [InlineData("1", 1)]
    [InlineData("4294967", 4294967)]
    public async Task InvokeAsync_PassesTimeoutInSeconds(string value, int seconds)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        ExportArguments? parsed = null;

        var exitCode = await ExportCommandLine.InvokeAsync(["--output", "dump", "--source", "input", "--timeout", value],
            arguments => { parsed = arguments; return Task.FromResult(0); }, output, errors);

        Assert.Equal(0, exitCode);
        Assert.Empty(errors.ToString());
        Assert.Equal(TimeSpan.FromSeconds(seconds), Assert.IsType<ExportArguments>(parsed).DecompilationTimeout);
    }

    [Fact]
    public async Task InvokeAsync_DefaultsToAllDependenciesAndNoFilters()
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        ExportArguments? parsed = null;

        await ExportCommandLine.InvokeAsync(["--output", "dump", "--source", "input"],
            arguments => { parsed = arguments; return Task.FromResult(0); }, output, errors);

        var arguments = Assert.IsType<ExportArguments>(parsed);
        Assert.Equal(ExportDependencyMode.All, arguments.Dependencies);
        Assert.Empty(arguments.Includes);
        Assert.Empty(arguments.Excludes);
        Assert.False(arguments.DryRun);
        Assert.Equal(TimeSpan.FromSeconds(180), arguments.DecompilationTimeout);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public async Task InvokeAsync_HelpReturnsSuccessWithoutRunningExport(string help)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var called = false;
        var exitCode = await ExportCommandLine.InvokeAsync([help], _ => { called = true; return Task.FromResult(0); }, output, errors);
        Assert.Equal(0, exitCode);
        Assert.False(called);
        Assert.Contains("--output", output.ToString());
        Assert.Contains("--exclude", output.ToString());
        Assert.Contains("--dependencies", output.ToString());
        Assert.Contains("--timeout", output.ToString());
        Assert.Contains("<seconds>", output.ToString());
        Assert.Contains("--doc", output.ToString());
        Assert.Contains("saving it to a file", output.ToString());
        Assert.Empty(errors.ToString());
    }

    [Theory]
    [InlineData("topics", "Embedded documentation topics:")]
    [InlineData("guide", "# AiNetDecompiler CLI")]
    public async Task InvokeAsync_DocumentationIsAvailableWithoutExportArguments(string topic, string expected)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var called = false;
        var exitCode = await ExportCommandLine.InvokeAsync(["--doc", topic],
            _ => { called = true; return Task.FromResult(0); }, output, errors);
        Assert.Equal(0, exitCode);
        Assert.False(called);
        Assert.Contains(expected, output.ToString());
        Assert.Empty(errors.ToString());
        Assert.Contains("saving it to a file", output.ToString());
        if (topic == "guide") Assert.Contains("The output directory is **disposable**", output.ToString());
    }

    [Theory]
    [InlineData("--doc")]
    [InlineData("--doc", "unknown")]
    [InlineData("--doc", "")]
    [InlineData("--doc", "guide", "--bogus")]
    [InlineData("--doc", "guide", "--source")]
    [InlineData("--doc", "guide", "--dependencies", "invalid")]
    [InlineData("--doc", "guide", "--timeout", "30")]
    [InlineData("--doc", "guide", "--output", "a", "--output", "b")]
    public async Task InvokeAsync_InvalidDocumentationReturnsUsageErrorWithoutExport(params string[] args)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var called = false;
        var exitCode = await ExportCommandLine.InvokeAsync(args,
            _ => { called = true; return Task.FromResult(0); }, output, errors);
        Assert.Equal(2, exitCode);
        Assert.False(called);
        Assert.NotEmpty(errors.ToString());
    }

    [Fact]
    public async Task InvokeAsync_DocumentationRejectsExportArgumentsWithoutRunningExport()
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var called = false;
        var exitCode = await ExportCommandLine.InvokeAsync(["--output", "dump", "--source", "input", "--doc", "guide"],
            _ => { called = true; return Task.FromResult(0); }, output, errors);
        Assert.Equal(2, exitCode);
        Assert.False(called);
        Assert.Empty(output.ToString());
        Assert.Contains("--doc cannot be combined with export options", errors.ToString());
    }

    [Fact]
    public async Task InvokeAsync_PreservesExportFailureExitCode()
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var exitCode = await ExportCommandLine.InvokeAsync(["--output", "dump", "--source", "input"],
            _ => Task.FromResult(1), output, errors);
        Assert.Equal(1, exitCode);
    }
}
