#requires -Version 7.0
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not ('GateProcessRunner' -as [type])) {
    Add-Type -TypeDefinition @'
#nullable enable
using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

public sealed class GateProcessRunner
{
    private static readonly string[] TestProcessNames =
    {
        "AiNetDecompiler.Tests",
        "AiNetDecompiler.IntegrationTests",
        "testhost",
        "testhost.x86"
    };

    private readonly BlockingCollection<string> _lines = new BlockingCollection<string>();
    private readonly Task<int> _completion;

    private GateProcessRunner(Process process, string logPath, string repoRoot, DateTime startLocal, bool cleanupTestProcesses, TimeSpan timeout)
    {
        _completion = Task.Run(() => RunCore(process, logPath, repoRoot, startLocal, cleanupTestProcesses, timeout));
    }

    public BlockingCollection<string> Lines => _lines;
    public bool TimedOut { get; private set; }
    public int WaitForExitCode() => _completion.GetAwaiter().GetResult();

    public static GateProcessRunner Start(string fileName, string[] arguments, string logPath, string repoRoot, bool cleanupTestProcesses, TimeSpan timeout)
    {
        var encoding = Console.OutputEncoding;
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding,
            CreateNoWindow = true
        };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);

        var startLocal = DateTime.Now;
        var process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start '{fileName}'.");
        return new GateProcessRunner(process, logPath, repoRoot, startLocal, cleanupTestProcesses, timeout);
    }

    private int RunCore(Process process, string logPath, string repoRoot, DateTime startLocal, bool cleanupTestProcesses, TimeSpan timeout)
    {
        var writeLock = new object();
        try
        {
            using var writer = new StreamWriter(logPath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
            var outTask = Task.Run(() => PumpStream(process.StandardOutput, writer, writeLock));
            var errTask = Task.Run(() => PumpStream(process.StandardError, writer, writeLock));

            var deadline = DateTime.UtcNow + timeout;
            while (!process.WaitForExit(200))
            {
                if (DateTime.UtcNow < deadline) continue;
                TimedOut = true;
                string message = $"[ERROR] Gate timeout: '{process.StartInfo.FileName}' did not finish within {timeout.TotalSeconds:0} seconds; killing its process tree.";
                lock (writeLock) { writer.WriteLine(message); }
                _lines.Add(message);
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                break;
            }

            if (cleanupTestProcesses && !Task.WhenAll(outTask, errTask).Wait(300))
            {
                KillOrphanedTestProcesses(repoRoot, startLocal);
            }

            Task.WhenAll(outTask, errTask).Wait(5000);
            return TimedOut ? 1 : process.ExitCode;
        }
        finally
        {
            _lines.CompleteAdding();
            process.Dispose();
        }
    }

    private void PumpStream(StreamReader reader, StreamWriter writer, object writeLock)
    {
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            lock (writeLock) { writer.WriteLine(line); }
            _lines.Add(line);
        }
    }

    private static void KillOrphanedTestProcesses(string repoRoot, DateTime startLocal)
    {
        var rootPrefix = repoRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var cutoff = startLocal.AddSeconds(-2);
        foreach (var name in TestProcessNames)
        {
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    var modulePath = proc.MainModule?.FileName;
                    if (modulePath != null && modulePath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) && proc.StartTime >= cutoff)
                    {
                        proc.Kill(entireProcessTree: true);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception)
                {
                    Console.Error.WriteLine($"[WARN] Could not inspect or stop process {name} (pid {proc.Id}): {ex.Message}");
                }
                finally { proc.Dispose(); }
            }
        }
    }
}
'@
}

function Get-RepoRoot {
    $current = $PSScriptRoot
    while ($current) {
        if (Test-Path (Join-Path $current 'AiNetDecompiler.slnx')) { return (Resolve-Path $current).Path }
        $parent = Split-Path $current -Parent
        if ($parent -eq $current) { break }
        $current = $parent
    }
    throw "Could not locate the repository root containing 'AiNetDecompiler.slnx'."
}

function Initialize-GateDirectories {
    param([Parameter(Mandatory)][string]$RepoRoot)
    $tempDir = Join-Path $RepoRoot 'temp'
    $resultsDir = Join-Path $RepoRoot 'TestResults'
    if (-not (Test-Path $tempDir)) { New-Item -ItemType Directory -Path $tempDir -Force | Out-Null }
    if (-not (Test-Path $resultsDir)) { New-Item -ItemType Directory -Path $resultsDir -Force | Out-Null }
    return [pscustomobject]@{ TempDir = $tempDir; ResultsDir = $resultsDir }
}

