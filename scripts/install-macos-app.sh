#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP_TARGET="${SMALL_YUKI_APP_TARGET:-$HOME/Applications/Small Yuki.app}"
DATA_ROOT="${SMALL_YUKI_HOME:-$HOME/Library/Application Support/small-yuki}"
MODEL_NAME="Qwen_Qwen3.5-4B-Q4_K_M.gguf"
STAGING_ROOT="$(mktemp -d)"
STAGING_APP="$STAGING_ROOT/Small Yuki.app"
BACKUP_ROOT="$DATA_ROOT/app-backups"

cleanup() { rm -rf "$STAGING_ROOT"; }
trap cleanup EXIT

mkdir -p "$(dirname "$APP_TARGET")" "$DATA_ROOT/models" "$DATA_ROOT/runtime" "$DATA_ROOT/logs" "$BACKUP_ROOT"
if [[ -f "$PROJECT_ROOT/models/$MODEL_NAME" && ! -f "$DATA_ROOT/models/$MODEL_NAME" ]]; then
  cp "$PROJECT_ROOT/models/$MODEL_NAME" "$DATA_ROOT/models/$MODEL_NAME"
fi

"$PROJECT_ROOT/scripts/build-macos-app.sh" "$STAGING_APP"
if [[ -e "$APP_TARGET" ]]; then
  mv "$APP_TARGET" "$BACKUP_ROOT/Small Yuki.app.$(date +%Y%m%d-%H%M%S)"
fi
mv "$STAGING_APP" "$APP_TARGET"

echo "Installed: $APP_TARGET"
echo "Persistent data: $DATA_ROOT"
