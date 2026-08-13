#!/usr/bin/env bash
set -euo pipefail

if [[ "$#" -ne 3 ]]; then
  echo "Usage: $0 <linux-x64> <vX.Y.Z> <empty-output-directory>" >&2
  exit 64
fi

RID="$1"
TAG="$2"
OUTPUT_DIRECTORY="$3"
PROJECT_ROOT="$(cd "$(dirname "$0")/../.." && pwd)"

if [[ "$RID" != "linux-x64" ]]; then
  echo "Only linux-x64 is supported by this packager; got: $RID" >&2
  exit 64
fi

if [[ ! "$TAG" =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  echo "Version tag must be vX.Y.Z; got: $TAG" >&2
  exit 64
fi

if [[ -e "$OUTPUT_DIRECTORY" ]]; then
  echo "Output already exists: $OUTPUT_DIRECTORY" >&2
  exit 1
fi

VERSION="${TAG#v}"
PACKAGE_ROOT="$OUTPUT_DIRECTORY/small-yuki"
PUBLISH_ARGS=(-c Release -r "$RID" --self-contained true --no-restore "-p:Version=$VERSION")

dotnet restore "$PROJECT_ROOT/SmallYuki.slnx" -r "$RID"
mkdir -p "$PACKAGE_ROOT/models"

dotnet publish "$PROJECT_ROOT/src/SmallYuki.Control" "${PUBLISH_ARGS[@]}" -o "$PACKAGE_ROOT/control"
dotnet publish "$PROJECT_ROOT/src/SmallYuki.Mcp" "${PUBLISH_ARGS[@]}" -o "$PACKAGE_ROOT/mcp"
dotnet publish "$PROJECT_ROOT/src/SmallYuki.Acp" "${PUBLISH_ARGS[@]}" -o "$PACKAGE_ROOT/acp"

cp "$PROJECT_ROOT/models/model-manifest.json" "$PACKAGE_ROOT/models/model-manifest.json"
cp "$PROJECT_ROOT/scripts/release/README.md" "$PACKAGE_ROOT/README.md"
cp "$PROJECT_ROOT/scripts/release/small-yuki-unix.sh" "$PACKAGE_ROOT/small-yuki"
cp "$PROJECT_ROOT/scripts/release/small-yuki-mcp-unix.sh" "$PACKAGE_ROOT/small-yuki-mcp"
cp "$PROJECT_ROOT/scripts/release/small-yuki-acp-unix.sh" "$PACKAGE_ROOT/small-yuki-acp"
chmod +x "$PACKAGE_ROOT/small-yuki" "$PACKAGE_ROOT/small-yuki-mcp" "$PACKAGE_ROOT/small-yuki-acp"

if find "$PACKAGE_ROOT" -type f -name '*.gguf' -print -quit | grep -q .; then
  echo "A GGUF model must not be included in a release package." >&2
  exit 1
fi

echo "Packaged: $PACKAGE_ROOT"