function ConvertTo-StringArray {
    param([string[]]$Values)
    if (-not $Values) { return @() }
    return @($Values | Where-Object { $null -ne $_ })
}

function Get-GitBranchName {
    param([Parameter(Mandatory)][string]$RepoRoot)
    $branch = & git -C $RepoRoot rev-parse --abbrev-ref HEAD 2>$null
    if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($branch)) { return $branch.Trim() }
    return 'unknown'
}

function Format-CsvField {
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Value)
    if ($Value -match '[,"\r\n]') { return '"' + ($Value -replace '"', '""') + '"' }
    return $Value
}

function Format-GateRole {
    param(
        [Parameter(Mandatory)][string]$ScriptName,
        [string]$Filter = '',
        [string[]]$AdditionalArgs = @()
    )

    $parts = [System.Collections.Generic.List[string]]::new()
    $parts.Add($ScriptName)
    if ($Filter) { $parts.Add("-Filter $Filter") }
    $extraArgs = @(ConvertTo-StringArray -Values $AdditionalArgs)
    if ($extraArgs.Count -gt 0) { $parts.Add(($extraArgs -join ' ')) }
    return ($parts -join ' ')
}

function Write-GateTimingEntry {
    param(
        [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][string]$TempDir,
        [Parameter(Mandatory)][string]$Role,
        [Parameter(Mandatory)][datetimeoffset]$Start,
        [Parameter(Mandatory)][datetimeoffset]$End,
        [Parameter(Mandatory)][string]$Result
    )

    $timingFile = Join-Path $TempDir 'gate-timing.csv'
    if (-not (Test-Path $timingFile)) {
        Set-Content -LiteralPath $timingFile -Value 'Branch,Role,Start,End,Seconds,Result' -Encoding utf8
    }

    $branch = Get-GitBranchName -RepoRoot $RepoRoot
    $durationSeconds = [int][math]::Round(($End - $Start).TotalSeconds)
    $row = @(
        (Format-CsvField -Value $branch),
        (Format-CsvField -Value $Role),
        (Format-CsvField -Value $Start.ToString('yyyy-MM-ddTHH:mm:sszzz')),
        (Format-CsvField -Value $End.ToString('yyyy-MM-ddTHH:mm:sszzz')),
        $durationSeconds.ToString([System.Globalization.CultureInfo]::InvariantCulture),
        (Format-CsvField -Value $Result)
    ) -join ','
    Add-Content -LiteralPath $timingFile -Value $row -Encoding utf8
}

function Get-FileTimestampSnapshot {
    param([Parameter(Mandatory)][string]$Directory, [Parameter(Mandatory)][string]$Pattern, [switch]$Recurse)
    $snapshot = @{}
    if (-not (Test-Path $Directory)) { return $snapshot }
    $items = if ($Recurse) { Get-ChildItem -Path $Directory -Filter $Pattern -File -Recurse } else { Get-ChildItem -Path $Directory -Filter $Pattern -File }
    foreach ($item in @($items)) {
        if ($null -ne $item) { $snapshot[$item.FullName] = $item.LastWriteTimeUtc }
    }
    return $snapshot
}

function Get-UpdatedFiles {
    param([Parameter(Mandatory)][string]$Directory, [Parameter(Mandatory)][string]$Pattern, [Parameter(Mandatory)][hashtable]$BeforeSnapshot, [switch]$Recurse)
    if (-not (Test-Path $Directory)) { return }
    $items = if ($Recurse) { Get-ChildItem -Path $Directory -Filter $Pattern -File -Recurse } else { Get-ChildItem -Path $Directory -Filter $Pattern -File }
    foreach ($item in @($items)) {
        if ($null -eq $item) { continue }
        if (-not $BeforeSnapshot.ContainsKey($item.FullName) -or $item.LastWriteTimeUtc -gt $BeforeSnapshot[$item.FullName]) { $item }
    }
}

