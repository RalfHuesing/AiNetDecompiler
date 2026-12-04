#requires -Version 7.0
<#
.SYNOPSIS
    Runs all tests in the AiNetDecompiler solution and writes the complete console output
    to a fixed file at temp/test.log and test results to temp/TestResults/.

.DESCRIPTION
    Agents and automated workflows can inspect the complete execution output
    at the following path:
    <RepoRoot>/temp/test.log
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
    -SuiteLabel 'All tests' `
    -ScriptName 'test.ps1' `
    -TargetRelativePath 'AiNetDecompiler.slnx' `
    -LogFileName 'test.log' `
    -ExitCode ([ref]$gateExitCode) `
    -TimeoutMinutes $TimeoutMinutes `
    -SequentialProjects `
    -Filter $Filter `
    -AdditionalArgs $AdditionalArgs
exit $gateExitCode
