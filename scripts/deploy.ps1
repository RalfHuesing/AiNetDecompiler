#requires -Version 7.0
<#
.SYNOPSIS
    Publishes AiNetDecompiler (self-contained win-x64) into a local deploy folder.

.DESCRIPTION
    Publishes to a staging folder under temp/, verifies the executable, then copies it
    over the target. The target defaults to <RepoRoot>/deploy (gitignored). Fails with
    a clear message when the deployed executable is locked by a running process.
    Full output: <RepoRoot>/temp/deploy.log.

.PARAMETER OutputDir
    Target folder. Defaults to <RepoRoot>/deploy.

.PARAMETER Configuration
    Publish configuration. Defaults to Release.

.PARAMETER Clean
    Deletes the target contents before copying. Refuses the repository root, its ancestors, git work trees,
    repository paths other than <RepoRoot>/deploy, and non-empty folders without AiNetDecompiler.exe.

.PARAMETER TimeoutMinutes
    Upper bound for dotnet publish.

.EXAMPLE
    pwsh -File ./scripts/deploy.ps1 -OutputDir C:\Tools\AiNetDecompiler -Clean
#>
[CmdletBinding()]
param(
    [string]$OutputDir = '',
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [switch]$Clean,
    [ValidateRange(1, 240)]
    [int]$TimeoutMinutes = 10
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'gate-common.ps1')

$repoRoot = Get-RepoRoot
$dirs = Initialize-GateDirectories -RepoRoot $repoRoot
$logFile = Join-Path $dirs.TempDir 'deploy.log'

$target = if ($OutputDir) { [IO.Path]::GetFullPath($OutputDir, (Get-Location).Path) } else { Join-Path $repoRoot 'deploy' }
if ($target -ieq [IO.Path]::GetPathRoot($target)) { throw "Refusing drive-root target '$target'." }
$target = $target.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
$staging = Join-Path $dirs.TempDir 'deploy-staging'

Write-Host "[INFO] Deploying AiNetDecompiler ($Configuration) to $target" -ForegroundColor Cyan
Write-Host "[NOTE] Agents can read the complete output at: $logFile" -ForegroundColor Yellow

$start = [datetimeoffset]::Now
$result = 'Exit=1'
try {
    if ($Clean) {
        $repoPrefix = $repoRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
        $targetPrefix = $target + [IO.Path]::DirectorySeparatorChar
        if ($repoPrefix.StartsWith($targetPrefix, [StringComparison]::OrdinalIgnoreCase) -or
            (Test-Path -LiteralPath (Join-Path $target '.git'))) {
            throw "Refusing -Clean for '$target': it is the repository root, an ancestor of it, or a git work tree."
        }
        $defaultTarget = Join-Path $repoRoot 'deploy'
        if ($target.StartsWith($repoPrefix, [StringComparison]::OrdinalIgnoreCase) -and $target -ine $defaultTarget) {
            throw "Refusing -Clean for '$target': inside the repository only '$defaultTarget' may be cleaned."
        }
        if ((Test-Path -LiteralPath $target) -and
            -not (Test-Path -LiteralPath (Join-Path $target 'AiNetDecompiler.exe') -PathType Leaf) -and
            @(Get-ChildItem -LiteralPath $target -Force).Count -gt 0) {
            throw "Refusing -Clean for '$target': it is not empty and holds no AiNetDecompiler.exe (not a previous deployment)."
        }
    }

    $targetExe = Join-Path $target 'AiNetDecompiler.exe'
    if (Test-Path -LiteralPath $targetExe -PathType Leaf) {
        $running = @(Get-Process -Name 'AiNetDecompiler' -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -ieq $targetExe })
        if ($running.Count -gt 0) {
            throw "'$targetExe' is running (pid $($running.Id -join ', ')). Stop it and retry."
        }
    }

    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
    $null = Invoke-PublishDecompiler -RepoRoot $repoRoot -OutputDir $staging -LogFile $logFile -Configuration $Configuration -TimeoutMinutes $TimeoutMinutes

    if ($Clean -and (Test-Path -LiteralPath $target)) {
        Get-ChildItem -LiteralPath $target -Force | Remove-Item -Recurse -Force
    }
    $null = New-Item -ItemType Directory -Path $target -Force
    try {
        Copy-Item -Path (Join-Path $staging '*') -Destination $target -Recurse -Force
    } catch [System.IO.IOException] {
        throw "Could not replace files in '$target' (a file is locked by another process): $($_.Exception.Message)"
    }

    $result = 'Exit=0'
    Write-Host "[SUCCESS] Deployed: $targetExe" -ForegroundColor Green
    Write-Host "Try: & `"$targetExe`" --help" -ForegroundColor Yellow
} catch {
    Write-Host "[ERROR] $($_.Exception.Message)" -ForegroundColor Red
    Add-Content -LiteralPath $logFile -Value "[ERROR] $($_.Exception.Message)" -Encoding utf8
    throw
} finally {
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
    Write-GateTimingEntry -RepoRoot $repoRoot -TempDir $dirs.TempDir -Role 'deploy.ps1' -Start $start -End ([datetimeoffset]::Now) -Result $result
}
