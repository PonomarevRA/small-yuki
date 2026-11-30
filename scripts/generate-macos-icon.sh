#!/usr/bin/env bash
set -euo pipefail

# Create a deterministic AppIcon.icns from the versioned PNG or legacy SVG master. The PNG
# intermediates live in a temporary directory and are never committed.
if [[ "$#" -ne 2 ]]; then
  echo "Usage: $0 <logo.png|logo.svg> <AppIcon.icns>" >&2
  exit 64
fi

SOURCE_LOGO="$1"
OUTPUT_ICON="$2"

if [[ ! -f "$SOURCE_LOGO" ]]; then
  echo "Logo source does not exist: $SOURCE_LOGO" >&2
  exit 66
fi

for command in qlmanage sips iconutil; do
  if ! command -v "$command" >/dev/null 2>&1; then
    echo "macOS tool '$command' is required to build the application icon." >&2
    exit 69
  fi
done

TEMP_DIR="$(mktemp -d "${TMPDIR:-/tmp}/small-yuki-icon.XXXXXX")"
cleanup() { rm -rf "$TEMP_DIR"; }
trap cleanup EXIT

ICONSET="$TEMP_DIR/AppIcon.iconset"
mkdir -p "$ICONSET" "$(dirname "$OUTPUT_ICON")"

# The redesigned icon uses a raster master. SVG remains supported for historical callers.
if [[ "$SOURCE_LOGO" == *.png ]]; then
  sips -z 1024 1024 "$SOURCE_LOGO" --out "$TEMP_DIR/logo-1024.png" >/dev/null
else
  qlmanage -t -s 1024 -o "$TEMP_DIR" "$SOURCE_LOGO" >/dev/null
  THUMBNAIL="$TEMP_DIR/$(basename "$SOURCE_LOGO").png"
  if [[ ! -f "$THUMBNAIL" ]]; then
    echo "Quick Look did not render the logo source: $SOURCE_LOGO" >&2
    exit 70
  fi
  sips -z 1024 1024 "$THUMBNAIL" --out "$TEMP_DIR/logo-1024.png" >/dev/null
fi

for size in 16 32 128 256 512; do
  sips -z "$size" "$size" "$TEMP_DIR/logo-1024.png" --out "$ICONSET/icon_${size}x${size}.png" >/dev/null
  double_size=$((size * 2))
  sips -z "$double_size" "$double_size" "$TEMP_DIR/logo-1024.png" --out "$ICONSET/icon_${size}x${size}@2x.png" >/dev/null
done

iconutil -c icns "$ICONSET" -o "$OUTPUT_ICON"
