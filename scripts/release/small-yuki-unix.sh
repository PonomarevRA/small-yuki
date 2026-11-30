#!/usr/bin/env bash
set -euo pipefail

PACKAGE_ROOT="$(cd "$(dirname "$0")" && pwd)"
DATA_ROOT="${SMALL_YUKI_HOME:-${XDG_STATE_HOME:-$HOME/.local/state}/small-yuki}"
LOG_ROOT="$DATA_ROOT/logs"
MODEL_NAME="Qwen_Qwen3.5-4B-Q4_K_M.gguf"
CONTEXT_SIZE="${SMALL_YUKI_CONTEXT_SIZE:-8192}"
PARALLEL_REQUESTS="${SMALL_YUKI_PARALLEL_REQUESTS:-1}"

mkdir -p "$DATA_ROOT/models" "$DATA_ROOT/runtime" "$LOG_ROOT"
export SMALL_YUKI_HOME="$DATA_ROOT"
export SMALL_YUKI_DATA_PATH="${SMALL_YUKI_DATA_PATH:-$DATA_ROOT/lancedb}"
export SMALL_YUKI_MCP_CONFIG_PATH="${SMALL_YUKI_MCP_CONFIG_PATH:-$DATA_ROOT/mcp-servers.json}"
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
export SMALL_YUKI_MAX_RESPONSE_TOKENS="${SMALL_YUKI_MAX_RESPONSE_TOKENS:-2048}"
export SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS="${SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS:-32}"

LLAMA_SERVER_BIN="${SMALL_YUKI_LLAMA_SERVER_BIN:-$DATA_ROOT/runtime/llama-server}"
if [[ ! -x "$LLAMA_SERVER_BIN" ]] && command -v llama-server >/dev/null 2>&1; then
  LLAMA_SERVER_BIN="$(command -v llama-server)"
fi

model_pid=""
if [[ -x "$LLAMA_SERVER_BIN" && -f "$SMALL_YUKI_MODEL_PATH" ]]; then
  "$LLAMA_SERVER_BIN" -m "$SMALL_YUKI_MODEL_PATH" --alias small-yuki-local --host 127.0.0.1 --port 8081 -c "$CONTEXT_SIZE" -n "$SMALL_YUKI_MAX_RESPONSE_TOKENS" --parallel "$PARALLEL_REQUESTS" --jinja --no-webui >>"$LOG_ROOT/llama-server.log" 2>&1 &
  model_pid="$!"
else
  echo "llama-server or model is not installed; Control will start and may download the model automatically." >>"$LOG_ROOT/launcher.log"
fi

cleanup() {
  [[ -n "$model_pid" ]] && kill "$model_pid" 2>/dev/null || true
}
trap cleanup EXIT INT TERM

"$PACKAGE_ROOT/control/SmallYuki.Control" "$@" >>"$LOG_ROOT/control.log" 2>&1 &
control_pid="$!"
sleep 1
if command -v xdg-open >/dev/null 2>&1; then
  xdg-open "http://127.0.0.1:8090" >/dev/null 2>&1 || true
fi
wait "$control_pid"