function Get-TrxCounters {
    param([AllowEmptyCollection()][string[]]$TrxPaths = @())
    $passed = 0; $failed = 0; $skipped = 0
    foreach ($path in @($TrxPaths)) {
        if ([string]::IsNullOrWhiteSpace($path) -or -not (Test-Path -LiteralPath $path)) { continue }
        [xml]$doc = Get-Content -LiteralPath $path -Raw
        foreach ($node in @($doc.GetElementsByTagName('Counters'))) {
            if ($node -isnot [System.Xml.XmlElement]) { continue }
            $p = $node.GetAttribute('passed'); $f = $node.GetAttribute('failed'); $s = $node.GetAttribute('notExecuted')
            if ($p -ne '') { $passed += [int]$p }
            if ($f -ne '') { $failed += [int]$f }
            if ($s -ne '') { $skipped += [int]$s }
        }
    }
    return [pscustomobject]@{ Passed = $passed; Failed = $failed; Skipped = $skipped }
}

function Get-HangingTestNames {
    param([AllowEmptyCollection()][System.IO.FileInfo[]]$SequenceFiles = @())
    $names = [System.Collections.Generic.List[string]]::new()
    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($file in @($SequenceFiles)) {
        if ($null -eq $file -or -not (Test-Path -LiteralPath $file.FullName)) { continue }
        [xml]$doc = Get-Content -LiteralPath $file.FullName -Raw
        foreach ($node in @($doc.GetElementsByTagName('Test'))) {
            if ($node -isnot [System.Xml.XmlElement] -or $node.GetAttribute('Completed') -ieq 'True') { continue }
            $name = $node.GetAttribute('DisplayName')
            if ([string]::IsNullOrWhiteSpace($name)) { $name = $node.GetAttribute('Name') }
            if (-not [string]::IsNullOrWhiteSpace($name) -and $seen.Add($name)) { $names.Add($name) }
        }
    }
    return $names.ToArray()
}

function Invoke-DotnetAndLog {
    param([Parameter(Mandatory)][string[]]$Arguments, [Parameter(Mandatory)][string]$LogFile, [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][int]$TimeoutMinutes, [switch]$CleanupTestProcesses)
    $runner = [GateProcessRunner]::Start('dotnet', $Arguments, $LogFile, $RepoRoot, [bool]$CleanupTestProcesses,
        [TimeSpan]::FromMinutes($TimeoutMinutes))
    foreach ($line in $runner.Lines.GetConsumingEnumerable()) { [Console]::WriteLine($line) }
    return [int]$runner.WaitForExitCode()
}

function Invoke-BoundedProcess {
    param(
        [Parameter(Mandatory)][string]$FileName,
        [string[]]$Arguments = @(),
        [Parameter(Mandatory)][int]$TimeoutSeconds
    )

    $startInfo = [System.Diagnostics.ProcessStartInfo]::new($FileName)
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.CreateNoWindow = $true
    foreach ($argument in $Arguments) { $startInfo.ArgumentList.Add($argument) }

    $process = [System.Diagnostics.Process]::Start($startInfo)
    if ($null -eq $process) { throw "Failed to start '$FileName'." }
    try {
        $outputTask = $process.StandardOutput.ReadToEndAsync()
        $errorTask = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            $process.Kill($true)
            $process.WaitForExit()
            throw "Process '$FileName' did not finish within $TimeoutSeconds seconds and was killed."
        }
        $process.WaitForExit()
        return [pscustomobject]@{
            ExitCode = $process.ExitCode
            Output   = $outputTask.GetAwaiter().GetResult()
            Errors   = $errorTask.GetAwaiter().GetResult()
        }
    } finally {
        $process.Dispose()
    }
}

