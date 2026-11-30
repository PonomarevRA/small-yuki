# Small Yuki producer-neutral observability

This self-contained project has no sibling source/runtime references, consumer URL,
registration, model call, transcript access or installer dependency. It adapts the
existing AgMemory JSONL segment/mutex/atomic-manifest engines; `SOURCE.json` records
upstream paths and SHA256. Namespaces/application IDs are changed, installer path
resolution removed, and fixed allowlisted producers replace arbitrary logging.
The bounded publication gate adds locally known unreported drops to durable health.

## Storage and operator settings

All Control, ACP and stdio MCP hosts resolve the same per-user root independently of
workspace, `SMALL_YUKI_DATA_PATH` or project ID:

- Default: `Environment.SpecialFolder.ApplicationData/SmallYuki/observability`.
- `SMALL_YUKI_OBSERVABILITY_DIR`: explicit absolute directory, maximum 4096 chars,
  not the filesystem root. No configuration path or content is returned in HTTP.
- `SMALL_YUKI_OBSERVABILITY_ENABLED=false`: disables durable observations; default
  true. Existing `SMALL_YUKI_PRIVATE_METRICS_ENABLED` and its 128-entry process-local
  health remain independently opt-in and unchanged.
- `SMALL_YUKI_ACTIVITY_MAX_BYTES`: default 50,000,000; accepted 65,536..500,000,000.
- `SMALL_YUKI_TECHNICAL_MAX_BYTES`: default 100,000,000; accepted 131,072..100,000,000.
- `SMALL_YUKI_CONTROL_PORT`: Control only; default 8090, canonical 0..65535. Zero
  requests an OS-selected port; ordinary Kestrel startup reports its actual origin.
  Host is always `127.0.0.1`; neither browser input nor a URL selects the listener.

Malformed flags, overflow/invalid quotas or unavailable directories disable the
optional sink with fixed `configuration_unavailable`; normal application work is
preserved. GET journal routes return a fixed unavailable envelope rather than fake
empty success. No bad setting/path/exception text is journaled. Settings activate on
process startup; restart all producers when changing the shared quota. An older
already-initialized process with incompatible settings fails observations closed
rather than silently changing the new global quota on its first operation.

Each process owns at most 1024 queued items / 1MiB conservative reserved bytes per
stream, uses nonblocking TryWrite and batch serialization/fsync on a worker. Activity
batches are <=64KiB / 250ms; technical uses the same limits with a 16KiB event budget.
No worker polls or flushes while idle. Existing symlink components are normalized (including macOS /tmp and /var aliases).
Mutex identities additionally use Unicode NFC and conservative macOS/Windows case
folding: distinct paths on a case-sensitive volume can serialize unnecessarily, but
their data directories are never merged. Unresolvable/dangling aliases fail closed.
A canonical-path-derived named mutex serializes append,
retention, recovery and read windows across processes. Global sequence assignment and
committed segment metadata are persisted atomically, with fsync before publication.
The quota is shared per directory, not multiplied by process count; each process
still has its own bounded in-memory queues. Process exit/crash before drain may lose
uncommitted queued samples. Shutdown drains both streams concurrently with bounded
2-second deadlines; it does not promise lossless logging or crash-atomic paired events.

## Actual coverage and privacy

Control/MCP/ACP composition roots share the same journal owner and bounded disposal.
Paired `started`/`finished` activity comes from real Begin/Complete boundaries:

- `ModelRequest` in `LlamaServerClient.CompleteCoreAsync`.
- `TaskOrchestration` in `MeasureOrchestrationAsync`.
- `OutboundMcp` only after the server/tool has passed policy, local allowlist and
  advertised-tool checks; connection/listing failures before that boundary are not
  represented as an executed tool call.

The process-random session and per-operation random IDs correlate only producer
metadata. They are not chat/task identities or authenticated agents. No durable chat,
wellbeing/history ID, prompt, response, source file, path, MCP argument/result,
exception message/stack or arbitrary ILogger payload enters these journals. Request
and response summaries are fixed phrases; only bounded safe already-allowlisted
server/tool names are included for outbound calls. Query mode is always `omitted`.
Outcome is succeeded/cancelled/rejected/failed, with explicit unknown if a lease is
abandoned. Durations use a monotonic clock. Each completed operation emits one fixed
technical INFO/WARN/ERROR diagnostic; it does not export application-wide log coverage.
No events are fabricated for MCP tools that never enter these three boundaries.

## Generic read HTTP

Control maps these read-only versioned interfaces, regardless of model availability:

- `/api/agent-activity/v1/status`, `/api/agent-activity/v1/events`.
- `/api/technical-logs/v1/status`, `/api/technical-logs/v1/events`.
- `/api/diagnostics/v1/metrics`.

Every envelope/event has application `small-yuki`. Schemas are `agent-activity/v1`,
`agent-activity-http/v1`, `technical-log/v1`, `technical-logs-http/v1` and
`service-diagnostics/v1`. Loopback peer/Host and optional exact same Origin are
required; cross-site browser reads are denied. No arbitrary directory/scope selector
or mutation endpoint exists. Common cursor semantics: canonical decimal Int64 strings,
paired epoch+exclusive after/before; ascending event pages; captured highWatermark;
finished forward pages advance nextCursor to that head. Stale windows return409 with
resetCursor; malformed/repeated/unknown query parameters400; forbidden403;
unavailable503. Events cap100 and whole UTF8 envelope262144 bytes. Tail trimming
preserves a contiguous traversal page without skipping omitted matching events.
Technical events cap16384 bytes. Cross-process queue gauges remain explicit null;
durable drops plus known current-process unreported loss are reported without claiming
visibility of other processes' not-yet-committed queues.

Diagnostics reports **Control's PID/RSS/peak/monotonic uptime only**. It does not claim
to aggregate all MCP, model/llama, native or WebKit memory. Shared journal bytes are
bounded/cached for5 seconds. dataBytes is null and measurement journals-only; model,
workspace, history and memory databases are not recursively scanned. GET polling
neither generates model requests nor appends to either journal.

## Isolated validation

`tests/SmallYuki.Mcp.Tests/ObservabilityTests.cs` uses temp journals, mocked HTTP model
completion, two separate synthetic OS writer processes and an ephemeral loopback
minimal HTTP host. `tools/SmallYuki.Observability.Probe` is only a bounded synthetic
writer for that test; it does not start a model or configured outgoing MCP server.
Its explicit directory and1..20 operations make it suitable for controlled test
fixtures, not for live load. Existing telemetry/MCP safety tests remain separate.

`.gitignore` uses `/runtime/` for generated top-level standalone artifacts. A former
unanchored `runtime/` also hid real `src/SmallYuki.Mcp/Runtime` and Control Runtime
sources on case-insensitive macOS. Those existing source files are now visible to
version control and must be included in source archives; generated runtime/data
must remain excluded. No automatic staging, commit or installed-app change occurs.
