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
export SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS="${SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS:-32}"

mkdir -p "$DATA_ROOT" "$DATA_ROOT/models" "$DATA_ROOT/runtime" "$LOG_ROOT"
export SMALL_YUKI_HOME="$DATA_ROOT"
export SMALL_YUKI_DATA_PATH="${SMALL_YUKI_DATA_PATH:-$DATA_ROOT/lancedb}"
export SMALL_YUKI_MCP_CONFIG_PATH="${SMALL_YUKI_MCP_CONFIG_PATH:-$DATA_ROOT/mcp-servers.json}"
# A separate operator-created file grants fast reads; an absent file grants no external capabilities.
export SMALL_YUKI_MINI_READ_CAPABILITIES_PATH="${SMALL_YUKI_MINI_READ_CAPABILITIES_PATH:-$DATA_ROOT/mini-read-capabilities.json}"
export SMALL_YUKI_WORKSPACE_ROOT="${SMALL_YUKI_WORKSPACE_ROOT:-$HOME/Documents}"
if [[ -n "${SMALL_YUKI_MODEL_PATH:-}" ]]; then
  export SMALL_YUKI_MODEL_PATH_EXPLICIT=1
else
  export SMALL_YUKI_MODEL_PATH="$DATA_ROOT/models/$MODEL_NAME"
fi
export SMALL_YUKI_LLAMA_BASE_URL="${SMALL_YUKI_LLAMA_BASE_URL:-http://127.0.0.1:8081/v1/}"
if [[ "${SMALL_YUKI_MODEL_PATH_EXPLICIT:-0}" != "1" && ! -f "$SMALL_YUKI_MODEL_PATH" ]]; then
  export SMALL_YUKI_AUTO_DOWNLOAD_MODEL=1
fi

llama_models_url="${SMALL_YUKI_LLAMA_BASE_URL%/}/models"
ready_timeout_seconds="${SMALL_YUKI_MODEL_READY_TIMEOUT_SECONDS:-90}"
if ! [[ "$ready_timeout_seconds" =~ ^[0-9]+$ ]] || (( ready_timeout_seconds < 1 || ready_timeout_seconds > 180 )); then
  ready_timeout_seconds=90
fi

llama_is_ready() {
  curl --fail --silent --show-error --max-time 2 "$llama_models_url" >/dev/null 2>&1
}

wait_for_llama() {
  local attempts=$((ready_timeout_seconds * 2))
  local attempt
  for ((attempt = 0; attempt < attempts; attempt++)); do
    if llama_is_ready; then
      return 0
    fi
    sleep 0.5
  done
  return 1
}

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
if llama_is_ready; then
  # A healthy configured server owns the endpoint already. Never start a second llama-server for this app instance.
  echo "using ready local llama-server at configured loopback endpoint" >>"$LOG_ROOT/launcher.log"
elif [[ -n "${SMALL_YUKI_LLAMA_BASE_URL+x}" && "$SMALL_YUKI_LLAMA_BASE_URL" != "http://127.0.0.1:8081/v1/" ]]; then
  echo "configured local llama-server is not ready; Control will start without local inference" >>"$LOG_ROOT/launcher.log"
elif [[ -x "$LLAMA_SERVER_BIN" && -f "$SMALL_YUKI_MODEL_PATH" ]]; then
  "$LLAMA_SERVER_BIN" -m "$SMALL_YUKI_MODEL_PATH" --alias small-yuki-local --host 127.0.0.1 --port 8081 -c "$CONTEXT_SIZE" -n "$SMALL_YUKI_MAX_RESPONSE_TOKENS" --parallel "$PARALLEL_REQUESTS" --jinja --no-webui >>"$LOG_ROOT/llama-server.log" 2>&1 &
  model_pid="$!"
  if ! wait_for_llama; then
    echo "bundled llama-server did not become ready before timeout; Control will start without inference" >>"$LOG_ROOT/launcher.log"
    model_pid=""
  fi
else
  echo "llama-server or model is not installed; Control will start and may download the model automatically" >>"$LOG_ROOT/launcher.log"
fi

cleanup() {
  [[ -n "$model_pid" ]] && kill "$model_pid" 2>/dev/null || true
}
trap cleanup EXIT INT TERM

run_dotnet_app "$RESOURCES/control" "SmallYuki.Control" >>"$LOG_ROOT/control.log" 2>&1 &
control_pid="$!"
open "http://127.0.0.1:8090"
wait "$control_pid"
