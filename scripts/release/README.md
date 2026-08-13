# Small Yuki standalone release

This archive contains self-contained .NET applications for the selected
platform. A separate .NET SDK is not required.

The local model and its runtime are deliberately not included:

1. Download the GGUF named in `models/model-manifest.json` and verify its
   SHA-256.
2. Put it in the platform data directory's `models/` folder, or set
   `SMALL_YUKI_MODEL_PATH` to its absolute path.
3. Install a compatible local `llama-server` and make it available through
   `SMALL_YUKI_LLAMA_SERVER_BIN` or `PATH`.

Launch the UI with `small-yuki` (`small-yuki.cmd` on Windows). The MCP and
ACP stdio entry points are `small-yuki-mcp` / `small-yuki-acp` and their
`.cmd` equivalents. Pass an existing absolute workspace with
`--workspace /absolute/path/to/workspace` when configuring MCP or ACP.

Persistent data is outside the archive: `%LOCALAPPDATA%\\small-yuki` on
Windows, `${XDG_STATE_HOME:-$HOME/.local/state}/small-yuki` on Linux, and
`~/Library/Application Support/small-yuki` on macOS. Replacing an archive or
app bundle does not delete it.
