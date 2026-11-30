#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
MODEL_PATH="${SMALL_YUKI_ICON_E2E_MODEL_PATH:-$HOME/Library/Application Support/small-yuki/models/Qwen_Qwen3.5-4B-Q4_K_M.gguf}"
IMAGE="${SMALL_YUKI_ICON_E2E_IMAGE:-ghcr.io/ggml-org/llama.cpp:server}"
BASE_URL="${SMALL_YUKI_ICON_E2E_BASE_URL:-http://127.0.0.1:8081/v1/}"
LABEL="small-yuki.live-icon-e2e=true"

cleanup() {
  local container_ids
  container_ids="$(docker ps --all --quiet --filter "label=$LABEL")"
  if [[ -n "$container_ids" ]]; then
    docker rm --force $container_ids >/dev/null
  fi
}
trap cleanup EXIT INT TERM

if [[ ! -f "$MODEL_PATH" ]]; then
  echo "Standalone GGUF model not found: $MODEL_PATH" >&2
  exit 1
fi

if curl --fail --silent --max-time 2 "${BASE_URL%/}/models" >/dev/null 2>&1; then
  echo "Using existing llama-server at $BASE_URL"
else
  # Tests use --pull=never. Bootstrap the small server image deliberately once; the 3 GB model is never downloaded.
  if ! docker image inspect "$IMAGE" >/dev/null 2>&1; then
    echo "No llama-server on $BASE_URL and Docker image is not cached: $IMAGE" >&2
    echo "Start the local runtime or pull the image once outside the test." >&2
    exit 1
  fi
fi

cd "$PROJECT_ROOT"
SMALL_YUKI_ICON_E2E=true \
SMALL_YUKI_ICON_E2E_MODEL_PATH="$MODEL_PATH" \
SMALL_YUKI_ICON_E2E_BASE_URL="$BASE_URL" \
SMALL_YUKI_ICON_E2E_IMAGE="$IMAGE" \
dotnet test tests/SmallYuki.Mcp.Tests/SmallYuki.Mcp.Tests.csproj --filter "FullyQualifiedName~LiveIconGenerationDockerTests" --no-restore
