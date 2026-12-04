#requires -Version 7.0
<#
.SYNOPSIS
    Runs the release gates, bumps the version, tags it and lets CI publish the GitHub release; or only builds the release archive.

.DESCRIPTION
    Default (tag release):
    1. Requires a clean working tree on -Branch and pushes pending local commits.
    2. Version = <Version> of src/AiNetDecompiler/AiNetDecompiler.csproj; patch +1 when its tag already exists, or -Version.
    3. Gates: build.ps1, test.ps1, smoke.ps1 -Configuration Release.
    4. Commits the version change, pushes the branch and the tag vX.Y.Z.
    5. .github/workflows/release.yml runs this script with -PackageOnly and attaches the archive.

    -PackageOnly: gates, then publish (see Invoke-PublishDecompiler in gate-common.ps1) and archive
    artifacts/AiNetDecompiler-<version>-win-x64.zip (exe, runtime files, README.md, LICENSE).
    Touches no git state. Fails if the exe does not report the csproj version.

    -DryRun: prints the plan; no gates, no file changes, no commit, push or tag.
    Full output of the publish step: temp/release-publish.log.

.PARAMETER Branch
    Branch allowed for the release (default main).

.PARAMETER Version
    Explicit target version (X.Y.Z).

.PARAMETER PackageOnly
    Build the archive from the current tree; no version bump, commit, push or tag.

.PARAMETER DryRun
    Show the plan only.
#>
[CmdletBinding()]
param(
    [string]$Branch = 'main',
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,
    [switch]$PackageOnly,
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'gate-common.ps1')

$projectRelativePath = 'src/AiNetDecompiler/AiNetDecompiler.csproj'
$versionPattern = '(?<=<Version>)\d+\.\d+\.\d+(?=</Version>)'

function Get-ProjectVersion([string]$ProjectPath) {
    $content = Get-Content -LiteralPath $ProjectPath -Raw
    if ($content -notmatch $versionPattern) { throw "No <Version> found in $ProjectPath." }
    return [version]$Matches[0]
}

function Invoke-Git([string]$Description, [scriptblock]$Action) {
    Write-Host "[INFO] $Description" -ForegroundColor Cyan
    if ($DryRun) { Write-Host '       (DryRun)' -ForegroundColor DarkGray; return }
    & $Action
    if ($LASTEXITCODE -ne 0) { throw "Git command failed: $Description" }
}

function Assert-CleanWorkingTree {
    $status = @(git status --porcelain)
    if ($status.Count -gt 0) {
        $status | ForEach-Object { Write-Host "        $_" -ForegroundColor Yellow }
        throw "Working tree is not clean ($($status.Count) entries). Release aborted."
    }
}

function Sync-Branch([string]$TargetBranch) {
    $current = (git branch --show-current).Trim()
    if ($current -ne $TargetBranch) { throw "Current branch is '$current'; releases are only allowed on '$TargetBranch'." }
    git fetch origin $TargetBranch
    if ($LASTEXITCODE -ne 0) { throw "git fetch origin $TargetBranch failed." }
    $behind = [int](git rev-list --count "HEAD..origin/$TargetBranch")
    if ($behind -gt 0) { throw "Local '$TargetBranch' is $behind commit(s) behind origin. Pull or rebase first." }
    $ahead = [int](git rev-list --count "origin/$TargetBranch..HEAD")
    if ($ahead -gt 0) { Invoke-Git "git push origin $TargetBranch ($ahead pending commit(s))" { git push origin $TargetBranch } }
}

function Invoke-ReleaseGates {
    $gates = @(
        @{ Name = 'build'; Script = 'build.ps1'; Args = @() },
        @{ Name = 'tests'; Script = 'test.ps1'; Args = @() },
        @{ Name = 'smoke'; Script = 'smoke.ps1'; Args = @('-Configuration', 'Release') }
    )
    foreach ($gate in $gates) {
        Write-Host "[INFO] Gate: $($gate.Name)" -ForegroundColor Cyan
        & pwsh -NoProfile -File (Join-Path $PSScriptRoot $gate.Script) @($gate.Args)
        if ($LASTEXITCODE -ne 0) { throw "Gate '$($gate.Name)' failed with exit code $LASTEXITCODE." }
    }
}

