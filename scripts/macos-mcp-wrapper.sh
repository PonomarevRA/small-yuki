#!/usr/bin/env bash
set -euo pipefail

APP_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DATA_ROOT="${SMALL_YUKI_HOME:-$HOME/Library/Application Support/small-yuki}"
export SMALL_YUKI_DATA_PATH="${SMALL_YUKI_DATA_PATH:-$DATA_ROOT/lancedb}"
export SMALL_YUKI_MCP_CONFIG_PATH="${SMALL_YUKI_MCP_CONFIG_PATH:-$DATA_ROOT/mcp-servers.json}"
export SMALL_YUKI_WORKSPACE_ROOT="${SMALL_YUKI_WORKSPACE_ROOT:-$HOME/Documents}"

if [[ -x "$APP_ROOT/Resources/mcp/SmallYuki.Mcp" ]]; then
  exec "$APP_ROOT/Resources/mcp/SmallYuki.Mcp" "$@"
fi

exec "${DOTNET_BIN:-dotnet}" "$APP_ROOT/Resources/mcp/SmallYuki.Mcp.dll" "$@"
