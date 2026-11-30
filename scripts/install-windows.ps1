#!/usr/bin/env pwsh
[CmdletBinding()]
param(
    [string]$InstallDirectory = (Join-Path $env:LOCALAPPDATA 'Programs\small-yuki'),
    [string]$SourceDirectory = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $SourceDirectory) {
    $releaseRoot = Join-Path $projectRoot 'dist\small-yuki'
    if (-not (Test-Path -LiteralPath $releaseRoot)) {
        throw "Release folder not found: $releaseRoot. Build it with scripts/release/package-windows.ps1 first."
    }
    $SourceDirectory = $releaseRoot
}

$SourceDirectory = [System.IO.Path]::GetFullPath($SourceDirectory)
New-Item -ItemType Directory -Path $InstallDirectory -Force | Out-Null
Get-ChildItem -LiteralPath $SourceDirectory -Force | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $InstallDirectory $_.Name) -Recurse -Force
}

Write-Host "Installed Small Yuki to: $InstallDirectory"
Write-Host "Start with: $(Join-Path $InstallDirectory 'small-yuki.cmd')"