function New-ReleaseArchive([string]$RepoRoot, [version]$ExpectedVersion) {
    $dirs = Initialize-GateDirectories -RepoRoot $RepoRoot
    $artifacts = Join-Path $RepoRoot 'artifacts'
    $stage = Join-Path $artifacts 'release-stage'
    $archive = Join-Path $artifacts "AiNetDecompiler-$ExpectedVersion-win-x64.zip"
    foreach ($path in @($stage, $archive)) {
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
    }
    $null = New-Item -ItemType Directory -Path $stage -Force

    $exe = Invoke-PublishDecompiler -RepoRoot $RepoRoot -OutputDir $stage -LogFile (Join-Path $dirs.TempDir 'release-publish.log') -Configuration Release
    foreach ($name in @('README.md', 'LICENSE')) {
        Copy-Item -LiteralPath (Join-Path $RepoRoot $name) -Destination $stage
    }

    # Informational version is "<Version>+<commit>"; compare the numeric part.
    $reported = Invoke-BoundedProcess -FileName $exe -Arguments @('--version') -TimeoutSeconds 60
    if ($reported.ExitCode -ne 0 -or $reported.Output.Trim() -notmatch "^$([regex]::Escape($ExpectedVersion.ToString()))(\+|$)") {
        throw "Published exe reported version '$($reported.Output.Trim())', expected $ExpectedVersion."
    }
    $help = Invoke-BoundedProcess -FileName $exe -Arguments @('--help') -TimeoutSeconds 60
    if ($help.ExitCode -ne 0) { throw "Published exe --help failed with exit code $($help.ExitCode)." }

    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $archive -CompressionLevel Optimal
    Remove-Item -LiteralPath $stage -Recurse -Force
    return $archive
}

function Wait-ReleaseWorkflow([string]$TagName, [int]$TimeoutMinutes = 30) {
    $ghReady = $null -ne (Get-Command gh -ErrorAction SilentlyContinue)
    if ($ghReady) { gh auth status 2>$null | Out-Null; $ghReady = $LASTEXITCODE -eq 0 }
    if (-not $ghReady) {
        Write-Host '[INFO] gh is not authenticated; check the workflow manually: https://github.com/RalfHuesing/AiNetDecompiler/actions/workflows/release.yml' -ForegroundColor Yellow
        return
    }
    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    while ((Get-Date) -lt $deadline) {
        $run = gh run list --workflow release.yml --limit 5 --json databaseId,headBranch,status,conclusion,url |
            ConvertFrom-Json | Where-Object { $_.headBranch -eq $TagName } | Select-Object -First 1
        if ($run -and $run.status -eq 'completed') {
            if ($run.conclusion -ne 'success') { throw "Release workflow failed: $($run.url)" }
            Write-Host "[OK] Release workflow succeeded: $($run.url)" -ForegroundColor Green
            return
        }
        Start-Sleep -Seconds 15
    }
    throw "Timed out waiting for the release workflow for $TagName."
}

$repoRoot = Get-RepoRoot
Push-Location $repoRoot
try {
    $projectPath = Join-Path $repoRoot $projectRelativePath
    $currentVersion = Get-ProjectVersion $projectPath

    if ($PackageOnly) {
        if ($DryRun) { Write-Host "[OK] DryRun: would run gates and archive version $currentVersion." -ForegroundColor Green; return }
        Invoke-ReleaseGates
        $archive = New-ReleaseArchive -RepoRoot $repoRoot -ExpectedVersion $currentVersion
        Write-Host "[OK] Release archive: $archive" -ForegroundColor Green
        return
    }

    Assert-CleanWorkingTree
    Sync-Branch $Branch

    $newVersion = if ($Version) { [version]$Version }
    elseif (-not (git tag --list "v$currentVersion") -and -not (git ls-remote --tags origin "refs/tags/v$currentVersion")) { $currentVersion }
    else { [version]"$($currentVersion.Major).$($currentVersion.Minor).$($currentVersion.Build + 1)" }
    $tagName = "v$newVersion"
    if (git tag --list $tagName) { throw "Tag $tagName already exists locally." }
    if (git ls-remote --tags origin "refs/tags/$tagName") { throw "Tag $tagName already exists on origin." }

    Write-Host "AiNetDecompiler release: $currentVersion -> $newVersion (tag $tagName, branch $Branch, DryRun=$DryRun)" -ForegroundColor White

    if (-not $DryRun) {
        Invoke-ReleaseGates
        Assert-CleanWorkingTree
        if ($newVersion -ne $currentVersion) {
            $content = Get-Content -LiteralPath $projectPath -Raw
            Set-Content -LiteralPath $projectPath -Value ([regex]::Replace($content, $versionPattern, $newVersion.ToString(), 1)) -NoNewline -Encoding utf8
        }
    }

    if ($newVersion -ne $currentVersion) {
        Invoke-Git "git add $projectRelativePath" { git add -- $projectRelativePath }
        Invoke-Git "git commit (chore(release): version $newVersion)" { git commit -m "chore(release): version $newVersion" }
    }
    Invoke-Git "git push origin $Branch" { git push origin $Branch }
    Invoke-Git "git tag $tagName" { git tag $tagName }
    Invoke-Git "git push origin $tagName" { git push origin $tagName }

    if ($DryRun) { Write-Host '[OK] DryRun finished; nothing changed.' -ForegroundColor Green; return }
    Wait-ReleaseWorkflow -TagName $tagName
    Write-Host "[OK] Release $tagName triggered." -ForegroundColor Green
}
finally {
    Pop-Location
}
