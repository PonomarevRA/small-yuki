#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP_TARGET="${SMALL_YUKI_APP_TARGET:-$HOME/Applications/Small Yuki.app}"
DATA_ROOT="${SMALL_YUKI_HOME:-$HOME/Library/Application Support/small-yuki}"
STAGING_ROOT="$(mktemp -d)"
STAGING_APP="$STAGING_ROOT/Small Yuki.app"
BACKUP_ROOT="$DATA_ROOT/app-backups"

cleanup() { rm -rf "$STAGING_ROOT"; }
trap cleanup EXIT

if [[ ! -d "$DATA_ROOT" ]]; then
  echo "Persistent data folder not found: $DATA_ROOT" >&2
  echo "Run install-macos-app.sh first." >&2
  exit 1
fi

mkdir -p "$(dirname "$APP_TARGET")" "$BACKUP_ROOT"
"$PROJECT_ROOT/scripts/build-macos-app.sh" "$STAGING_APP"
if [[ -e "$APP_TARGET" ]]; then
  mv "$APP_TARGET" "$BACKUP_ROOT/Small Yuki.app.$(date +%Y%m%d-%H%M%S)"
fi
mv "$STAGING_APP" "$APP_TARGET"

echo "Updated: $APP_TARGET"
echo "Data was kept unchanged: $DATA_ROOT"