function Invoke-BuildGate {
    param([string[]]$AdditionalArgs = @(), [Parameter(Mandatory)][ref]$ExitCode, [Parameter(Mandatory)][int]$TimeoutMinutes)

    $repoRoot = Get-RepoRoot
    $dirs = Initialize-GateDirectories -RepoRoot $repoRoot
    $logFile = Join-Path $dirs.TempDir 'build.log'
    $solutionPath = Join-Path $repoRoot 'AiNetDecompiler.slnx'
    $extraArgs = @(ConvertTo-StringArray -Values $AdditionalArgs)

    Write-Host '[INFO] Starting build for AiNetDecompiler.slnx...' -ForegroundColor Cyan
    Write-Host "[NOTE] Agents can read the complete output at: $logFile" -ForegroundColor Yellow

    $buildArgs = @('build', $solutionPath) + $extraArgs
    $start = [datetimeoffset]::Now
    $exitCodeValue = 1
    try {
        $exitCodeValue = Invoke-DotnetAndLog -Arguments $buildArgs -LogFile $logFile -RepoRoot $repoRoot -TimeoutMinutes $TimeoutMinutes
    } finally {
        $end = [datetimeoffset]::Now
        $role = Format-GateRole -ScriptName 'build.ps1' -AdditionalArgs $extraArgs
        Write-GateTimingEntry -RepoRoot $repoRoot -TempDir $dirs.TempDir -Role $role -Start $start -End $end -Result "Exit=$exitCodeValue"
    }

    if ($exitCodeValue -eq 0) {
        Write-Host "[INFO] Build completed successfully. Log: $logFile" -ForegroundColor Green
    } else {
        Write-Host "[ERROR] Build failed with exit code $exitCodeValue. Log: $logFile" -ForegroundColor Red
    }
    $ExitCode.Value = $exitCodeValue
}

