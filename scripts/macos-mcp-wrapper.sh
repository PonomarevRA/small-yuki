#!/usr/bin/env bash
set -euo pipefail

APP_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DATA_ROOT="${SMALL_YUKI_HOME:-$HOME/Library/Application Support/small-yuki}"
export SMALL_YUKI_DATA_PATH="${SMALL_YUKI_DATA_PATH:-$DATA_ROOT/lancedb}"
export SMALL_YUKI_MCP_CONFIG_PATH="${SMALL_YUKI_MCP_CONFIG_PATH:-$DATA_ROOT/mcp-servers.json}"
# A separate operator-created file grants fast reads; an absent file grants no external capabilities.
export SMALL_YUKI_MINI_READ_CAPABILITIES_PATH="${SMALL_YUKI_MINI_READ_CAPABILITIES_PATH:-$DATA_ROOT/mini-read-capabilities.json}"
export SMALL_YUKI_WORKSPACE_ROOT="${SMALL_YUKI_WORKSPACE_ROOT:-$HOME/Documents}"
# MCP is a separate process from the Control UI. Keep its model endpoint explicit and aligned with the bundled
# loopback server so it cannot silently fall back to a different host configuration.
export SMALL_YUKI_LLAMA_BASE_URL="${SMALL_YUKI_LLAMA_BASE_URL:-http://127.0.0.1:8081/v1/}"

if [[ -x "$APP_ROOT/Resources/mcp/SmallYuki.Mcp" ]]; then
  exec "$APP_ROOT/Resources/mcp/SmallYuki.Mcp" "$@"
fi

exec "${DOTNET_BIN:-dotnet}" "$APP_ROOT/Resources/mcp/SmallYuki.Mcp.dll" "$@"
