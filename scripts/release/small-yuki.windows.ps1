[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$packageRoot = $PSScriptRoot
$dataRoot = if ($env:SMALL_YUKI_HOME) { $env:SMALL_YUKI_HOME } else { Join-Path $env:LOCALAPPDATA 'small-yuki' }
$logRoot = Join-Path $dataRoot 'logs'
$modelName = 'Qwen_Qwen3.5-4B-Q4_K_M.gguf'

New-Item -ItemType Directory -Path (Join-Path $dataRoot 'models'), (Join-Path $dataRoot 'runtime'), $logRoot -Force | Out-Null
$env:SMALL_YUKI_HOME = $dataRoot
if (-not $env:SMALL_YUKI_DATA_PATH) { $env:SMALL_YUKI_DATA_PATH = Join-Path $dataRoot 'lancedb' }
if (-not $env:SMALL_YUKI_MCP_CONFIG_PATH) { $env:SMALL_YUKI_MCP_CONFIG_PATH = Join-Path $dataRoot 'mcp-servers.json' }
if (-not $env:SMALL_YUKI_WORKSPACE_ROOT) { $env:SMALL_YUKI_WORKSPACE_ROOT = Join-Path $env:USERPROFILE 'Documents' }
if ($env:SMALL_YUKI_MODEL_PATH) {
    $env:SMALL_YUKI_MODEL_PATH_EXPLICIT = '1'
} else {
    $env:SMALL_YUKI_MODEL_PATH = Join-Path (Join-Path $dataRoot 'models') $modelName
}
if (-not $env:SMALL_YUKI_LLAMA_BASE_URL) { $env:SMALL_YUKI_LLAMA_BASE_URL = 'http://127.0.0.1:8081/v1/' }
if ($env:SMALL_YUKI_MODEL_PATH_EXPLICIT -ne '1' -and -not (Test-Path -LiteralPath $env:SMALL_YUKI_MODEL_PATH)) {
    $env:SMALL_YUKI_AUTO_DOWNLOAD_MODEL = '1'
}
if (-not $env:SMALL_YUKI_MAX_RESPONSE_TOKENS) { $env:SMALL_YUKI_MAX_RESPONSE_TOKENS = '2048' }
if (-not $env:SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS) { $env:SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS = '32' }

$llamaServer = $env:SMALL_YUKI_LLAMA_SERVER_BIN
if (-not $llamaServer) {
    $localServer = Join-Path (Join-Path $dataRoot 'runtime') 'llama-server.exe'
    if (Test-Path -LiteralPath $localServer) {
        $llamaServer = $localServer
    } else {
        $fromPath = Get-Command llama-server.exe -ErrorAction SilentlyContinue
        if ($fromPath) { $llamaServer = $fromPath.Source }
    }
}

$modelProcess = $null
if ($llamaServer -and (Test-Path -LiteralPath $llamaServer) -and (Test-Path -LiteralPath $env:SMALL_YUKI_MODEL_PATH)) {
    $arguments = @('-m', $env:SMALL_YUKI_MODEL_PATH, '--alias', 'small-yuki-local', '--host', '127.0.0.1', '--port', '8081', '-c', ($env:SMALL_YUKI_CONTEXT_SIZE ?? '8192'), '-n', $env:SMALL_YUKI_MAX_RESPONSE_TOKENS, '--parallel', ($env:SMALL_YUKI_PARALLEL_REQUESTS ?? '1'), '--jinja', '--no-webui')
    $modelProcess = Start-Process -FilePath $llamaServer -ArgumentList $arguments -RedirectStandardOutput (Join-Path $logRoot 'llama-server.log') -RedirectStandardError (Join-Path $logRoot 'llama-server-error.log') -PassThru
} else {
    Add-Content -LiteralPath (Join-Path $logRoot 'launcher.log') -Value 'llama-server or model is not installed; Control will start and may download the model automatically.'
}

try {
    $control = Join-Path $packageRoot 'control/SmallYuki.Control.exe'
    $controlProcess = Start-Process -FilePath $control -RedirectStandardOutput (Join-Path $logRoot 'control.log') -RedirectStandardError (Join-Path $logRoot 'control-error.log') -PassThru
    Start-Sleep -Seconds 1
    Start-Process 'http://127.0.0.1:8090' | Out-Null
    Wait-Process -Id $controlProcess.Id
} finally {
    if ($modelProcess -and -not $modelProcess.HasExited) {
        Stop-Process -Id $modelProcess.Id -ErrorAction SilentlyContinue
    }
}
