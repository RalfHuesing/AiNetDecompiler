#requires -Version 7.0
<#
.SYNOPSIS
    Builds the AiNetDecompiler solution and writes the complete console output
    to a fixed log file at temp/build.log.

.DESCRIPTION
    Agents and automated workflows can inspect the complete execution output
    at the following path:
    <RepoRoot>/temp/build.log
#>
[CmdletBinding()]
param(
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$AdditionalArgs
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'gate-common.ps1')

$gateExitCode = 1
Invoke-BuildGate -AdditionalArgs $AdditionalArgs -ExitCode ([ref]$gateExitCode)
exit $gateExitCode
