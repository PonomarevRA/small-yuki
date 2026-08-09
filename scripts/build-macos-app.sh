#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP_PATH="${1:-$PROJECT_ROOT/dist/Small Yuki.app}"
SELF_CONTAINED="${SMALL_YUKI_SELF_CONTAINED:-0}"
MODEL_NAME="Qwen_Qwen3.5-4B-Q4_K_M.gguf"

if [[ -e "$APP_PATH" ]]; then
  echo "Output already exists: $APP_PATH" >&2
  echo "Choose an empty path, or use install-macos-app.sh / update-macos-app.sh." >&2
  exit 1
fi

mkdir -p "$APP_PATH/Contents/MacOS" "$APP_PATH/Contents/Resources" "$APP_PATH/Contents/Resources/bin" "$APP_PATH/Contents/Resources/models"

PUBLISH_ARGS=(-c Release --no-restore)
if [[ "$SELF_CONTAINED" == "1" ]]; then
  dotnet restore "$PROJECT_ROOT/SmallYuki.slnx" -r osx-arm64 --ignore-failed-sources
  PUBLISH_ARGS+=(-r osx-arm64 --self-contained true)
fi

dotnet publish "$PROJECT_ROOT/src/SmallYuki.Control" "${PUBLISH_ARGS[@]}" -o "$APP_PATH/Contents/Resources/control"
dotnet publish "$PROJECT_ROOT/src/SmallYuki.Mcp" "${PUBLISH_ARGS[@]}" -o "$APP_PATH/Contents/Resources/mcp"
dotnet publish "$PROJECT_ROOT/src/SmallYuki.Acp" "${PUBLISH_ARGS[@]}" -o "$APP_PATH/Contents/Resources/acp"

cp "$PROJECT_ROOT/scripts/macos-app-launcher.sh" "$APP_PATH/Contents/MacOS/small-yuki"
cp "$PROJECT_ROOT/scripts/macos-mcp-wrapper.sh" "$APP_PATH/Contents/MacOS/small-yuki-mcp"
cp "$PROJECT_ROOT/scripts/macos-acp-wrapper.sh" "$APP_PATH/Contents/MacOS/small-yuki-acp"
chmod +x "$APP_PATH/Contents/MacOS/small-yuki" "$APP_PATH/Contents/MacOS/small-yuki-mcp" "$APP_PATH/Contents/MacOS/small-yuki-acp"

cat >"$APP_PATH/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleName</key><string>Small Yuki</string>
  <key>CFBundleDisplayName</key><string>Small Yuki</string>
  <key>CFBundleIdentifier</key><string>local.small-yuki</string>
  <key>CFBundleVersion</key><string>0.1.0</string>
  <key>CFBundleShortVersionString</key><string>0.1.0</string>
  <key>CFBundleExecutable</key><string>small-yuki</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
</dict></plist>
PLIST

if [[ "${SMALL_YUKI_BUNDLE_MODEL:-0}" == "1" && -f "$PROJECT_ROOT/models/$MODEL_NAME" ]]; then
  cp "$PROJECT_ROOT/models/$MODEL_NAME" "$APP_PATH/Contents/Resources/models/$MODEL_NAME"
fi

if [[ -n "${SMALL_YUKI_LLAMA_SERVER_BIN:-}" ]]; then
  cp "$SMALL_YUKI_LLAMA_SERVER_BIN" "$APP_PATH/Contents/Resources/bin/llama-server"
  chmod +x "$APP_PATH/Contents/Resources/bin/llama-server"
fi

echo "Built: $APP_PATH"
