#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TEST_ROOT="$(mktemp -d "${TMPDIR:-/tmp}/yuki-native-test.XXXXXX")"
RESULT_ROOT="${SMALL_YUKI_NATIVE_TEST_RESULTS:-$TEST_ROOT/results}"
FIXTURE_APP="$TEST_ROOT/Small Yuki Fixture.app"
# Fixtures own their children and use isolated data/defaults. Keep results when no explicit output was selected.
cleanup() { if [[ -n "${SMALL_YUKI_NATIVE_TEST_RESULTS:-}" ]]; then rm -rf "$TEST_ROOT"; fi; }
trap cleanup EXIT
mkdir -p "$RESULT_ROOT"
if [[ -n "${1:-}" ]]; then cp -R "$1" "$FIXTURE_APP"; else "$PROJECT_ROOT/scripts/build-macos-app.sh" "$FIXTURE_APP"; fi
SWIFT_ARGS=(-module-cache-path "${SMALL_YUKI_SWIFT_MODULE_CACHE:-${TMPDIR:-/tmp}/small-yuki-swift-cache}" -swift-version 5 -warnings-as-errors)
xcrun swiftc "${SWIFT_ARGS[@]}" -framework AppKit -framework WebKit \
  "$PROJECT_ROOT/desktop/macos/DesktopRuntime.swift" "$PROJECT_ROOT/desktop/macos/WindowModes.swift" \
  "$PROJECT_ROOT/desktop/macos/DesktopShell.swift" "$PROJECT_ROOT/tests/native/NativeShellTests.swift" \
  -o "$FIXTURE_APP/Contents/MacOS/small-yuki"
codesign --force --deep --sign - "$FIXTURE_APP"
SMALL_YUKI_HOME="$TEST_ROOT/data" SMALL_YUKI_AUTO_DOWNLOAD_MODEL=0 SMALL_YUKI_LLAMA_BASE_URL=http://127.0.0.1:1/v1/ \
  SMALL_YUKI_MODEL_PATH="$TEST_ROOT/missing.gguf" "$FIXTURE_APP/Contents/MacOS/small-yuki" "$RESULT_ROOT"
# The native test writes its verdict before its bounded graceful Quit completes.
python3 -c 'import json,sys; r=json.load(open(sys.argv[1])); print(r); sys.exit(0 if r["passed"] else 1)' "$RESULT_ROOT/native.json"
xcrun swiftc "${SWIFT_ARGS[@]}" "$PROJECT_ROOT/desktop/macos/DesktopRuntime.swift" \
  "$PROJECT_ROOT/tests/native/RuntimeLifecycleTests.swift" -o "$TEST_ROOT/lifecycle-tests"
"$TEST_ROOT/lifecycle-tests" "$TEST_ROOT/lifecycle"
cp "$TEST_ROOT/lifecycle/lifecycle.json" "$RESULT_ROOT/lifecycle.json"
printf 'Native own-window and owned-process results: %s\n' "$RESULT_ROOT"
