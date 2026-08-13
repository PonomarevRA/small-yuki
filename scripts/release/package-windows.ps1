[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('win-x64')]
    [string]$Rid,

    [Parameter(Mandatory = $true)]
    [ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+$')]
    [string]$Version,

    [Parameter(Mandatory = $true)]
    [string]$OutputDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Invoke-DotNet {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)

    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$outputFullPath = [System.IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $outputFullPath) {
    throw "Output already exists: $outputFullPath"
}

$packageRoot = Join-Path $outputFullPath 'small-yuki'
$releaseVersion = $Version.Substring(1)

Invoke-DotNet @('restore', (Join-Path $projectRoot 'SmallYuki.slnx'), '-r', $Rid)
New-Item -ItemType Directory -Path (Join-Path $packageRoot 'models') -Force | Out-Null

$publishArguments = @('-c', 'Release', '-r', $Rid, '--self-contained', 'true', '--no-restore', "-p:Version=$releaseVersion")
foreach ($project in @('SmallYuki.Control', 'SmallYuki.Mcp', 'SmallYuki.Acp')) {
    $projectPath = Join-Path $projectRoot "src/$project"
    $destination = Join-Path $packageRoot ($project -replace '^SmallYuki\.', '').ToLowerInvariant()
    $arguments = @('publish', $projectPath) + $publishArguments + @('-o', $destination)
    Invoke-DotNet -Arguments $arguments
}

Copy-Item (Join-Path $projectRoot 'models/model-manifest.json') (Join-Path $packageRoot 'models/model-manifest.json')
Copy-Item (Join-Path $projectRoot 'scripts/release/README.md') (Join-Path $packageRoot 'README.md')
Copy-Item (Join-Path $projectRoot 'scripts/release/small-yuki.windows.ps1') (Join-Path $packageRoot 'small-yuki.ps1')
Copy-Item (Join-Path $projectRoot 'scripts/release/small-yuki.cmd') (Join-Path $packageRoot 'small-yuki.cmd')
Copy-Item (Join-Path $projectRoot 'scripts/release/small-yuki-mcp.cmd') (Join-Path $packageRoot 'small-yuki-mcp.cmd')
Copy-Item (Join-Path $projectRoot 'scripts/release/small-yuki-acp.cmd') (Join-Path $packageRoot 'small-yuki-acp.cmd')

if (Get-ChildItem -LiteralPath $packageRoot -Recurse -Filter '*.gguf' | Select-Object -First 1) {
    throw 'A GGUF model must not be included in a release package.'
}

Write-Host "Packaged: $packageRoot"
