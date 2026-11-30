#!/usr/bin/env bash
set -euo pipefail
# Installation and update share the same verified staging, graceful stop and rollback behavior.
PROJECT_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
exec "$PROJECT_ROOT/scripts/install-macos-app.sh" "$@"
