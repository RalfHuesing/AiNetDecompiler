#requires -Version 7.0
<#
.SYNOPSIS
    Runs the fast tests for AiNetDecompiler and writes the complete console output
    to a fixed file at temp/test-fast.log and test results to temp/TestResults/FastTests.trx.

.DESCRIPTION
    Agents and automated workflows can inspect the complete execution output
    at the following path:
    <RepoRoot>/temp/test-fast.log
#>
[CmdletBinding()]
param(
    [string]$Filter = '',
    [ValidateRange(1, 240)]
    [int]$TimeoutMinutes = 30,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$AdditionalArgs
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'gate-common.ps1')

$gateExitCode = 1
Invoke-TestGate `
    -SuiteLabel 'FastTests' `
    -ScriptName 'test-fast.ps1' `
    -TargetRelativePath 'tests/AiNetDecompiler.Tests/AiNetDecompiler.Tests.csproj' `
    -LogFileName 'test-fast.log' `
    -TrxFileName 'FastTests.trx' `
    -ExitCode ([ref]$gateExitCode) `
    -TimeoutMinutes $TimeoutMinutes `
    -Filter $Filter `
    -AdditionalArgs $AdditionalArgs
exit $gateExitCode
