#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "$0")/.." && pwd -P)"
APP_PATH="${1:-$PROJECT_ROOT/dist/Small Yuki.app}"
SELF_CONTAINED="${SMALL_YUKI_SELF_CONTAINED:-1}"
TARGET_RID="${SMALL_YUKI_TARGET_RID:-osx-arm64}"
RELEASE_VERSION="${SMALL_YUKI_VERSION:-0.4.2}"
MODEL_NAME="Qwen_Qwen3.5-4B-Q4_K_M.gguf"
LOGO_SOURCE="$PROJECT_ROOT/src/SmallYuki.Control/wwwroot/assets/brand/small-yuki-logo.png"

if [[ ! "$TARGET_RID" =~ ^osx-(arm64|x64)$ ]]; then
  echo "SMALL_YUKI_TARGET_RID must be osx-arm64 or osx-x64; got: $TARGET_RID" >&2
  exit 64
fi

if [[ ! "$RELEASE_VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  echo "SMALL_YUKI_VERSION must be X.Y.Z; got: $RELEASE_VERSION" >&2
  exit 64
fi

if [[ -e "$APP_PATH" ]]; then
  echo "Output already exists: $APP_PATH" >&2
  echo "Choose an empty path, or use install-macos-app.sh / update-macos-app.sh." >&2
  exit 1
fi

mkdir -p "$APP_PATH/Contents/MacOS" "$APP_PATH/Contents/Resources" "$APP_PATH/Contents/Resources/bin" "$APP_PATH/Contents/Resources/models"

# Let publish restore each project with the same RID, self-contained mode and version.
PUBLISH_ARGS=(-c Release "-p:Version=$RELEASE_VERSION")
if [[ "$SELF_CONTAINED" == "1" ]]; then
  PUBLISH_ARGS+=(-r "$TARGET_RID" --self-contained true)
fi

dotnet publish "$PROJECT_ROOT/src/SmallYuki.Control" "${PUBLISH_ARGS[@]}" -o "$APP_PATH/Contents/Resources/control"
dotnet publish "$PROJECT_ROOT/src/SmallYuki.Mcp" "${PUBLISH_ARGS[@]}" -o "$APP_PATH/Contents/Resources/mcp"
dotnet publish "$PROJECT_ROOT/src/SmallYuki.Acp" "${PUBLISH_ARGS[@]}" -o "$APP_PATH/Contents/Resources/acp"

SWIFT_ARCH="arm64"
if [[ "$TARGET_RID" == "osx-x64" ]]; then SWIFT_ARCH="x86_64"; fi
xcrun swiftc -module-cache-path "${TMPDIR:-/tmp}/small-yuki-swift-cache" -swift-version 5 -O -target "$SWIFT_ARCH-apple-macos13.0" \
  -framework AppKit -framework WebKit "$PROJECT_ROOT"/desktop/macos/*.swift \
  -o "$APP_PATH/Contents/MacOS/small-yuki"
cp "$PROJECT_ROOT/scripts/macos-mcp-wrapper.sh" "$APP_PATH/Contents/MacOS/small-yuki-mcp"
cp "$PROJECT_ROOT/scripts/macos-acp-wrapper.sh" "$APP_PATH/Contents/MacOS/small-yuki-acp"
chmod +x "$APP_PATH/Contents/MacOS/small-yuki" "$APP_PATH/Contents/MacOS/small-yuki-mcp" "$APP_PATH/Contents/MacOS/small-yuki-acp"
cp "$PROJECT_ROOT/models/"*.json "$APP_PATH/Contents/Resources/models/"
"$PROJECT_ROOT/scripts/generate-macos-icon.sh" "$LOGO_SOURCE" "$APP_PATH/Contents/Resources/AppIcon.icns"

cat >"$APP_PATH/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleName</key><string>Small Yuki</string>
  <key>CFBundleDisplayName</key><string>Small Yuki</string>
  <key>CFBundleIdentifier</key><string>local.small-yuki</string>
  <key>CFBundleVersion</key><string>$RELEASE_VERSION</string>
  <key>CFBundleShortVersionString</key><string>$RELEASE_VERSION</string>
  <key>CFBundleExecutable</key><string>small-yuki</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>SmallYukiNativeShell</key><true/>
  <key>NSHighResolutionCapable</key><true/>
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

# Ad-hoc signing supports local installation; distribution notarization is a separate release step.
codesign --force --deep --sign - "$APP_PATH"
codesign --verify --deep --strict "$APP_PATH"
echo "Built: $APP_PATH"
