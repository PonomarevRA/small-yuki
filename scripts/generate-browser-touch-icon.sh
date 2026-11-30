#!/usr/bin/env bash
set -euo pipefail

# Regenerate the checked-in Apple touch icon from the canonical PNG or legacy SVG master.
if [[ "$#" -ne 2 ]]; then
  echo "Usage: $0 <logo.png|logo.svg> <touch-icon.png>" >&2
  exit 64
fi

SOURCE_LOGO="$1"
OUTPUT_ICON="$2"
if [[ ! -f "$SOURCE_LOGO" ]]; then
  echo "Logo source does not exist: $SOURCE_LOGO" >&2
  exit 66
fi

for command in qlmanage sips; do
  if ! command -v "$command" >/dev/null 2>&1; then
    echo "macOS tool '$command' is required to build the touch icon." >&2
    exit 69
  fi
done

TEMP_DIR="$(mktemp -d "${TMPDIR:-/tmp}/small-yuki-touch-icon.XXXXXX")"
cleanup() { rm -rf "$TEMP_DIR"; }
trap cleanup EXIT

mkdir -p "$(dirname "$OUTPUT_ICON")"
if [[ "$SOURCE_LOGO" == *.png ]]; then
  sips -z 180 180 "$SOURCE_LOGO" --out "$OUTPUT_ICON" >/dev/null
else
  qlmanage -t -s 1024 -o "$TEMP_DIR" "$SOURCE_LOGO" >/dev/null
  THUMBNAIL="$TEMP_DIR/$(basename "$SOURCE_LOGO").png"
  if [[ ! -f "$THUMBNAIL" ]]; then
    echo "Quick Look did not render the logo source: $SOURCE_LOGO" >&2
    exit 70
  fi
  sips -z 180 180 "$THUMBNAIL" --out "$OUTPUT_ICON" >/dev/null
fi
