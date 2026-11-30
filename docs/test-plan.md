# QA test plan

## Scope

The plan covers the standalone macOS application, the local `llama-server`, MCP safety boundaries, queueing, and persisted data. No test uses an external network endpoint.

| Area | Automated check | Manual smoke check | Expected result |
| --- | --- | --- | --- |
| Build and unit tests | `dotnet test SmallYuki.slnx --no-restore` | — | All tests pass. |
| Model reachability | — | `curl http://127.0.0.1:8081/v1/models` | Only the local model is reported. |
| Inference | — | `scripts/benchmark-local-runtime.sh` | HTTP 200 and a non-empty local completion. |
| Request queue | `Model_requests_wait_in_a_bounded_fifo_queue` and `Background_queue_returns_a_completed_task_by_id` | Submit two summaries through MCP | Only one request is active; IDs complete in order. |
| Queue overflow | `Model_request_queue_rejects_when_waiting_limit_is_reached` | Submit more requests than `SMALL_YUKI_QUEUE_LIMIT` | A clear local “queue full” error, without an additional model request. |
| File boundary | `Local_file_reader_rejects_paths_outside_workspace` and `Local_file_reader_rejects_symbolic_links` | Read a small UTF-8 file under the configured workspace | Relative UTF-8 file works; `..`, absolute paths, symlinks, binary files and files over 100 KB fail. |
| Policy boundary | — | Disable “Read local files” in UI and call `read_local_file` | The action is refused. |
| Persistence | `Interaction_history_is_read_back_from_persistent_storage` | Restart the `.app`, open History | `~/Library/Application Support/small-yuki/` history and LanceDB remain intact. |
| Update safety | — | Run `scripts/update-macos-app.sh` and reopen UI | Bundle changes; data folder is not replaced. |
| UI navigation | — | Visit Chat, History, About and use Back | Browser history returns to the preceding local page; page content is restored. |

## Commands

```bash
cd /Users/romanponomarev/Documents/Codex/2026-08-08/rfr/work/small-yuki
dotnet test SmallYuki.slnx --no-restore
scripts/benchmark-local-runtime.sh
```

For a clean persistence test, make a copy of `~/Library/Application Support/small-yuki/` first. Do not delete the live data directory as part of routine testing.

## Known test boundary

`llama-server` is a native model runtime. Unit tests use a local HTTP stub so that queue, file-boundary and history tests remain fast and deterministic. The benchmark script is the opt-in integration smoke test against the real locally running model.

## Docker live checks for SVG icons

`scripts/run-live-icon-e2e.sh` runs three opt-in end-to-end checks against an isolated `llama-server` Docker container. It mounts the existing standalone GGUF file read-only from `~/Library/Application Support/small-yuki/models/`; neither the script nor the tests download or copy a model. The container is labelled, created with `--rm`, and forcibly removed by the script trap even after a failed test.

The llama.cpp server image is intentionally not pulled by a test run. Bootstrap it once, then run the checks:

```bash
docker pull ghcr.io/ggml-org/llama.cpp:server
scripts/run-live-icon-e2e.sh
```

The checks assert only that generic icon requests produce the requested number of safe, renderable SVG data URIs. They contain no object-specific icon rules and do not use the standalone app's history or data directory.
