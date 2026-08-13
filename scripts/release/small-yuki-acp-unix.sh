#!/usr/bin/env bash
set -euo pipefail

PACKAGE_ROOT="$(cd "$(dirname "$0")" && pwd)"
DATA_ROOT="${SMALL_YUKI_HOME:-${XDG_STATE_HOME:-$HOME/.local/state}/small-yuki}"
export SMALL_YUKI_DATA_PATH="${SMALL_YUKI_DATA_PATH:-$DATA_ROOT/lancedb}"
export SMALL_YUKI_MCP_CONFIG_PATH="${SMALL_YUKI_MCP_CONFIG_PATH:-$DATA_ROOT/mcp-servers.json}"
export SMALL_YUKI_WORKSPACE_ROOT="${SMALL_YUKI_WORKSPACE_ROOT:-$HOME/Documents}"

exec "$PACKAGE_ROOT/acp/SmallYuki.Acp" "$@"
