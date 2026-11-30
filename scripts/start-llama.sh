#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
MODEL_PATH="${SMALL_YUKI_MODEL_PATH:-$PROJECT_ROOT/models/Qwen_Qwen3.5-4B-Q4_K_M.gguf}"
LLAMA_SERVER_BIN="${LLAMA_SERVER_BIN:-llama-server}"
CONTEXT_SIZE="${SMALL_YUKI_CONTEXT_SIZE:-8192}"
PARALLEL_REQUESTS="${SMALL_YUKI_PARALLEL_REQUESTS:-1}"
MAX_RESPONSE_TOKENS="${SMALL_YUKI_MAX_RESPONSE_TOKENS:-2048}"

if [[ ! -f "$MODEL_PATH" ]]; then
  echo "Model not found: $MODEL_PATH" >&2
  echo "Copy the GGUF file into $PROJECT_ROOT/models/ or set SMALL_YUKI_MODEL_PATH." >&2
  exit 1
fi

# Preserve an explicit operator override, including zero to disable the prompt cache.
export LLAMA_ARG_CACHE_RAM="${LLAMA_ARG_CACHE_RAM-512}"

exec "$LLAMA_SERVER_BIN" \
  -m "$MODEL_PATH" \
  --alias small-yuki-local \
  --host 127.0.0.1 \
  --port 8081 \
  -c "$CONTEXT_SIZE" \
  -n "$MAX_RESPONSE_TOKENS" \
  --parallel "$PARALLEL_REQUESTS" \
  --jinja \
  --no-webui
