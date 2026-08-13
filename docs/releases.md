# Standalone releases

GitHub Releases contains reproducible, self-contained .NET archives for these
runtime identifiers:

- `win-x64` — `small-yuki-vX.Y.Z-win-x64.zip`;
- `linux-x64` — `small-yuki-vX.Y.Z-linux-x64.tar.gz`;
- `osx-arm64` — `small-yuki-vX.Y.Z-osx-arm64.zip` (Apple Silicon);
- `osx-x64` — `small-yuki-vX.Y.Z-osx-x64.zip` (Intel Mac).

Download the archive that matches the operating system and CPU architecture,
then verify it with the `SHA256SUMS.txt` asset in the same GitHub Release. The
Windows and Linux archives unpack to one `small-yuki/` directory. macOS
archives unpack to `Small Yuki.app`.

## What standalone means

The release includes the .NET runtime and the three Small Yuki hosts
(`Control`, `Mcp`, and `Acp`), so installing a .NET SDK is unnecessary. It
does **not** include a GGUF model or `llama-server`: the model is 2.8+ GB and
is intentionally outside source control and release archives. Get the model
from the source named in `models/model-manifest.json`, verify its SHA-256, and
provide a compatible local `llama-server` separately.

Place the model in the `models` subdirectory of the data location below, or
set `SMALL_YUKI_MODEL_PATH` to its absolute path. Set
`SMALL_YUKI_LLAMA_SERVER_BIN` to the executable if it is not on `PATH`. The UI
still starts without inference when either prerequisite is absent.

| Platform | UI entry point | Persistent data location |
| --- | --- | --- |
| Windows | `small-yuki.cmd` | `%LOCALAPPDATA%\\small-yuki` |
| Linux | `./small-yuki` | `${XDG_STATE_HOME:-$HOME/.local/state}/small-yuki` |
| macOS | `Small Yuki.app` | `~/Library/Application Support/small-yuki` |

For MCP and ACP use `small-yuki-mcp` / `small-yuki-acp` (or their Windows
`.cmd` counterparts) and provide `--workspace /absolute/path/to/workspace`.
The workspace must be an existing absolute directory. Data stays outside the
archive or `.app`, so replacing a release does not delete it.

The macOS archives are unsigned and not notarized. After verifying the
checksum and source, open the app using Finder's Control-click **Open** flow;
do not disable platform security globally.

## Maintainers

Push an immutable, stable version tag to create or update a release:

```bash
git tag v0.2.0
git push origin v0.2.0
```

Only tags matching `vX.Y.Z` run the release workflow. The workflow uses a
four-platform native build matrix, uploads release assets only after every
build succeeds, and attaches `SHA256SUMS.txt`. `workflow_dispatch` can safely
rerun an existing version tag for recovery; it does not publish arbitrary
commits from `master`.

If the release job cannot create a GitHub Release, enable **Workflow
permissions → Read and write permissions** in the repository Actions settings
for the `GITHUB_TOKEN` used by the workflow.
