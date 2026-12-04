#requires -Version 7.0
<#
.SYNOPSIS
    Runs the release gates, bumps the version, tags it and lets CI publish the GitHub release; or only builds the release archive.

.DESCRIPTION
    Default (tag release):
    1. Requires a clean working tree on -Branch, not behind origin.
    2. Version = <Version> of src/AiNetDecompiler/AiNetDecompiler.csproj; patch +1 when its tag already exists, or -Version (not lower than current).
    3. Gates: build.ps1, test.ps1, smoke.ps1 -Configuration Release.
    4. Pushes pending local commits, commits the version change, pushes the branch and the tag vX.Y.Z.
       On failure before the branch push the local bump is undone.
    5. .github/workflows/release.yml runs this script with -PackageOnly and attaches the archive.

    -PackageOnly: gates, then publish (see Invoke-PublishDecompiler in gate-common.ps1) and archive
    artifacts/AiNetDecompiler-<version>-win-x64.zip (exe, runtime files, packaging/README.md as README.md, LICENSE).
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

# Returns the number of local commits not yet on origin; pushing them is left to the caller (after the gates).
function Sync-Branch([string]$TargetBranch) {
    $current = (git branch --show-current).Trim()
    if ($current -ne $TargetBranch) { throw "Current branch is '$current'; releases are only allowed on '$TargetBranch'." }
    git fetch origin $TargetBranch
    if ($LASTEXITCODE -ne 0) { throw "git fetch origin $TargetBranch failed." }
    $behind = [int](git rev-list --count "HEAD..origin/$TargetBranch")
    if ($behind -gt 0) { throw "Local '$TargetBranch' is $behind commit(s) behind origin. Pull or rebase first." }
    return [int](git rev-list --count "origin/$TargetBranch..HEAD")
}

function Test-TagExists([string]$Tag) {
    if (git tag --list $Tag) { return $true }
    $remote = git ls-remote --tags origin "refs/tags/$Tag"
    if ($LASTEXITCODE -ne 0) { throw "git ls-remote for tag $Tag failed; cannot verify the tag is free." }
    return [bool]$remote
}

# Undoes the local bump after a failure; a pushed branch or tag is left in place and reported.
function Restore-AfterFailedRelease([string]$StartHead, [string]$TagName, [bool]$BranchPushed) {
    if ($BranchPushed) {
        Write-Host "[WARN] Branch was pushed but tag $TagName was not. Recover: git tag $TagName (if missing), then git push origin $TagName" -ForegroundColor Yellow
        return
    }
    if (git tag --list $TagName) { git tag -d $TagName | Out-Null }
    git reset --hard $StartHead | Out-Null
    Write-Host "[WARN] Release failed; local bump undone (reset to $StartHead)." -ForegroundColor Yellow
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
    Copy-Item -LiteralPath (Join-Path $RepoRoot 'packaging/README.md') -Destination (Join-Path $stage 'README.md')
    Copy-Item -LiteralPath (Join-Path $RepoRoot 'LICENSE') -Destination $stage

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
    $maxFailures = 5
    $failures = 0
    while ((Get-Date) -lt $deadline) {
        $json = gh run list --workflow release.yml --limit 5 --json databaseId,headBranch,status,conclusion,url
        if ($LASTEXITCODE -ne 0) {
            if (++$failures -ge $maxFailures) { throw "gh run list failed $failures times in a row; check the workflow manually." }
            Start-Sleep -Seconds 15
            continue
        }
        $failures = 0
        $run = $json | ConvertFrom-Json | Where-Object { $_.headBranch -eq $TagName } | Select-Object -First 1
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
    $pending = Sync-Branch $Branch

    if ($Version) {
        $newVersion = [version]$Version
        if ($newVersion -lt $currentVersion) { throw "-Version $newVersion is lower than the current project version $currentVersion." }
    }
    elseif (-not (Test-TagExists "v$currentVersion")) { $newVersion = $currentVersion }
    else { $newVersion = [version]"$($currentVersion.Major).$($currentVersion.Minor).$($currentVersion.Build + 1)" }
    $tagName = "v$newVersion"
    if (Test-TagExists $tagName) { throw "Tag $tagName already exists (locally or on origin)." }

    Write-Host "AiNetDecompiler release: $currentVersion -> $newVersion (tag $tagName, branch $Branch, DryRun=$DryRun)" -ForegroundColor White

    if ($DryRun) {
        Write-Host '[INFO] Plan: run gates (build, tests, smoke).' -ForegroundColor Cyan
        if ($pending -gt 0) { Write-Host "[INFO] Plan: git push origin $Branch ($pending pending commit(s))." -ForegroundColor Cyan }
        if ($newVersion -ne $currentVersion) { Write-Host "[INFO] Plan: set <Version> to $newVersion in $projectRelativePath and commit it." -ForegroundColor Cyan }
        Write-Host "[INFO] Plan: git push origin $Branch; git tag $tagName; git push origin $tagName." -ForegroundColor Cyan
        Write-Host '[OK] DryRun finished; nothing changed.' -ForegroundColor Green
        return
    }

    Invoke-ReleaseGates
    Assert-CleanWorkingTree
    if ($pending -gt 0) { Invoke-Git "git push origin $Branch ($pending pending commit(s))" { git push origin $Branch } }

    $startHead = (git rev-parse HEAD).Trim()
    $branchPushed = $false
    try {
        if ($newVersion -ne $currentVersion) {
            $content = Get-Content -LiteralPath $projectPath -Raw
            Set-Content -LiteralPath $projectPath -Value ([regex]::Replace($content, $versionPattern, $newVersion.ToString(), 1)) -NoNewline -Encoding utf8
            Invoke-Git "git add $projectRelativePath" { git add -- $projectRelativePath }
            Invoke-Git "git commit (chore(release): version $newVersion)" { git commit -m "chore(release): version $newVersion" }
        }
        Invoke-Git "git push origin $Branch" { git push origin $Branch }
        $branchPushed = $true
        Invoke-Git "git tag $tagName" { git tag $tagName }
        Invoke-Git "git push origin $tagName" { git push origin $tagName }
    }
    catch {
        Restore-AfterFailedRelease -StartHead $startHead -TagName $tagName -BranchPushed $branchPushed
        throw
    }

    Wait-ReleaseWorkflow -TagName $tagName
    Write-Host "[OK] Release $tagName triggered." -ForegroundColor Green
}
finally {
    Pop-Location
}
