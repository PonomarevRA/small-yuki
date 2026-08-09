#!/usr/bin/env bash
set -euo pipefail

APP_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
RESOURCES="$APP_ROOT/Resources"
DATA_ROOT="${SMALL_YUKI_HOME:-$HOME/Library/Application Support/small-yuki}"
LOG_ROOT="$DATA_ROOT/logs"
MODEL_NAME="Qwen_Qwen3.5-4B-Q4_K_M.gguf"
CONTEXT_SIZE="${SMALL_YUKI_CONTEXT_SIZE:-8192}"
PARALLEL_REQUESTS="${SMALL_YUKI_PARALLEL_REQUESTS:-1}"
export SMALL_YUKI_MAX_RESPONSE_TOKENS="${SMALL_YUKI_MAX_RESPONSE_TOKENS:-2048}"
export SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS="${SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS:-3}"

mkdir -p "$DATA_ROOT" "$DATA_ROOT/models" "$DATA_ROOT/runtime" "$LOG_ROOT"
export SMALL_YUKI_DATA_PATH="${SMALL_YUKI_DATA_PATH:-$DATA_ROOT/lancedb}"
export SMALL_YUKI_MCP_CONFIG_PATH="${SMALL_YUKI_MCP_CONFIG_PATH:-$DATA_ROOT/mcp-servers.json}"
export SMALL_YUKI_WORKSPACE_ROOT="${SMALL_YUKI_WORKSPACE_ROOT:-$HOME/Documents}"
export SMALL_YUKI_MODEL_PATH="${SMALL_YUKI_MODEL_PATH:-$DATA_ROOT/models/$MODEL_NAME}"

run_dotnet_app() {
  local app_dir="$1"
  local executable="$2"
  if [[ -x "$app_dir/$executable" ]]; then
    "$app_dir/$executable"
  else
    "${DOTNET_BIN:-dotnet}" "$app_dir/$executable.dll"
  fi
}

if [[ ! -f "$SMALL_YUKI_MODEL_PATH" && -f "$RESOURCES/models/$MODEL_NAME" ]]; then
  export SMALL_YUKI_MODEL_PATH="$RESOURCES/models/$MODEL_NAME"
fi

LLAMA_SERVER_BIN="${SMALL_YUKI_LLAMA_SERVER_BIN:-$DATA_ROOT/runtime/llama-server}"
if [[ ! -x "$LLAMA_SERVER_BIN" && -x "$RESOURCES/bin/llama-server" ]]; then
  LLAMA_SERVER_BIN="$RESOURCES/bin/llama-server"
fi
if [[ ! -x "$LLAMA_SERVER_BIN" ]] && command -v llama-server >/dev/null 2>&1; then
  LLAMA_SERVER_BIN="$(command -v llama-server)"
fi

model_pid=""
if [[ -x "$LLAMA_SERVER_BIN" && -f "$SMALL_YUKI_MODEL_PATH" ]]; then
  "$LLAMA_SERVER_BIN" -m "$SMALL_YUKI_MODEL_PATH" --alias small-yuki-local --host 127.0.0.1 --port 8081 -c "$CONTEXT_SIZE" -n "$SMALL_YUKI_MAX_RESPONSE_TOKENS" --parallel "$PARALLEL_REQUESTS" --jinja --no-webui >>"$LOG_ROOT/llama-server.log" 2>&1 &
  model_pid="$!"
else
  echo "llama-server or model is not installed; UI will start without inference." >>"$LOG_ROOT/launcher.log"
fi

cleanup() {
  [[ -n "$model_pid" ]] && kill "$model_pid" 2>/dev/null || true
}
trap cleanup EXIT INT TERM

run_dotnet_app "$RESOURCES/control" "SmallYuki.Control" >>"$LOG_ROOT/control.log" 2>&1 &
control_pid="$!"
sleep 1
open "http://127.0.0.1:8090"
wait "$control_pid"
