#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP_TARGET="${SMALL_YUKI_APP_TARGET:-$HOME/Applications/Small Yuki.app}"
DATA_ROOT="${SMALL_YUKI_HOME:-$HOME/Library/Application Support/small-yuki}"
BACKUP_ROOT="$DATA_ROOT/app-backups"
mkdir -p "$(dirname "$APP_TARGET")" "$BACKUP_ROOT"
STAGING_ROOT="$(mktemp -d "$(dirname "$APP_TARGET")/.small-yuki-install.XXXXXX")"
STAGING_APP="$STAGING_ROOT/Small Yuki.app"
BACKUP_APP=""
INSTALLED=0

# A failed replacement restores the previous bundle; persistent user files are never copied or removed.
cleanup() {
  if [[ "$INSTALLED" == "0" && -n "$BACKUP_APP" && ! -e "$APP_TARGET" ]]; then mv "$BACKUP_APP" "$APP_TARGET"; fi
  rm -rf "$STAGING_ROOT"
}
trap cleanup EXIT
if [[ -n "${SMALL_YUKI_PREBUILT_APP:-}" ]]; then
  cp -R "$SMALL_YUKI_PREBUILT_APP" "$STAGING_APP"
else
  "$PROJECT_ROOT/scripts/build-macos-app.sh" "$STAGING_APP"
fi
codesign --verify --deep --strict "$STAGING_APP"
/usr/libexec/PlistBuddy -c 'Print :SmallYukiNativeShell' "$STAGING_APP/Contents/Info.plist" | /usr/bin/grep -qx true
/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$STAGING_APP/Contents/Info.plist" | /usr/bin/grep -qx 'local.small-yuki'
[[ -x "$STAGING_APP/Contents/MacOS/small-yuki" && -x "$STAGING_APP/Contents/Resources/control/SmallYuki.Control" ]]
"$PROJECT_ROOT/scripts/stop-macos-control.sh"
if [[ -e "$APP_TARGET" ]]; then
  BACKUP_APP="$BACKUP_ROOT/Small Yuki.app.$(date +%Y%m%d-%H%M%S).$$"
  mv "$APP_TARGET" "$BACKUP_APP"
fi
mv "$STAGING_APP" "$APP_TARGET"
INSTALLED=1
printf 'Installed: %s\nPersistent data: %s\nBackup: %s\n' "$APP_TARGET" "$DATA_ROOT" "${BACKUP_APP:-none}"
