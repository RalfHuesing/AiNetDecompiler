#requires -Version 7.0
<#
.SYNOPSIS
    Runs the integration tests for AiNetDecompiler and writes the complete console output
    to a fixed file at temp/test-integration.log and test results to temp/TestResults/IntegrationTests.trx.

.DESCRIPTION
    Agents and automated workflows can inspect the complete execution output
    at the following path:
    <RepoRoot>/temp/test-integration.log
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
    -SuiteLabel 'IntegrationTests' `
    -ScriptName 'test-integration.ps1' `
    -TargetRelativePath 'tests/AiNetDecompiler.IntegrationTests/AiNetDecompiler.IntegrationTests.csproj' `
    -LogFileName 'test-integration.log' `
    -TrxFileName 'IntegrationTests.trx' `
    -ExitCode ([ref]$gateExitCode) `
    -TimeoutMinutes $TimeoutMinutes `
    -Filter $Filter `
    -AdditionalArgs $AdditionalArgs
exit $gateExitCode
