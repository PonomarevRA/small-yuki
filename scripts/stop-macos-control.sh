#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP_TARGET="${SMALL_YUKI_APP_TARGET:-$HOME/Applications/Small Yuki.app}"
# Use bundle identity and graceful AppKit termination. Never kill the owner of an arbitrary port.
xcrun swift -module-cache-path "${TMPDIR:-/tmp}/small-yuki-swift-cache" "$PROJECT_ROOT/desktop/install/StopDesktop.swift" "$APP_TARGET"
CONTROL="$APP_TARGET/Contents/Resources/control/SmallYuki.Control"
if [[ -f "$CONTROL" ]] && /usr/sbin/lsof -t "$CONTROL" >/dev/null 2>&1; then
  echo "The exact installed Control executable is still in use. Close its legacy launcher and retry; no process was killed." >&2
  exit 1
fi
