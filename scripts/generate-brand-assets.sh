#!/usr/bin/env bash
set -euo pipefail

# Derive small browser assets from the same reviewed master used by the native icon.
if [[ "$#" -ne 2 || ! -f "$1" ]]; then
  echo "Usage: $0 <logo.png> <brand-directory>" >&2
  exit 64
fi
SOURCE_LOGO="$1"
OUTPUT_ROOT="$2"
mkdir -p "$OUTPUT_ROOT"
for entry in '32:small-yuki-favicon.png' '64:small-yuki-brand.png' '180:small-yuki-touch-icon.png'; do
  size="${entry%%:*}"
  name="${entry#*:}"
  sips -z "$size" "$size" "$SOURCE_LOGO" --out "$OUTPUT_ROOT/$name" >/dev/null
done
