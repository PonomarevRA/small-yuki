# Windows install and update

Small Yuki for Windows ships as a self-contained folder inside
`small-yuki-vX.Y.Z-win-x64.zip` from GitHub Releases.

## Install

1. Download and verify the release archive and `SHA256SUMS.txt`.
2. Unpack the archive.
3. Either run the unpacked folder directly, or install it locally:

```powershell
./scripts/release/package-windows.ps1 -Rid win-x64 -Version v0.2.0 -OutputDirectory $env:TEMP\small-yuki-build
./scripts/install-windows.ps1 -SourceDirectory (Join-Path $env:TEMP 'small-yuki-build\small-yuki')
```

Default install location: `%LOCALAPPDATA%\Programs\small-yuki`.

Start the app with `small-yuki.cmd`.

## First run

If `SMALL_YUKI_MODEL_PATH` is not set explicitly and the GGUF file is missing,
Control downloads the model named in `models/model-manifest.json`, verifies
SHA-256, starts `llama-server`, and enables chat automatically.

The chat screen shows download progress and a message that conversation will
be available after the model is ready.

Persistent data lives in `%LOCALAPPDATA%\small-yuki`.

## Update

```powershell
./scripts/update-windows.ps1 -SourceDirectory (Join-Path $env:TEMP 'small-yuki-build\small-yuki')
```

Data in `%LOCALAPPDATA%\small-yuki` is preserved.