function Invoke-TestGate {
    param(
        [Parameter(Mandatory)][string]$SuiteLabel,
        [Parameter(Mandatory)][string]$ScriptName,
        [Parameter(Mandatory)][string]$TargetRelativePath,
        [Parameter(Mandatory)][string]$LogFileName,
        [Parameter(Mandatory)][ref]$ExitCode,
        [Parameter(Mandatory)][int]$TimeoutMinutes,
        [string]$TrxFileName = '',
        [switch]$SequentialProjects,
        [string]$Filter = '',
        [string[]]$AdditionalArgs = @()
    )

    $repoRoot = Get-RepoRoot
    $dirs = Initialize-GateDirectories -RepoRoot $repoRoot
    $logFile = Join-Path $dirs.TempDir $LogFileName
    $targetPath = Join-Path $repoRoot $TargetRelativePath
    $extraArgs = @(ConvertTo-StringArray -Values $AdditionalArgs)

    Write-Host "[INFO] Starting $SuiteLabel..." -ForegroundColor Cyan
    Write-Host "[NOTE] Agents can read the complete output at: $logFile" -ForegroundColor Yellow
    if ($TrxFileName) { Write-Host "[NOTE] Fixed test results file (TRX): $(Join-Path $dirs.ResultsDir $TrxFileName)" -ForegroundColor DarkGray }

    $testArgs = [System.Collections.Generic.List[string]]::new()
    $testArgs.Add('test'); $testArgs.Add($targetPath)
    if ($SequentialProjects) { $testArgs.Add('-m:1') }
    $testArgs.Add('--logger'); $testArgs.Add($(if ($TrxFileName) { "trx;LogFileName=$TrxFileName" } else { 'trx' }))
    $testArgs.Add('--results-directory'); $testArgs.Add($dirs.ResultsDir)
    if ($Filter) { $testArgs.Add('--filter'); $testArgs.Add($Filter) }
    if (-not (@($extraArgs | Where-Object { $_ -match '^--blame-hang(=|$)' }).Count -gt 0)) { $testArgs.Add('--blame-hang') }
    if (-not (@($extraArgs | Where-Object { $_ -match '^--blame-hang-dump-type(=|$)' }).Count -gt 0)) { $testArgs.Add('--blame-hang-dump-type'); $testArgs.Add('none') }
    if (-not (@($extraArgs | Where-Object { $_ -match '^--blame-hang-timeout(=|$)' }).Count -gt 0)) { $testArgs.Add('--blame-hang-timeout'); $testArgs.Add('5m') }
    foreach ($arg in $extraArgs) { $testArgs.Add($arg) }

    if ($TrxFileName) {
        $fixedTrxPath = Join-Path $dirs.ResultsDir $TrxFileName
        if (Test-Path -LiteralPath $fixedTrxPath) { Remove-Item -LiteralPath $fixedTrxPath -Force }
    }

    $beforeTrx = Get-FileTimestampSnapshot -Directory $dirs.ResultsDir -Pattern '*.trx'
    $beforeSequences = Get-FileTimestampSnapshot -Directory $dirs.ResultsDir -Pattern 'Sequence_*.xml' -Recurse

    $start = [datetimeoffset]::Now
    $exitCodeValue = 1
    $hangingTests = @()
    $counters = [pscustomobject]@{ Passed = 0; Failed = 0; Skipped = 0 }
    try {
        $exitCodeValue = Invoke-DotnetAndLog -Arguments $testArgs.ToArray() -LogFile $logFile -RepoRoot $repoRoot -TimeoutMinutes $TimeoutMinutes -CleanupTestProcesses
        $newSequences = @(Get-UpdatedFiles -Directory $dirs.ResultsDir -Pattern 'Sequence_*.xml' -BeforeSnapshot $beforeSequences -Recurse)
        $hangingTests = @(Get-HangingTestNames -SequenceFiles $newSequences)
        if ($hangingTests.Count -gt 0) {
            if ($exitCodeValue -eq 0) { $exitCodeValue = 1 }
            $header = '[ERROR] Test run aborted due to hang/crash timeout. Active test(s) at abort:'
            Write-Host $header -ForegroundColor Red
            Add-Content -LiteralPath $logFile -Value $header
            foreach ($testName in $hangingTests) {
                $detail = "[ERROR]   $testName"
                Write-Host $detail -ForegroundColor Red
                Add-Content -LiteralPath $logFile -Value $detail
            }
        }

        $trxPaths = if ($TrxFileName) {
            $fixedTrxPath = Join-Path $dirs.ResultsDir $TrxFileName
            if (Test-Path -LiteralPath $fixedTrxPath) { @($fixedTrxPath) } else { @() }
        } else {
            @(Get-UpdatedFiles -Directory $dirs.ResultsDir -Pattern '*.trx' -BeforeSnapshot $beforeTrx | ForEach-Object { $_.FullName })
        }
        $counters = Get-TrxCounters -TrxPaths $trxPaths
        if ($counters.Passed + $counters.Failed -eq 0) {
            if ($exitCodeValue -eq 0) { $exitCodeValue = 1 }
            $message = '[ERROR] No tests were executed (a filter that matches nothing or a broken test run is not a pass).'
            Write-Host $message -ForegroundColor Red
            Add-Content -LiteralPath $logFile -Value $message
        }
    } finally {
        $end = [datetimeoffset]::Now
        $role = Format-GateRole -ScriptName $ScriptName -Filter $Filter -AdditionalArgs $extraArgs
        $resultText = "Exit=$exitCodeValue; Passed=$($counters.Passed), Failed=$($counters.Failed), Skipped=$($counters.Skipped)"
        if ($hangingTests.Count -gt 0) { $resultText += "; Hang=$($hangingTests -join '; ')" }
        Write-GateTimingEntry -RepoRoot $repoRoot -TempDir $dirs.TempDir -Role $role -Start $start -End $end -Result $resultText
    }

    if ($exitCodeValue -eq 0) {
        Write-Host "[INFO] $SuiteLabel completed successfully. Log: $logFile" -ForegroundColor Green
    } else {
        Write-Host "[ERROR] $SuiteLabel failed with exit code $exitCodeValue. Log: $logFile" -ForegroundColor Red
    }
    $ExitCode.Value = $exitCodeValue
}

# Self-contained win-x64, multi-file: the runtime ships next to the exe so no .NET install is needed.
# Single-file is avoided because ICSharpCode.Decompiler and Roslyn load many assemblies and the old release shipped the same layout.
function Invoke-PublishDecompiler {
    param(
        [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][string]$OutputDir,
        [Parameter(Mandatory)][string]$LogFile,
        [string]$Configuration = 'Release',
        [int]$TimeoutMinutes = 10
    )

    $project = Join-Path $RepoRoot 'src/AiNetDecompiler/AiNetDecompiler.csproj'
    $publishArgs = @('publish', $project, '-c', $Configuration, '-r', 'win-x64', '--self-contained', 'true',
        '-p:PublishSingleFile=false', '-p:PublishTrimmed=false', '-o', $OutputDir)
    $exitCode = Invoke-DotnetAndLog -Arguments $publishArgs -LogFile $LogFile -RepoRoot $RepoRoot -TimeoutMinutes $TimeoutMinutes
    if ($exitCode -ne 0) { throw "dotnet publish failed with exit code $exitCode. See $LogFile." }
    $exe = Join-Path $OutputDir 'AiNetDecompiler.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Published executable is missing: $exe" }
    return $exe
}
