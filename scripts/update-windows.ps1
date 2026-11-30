#!/usr/bin/env pwsh
[CmdletBinding()]
param(
    [string]$InstallDirectory = (Join-Path $env:LOCALAPPDATA 'Programs\small-yuki'),
    [string]$SourceDirectory = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
& (Join-Path $projectRoot 'scripts/install-windows.ps1') -InstallDirectory $InstallDirectory -SourceDirectory $SourceDirectory
Write-Host 'Persistent data stays in:' (Join-Path $env:LOCALAPPDATA 'small-yuki')
