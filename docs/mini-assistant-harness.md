# Mini-assistant fast profile: fixture gate

Status: **PASS for isolated deterministic/public-wiring fixtures; live-model acceptance and installed deployment pending.**

The additive module is registered in both host DI containers, the `mini_assistant` MCP tool and explicit
`POST /api/mini-assistant` Control fast mode. Ordinary chat, scenario selection, extraction repair, icons
and history behavior are preserved. No first-party read capability or live MCP configuration is installed
by this change. This report does not establish live model quality, speed, or installed deployment.

## Contract

`MiniAssistantExecutor.ExecuteAsync(request, cancellationToken)` accepts only explicit `answer`, `summary`,
`extract`, or `approved_read` kinds. It performs at most one read adapter attempt and at most one model call.
There is no planner, critic, repair, retry, continuation, or parsing of model text into actions.

Default host budgets are 2,000 input characters, 4,000 argument characters, 4,000 usable tool-text characters,
2,000 output characters, 192 requested output tokens, and one total deadline of eight seconds. Options are
validated and bounded, rather than silently clamped. Character counts are UTF-16 code units. JSON escaping
and fixed instructions add overhead; these limits are not byte limits or transport-memory guarantees.

`extract` accepts only a JSON array of at most 16 objects with exactly `value` and `evidence` string keys.
Values are at most 256 characters; evidence is nonempty, at most 512 characters, and must appear literally
in the input. Duplicate/unknown keys, Markdown fences and invalid JSON return `invalid_output` without repair.
Literal evidence validation does not prove semantic extraction quality; that needs the live evaluation.

Read dispatch requires all of:

- Kind `approved_read`, explicit structured target/arguments, and caller `Approved=true`.
- An exact server/tool pair in a separately host-created `MiniAssistantReadCapabilities` registry.
- A supplied `IMiniAssistantReadExecutor` implementation which retains the existing global MCP policy,
  local executable restrictions, exact tool allowlist, and transport validation.

The registry is empty by default. MCP descriptions, read-only hints, model output, and user input cannot
grant capabilities. The new module does not itself alter or bypass the existing policy. The public `MiniAssistantService` wrapper applies existing summary/extract/MCP policy. Its approved adapter
uses the fingerprint-pinned manager seam; no default read capability is granted.

## Dispatch truth and cancellation

The trusted adapter returns `MiniAssistantReadOutcome.Dispatch`:

| Receipt | Host provenance |
| --- | --- |
| `NotDispatched` | `ToolAttempted=true`, `ActualCall=false`, zero confirmed calls. Suitable for known policy/discovery failures before tools/call. |
| `Confirmed` | `ActualCall=true`, one confirmed tools/call; completion/error still evaluated separately. |
| `Unknown` or adapter exception without receipt | `ActualCall=null`, zero **confirmed** calls; actual execution is not asserted absent. |

Entering a delegate is not evidence of tools/call. The module records attempted and confirmed boundaries
separately. Tool failures, unsupported content, unconfirmed dispatch, and truncation suppress synthesis.
Only normalized text content is used; resource links/media are never fetched or dereferenced.

One cancellation token and total deadline cover both read and model waits. Cancelled/late results never
start another stage or become usable output. Waiting is bounded even for an uncooperative fake dependency;
this does not prove that dependency or a real child process stopped. The production adapter still owns
transport cancellation and child cleanup. After a confirmed read, cancellation during synthesis preserves
the read receipt while returning no generated content. Error codes are fixed local values; raw exceptions,
prompts and tool replies are not logged by this module or written to Observer.

Generated prose remains untrusted. A fake model can emit an unsupported action claim, but cannot change
host-owned provenance, counters or targets, or cause another call. A public UI must render execution status
from the host receipt rather than infer it from prose. The fixture test documents this limitation; it does
not claim that a system prompt guarantees hallucination-free text. Live-model acceptance must separately
check unsupported action claims and meaningful answers.

## Fixture evidence

Executed on .NET SDK 10.0.102, VSTest/xUnit, net10.0, arm64:

```sh
dotnet test tests/SmallYuki.Mcp.Tests/SmallYuki.Mcp.Tests.csproj \
  --no-restore --filter 'FullyQualifiedName~MiniAssistant' \
  --logger 'trx;LogFileName=mini-assistant-fixtures.trx' \
  --results-directory /tmp/small-yuki-mini-assistant-results
```

Result: **52 passed, 0 failed, 0 skipped; VSTest reported 187 ms.** This duration is fixture execution time,
not a model latency SLA. TRX is at `/tmp/small-yuki-mini-assistant-results/mini-assistant-fixtures.trx`.
Existing unrelated nullable warning: `ApprovedMcpClientContractTests.cs:59` (CS8604). No new warnings observed.

Coverage includes zero-dispatch preflight; empty registry/case-sensitive capabilities; approval; input/args
limits/depth; one read plus one model; exact shared token; known discovery failure versus unknown exception;
error/truncation/media rejection; strict extraction including duplicate keys and invented evidence; one-shot
output/token bounds; input/tool/model injection isolation; cancellation before work, during read, after read,
and during synthesis; total deadline with a noncooperative fake; late result/fault handling; no error-body leak.

All fixtures are in-memory. No model, MCP child, HTTP server, BCS/Jira/Confluence connection, file side effect,
or persistent store was opened by the initial 52 in-memory tests. The ordinary test command compiles existing project references.

## Next gates, owned by the integration lead

1. Review the additive public wiring and prepare operator target configuration/grants separately.
2. The temporary stdio fixture now has independent start/tools-call receipts. Extend real-adapter fault coverage as needed: Prove policy/discovery denial,
   timeout-before/after-send truth, process cleanup, and exact 0/1 dispatch counts across the real adapter.
3. Run the fixed RU/EN corpus on the real local model, recording model/runtime identity, cold/warm p50/p95,
   queue/tool/generation timing, output quality and unsupported action claims. Do not substitute a raw llama
   HTTP benchmark for end-to-end acceptance or count a fake response as live model proof.

## Code-quality self-review

**PASS for the initial seven-file module; the public-wiring extension is reviewed separately below.** Responsibilities are separated into contracts,
immutable capabilities, fixed protocol/parser, executor, and test fixtures. Methods document bounds,
dispatch knowledge and cancellation limitations. Control flow is sequential with no retry loop; new code
does not alter existing runtime files or emit prompt/response telemetry. Whitespace checked in all seven
new files. Public wiring, process lifecycle and real model behavior remain outside this gate.


## Public wiring fixture gate

The public MCP tool receives `{request:{kind,input,approvedRead?}}`. The HTTP endpoint receives the request
itself as a JSON object. Both return the same `MiniAssistantResult` and run no planner or implicit history.
Control fast mode is explicit; ordinary mode remains the default. UI cancellation aborts its request without
claiming that an already-dispatched read did not run. Responses for a different chat/route are discarded.
Fast messages are not saved or replayed as normal conversation history.

HTTP requires loopback peer/Host plus exact browser Origin, JSON content type and a bounded 64 KiB body,
including requests without Content-Length. Extra envelope fields such as history are rejected. HTTP200
contains an operation receipt, not an unconditional success indicator. Existing routes are unchanged.

The operator file is selected only by `SMALL_YUKI_MINI_READ_CAPABILITIES_PATH` (absolute path):

```json
{"schemaVersion":"small-yuki/mini-read-capabilities-v1","grants":[{"serverId":"reviewed-id","toolName":"reviewed-read","targetFingerprint":"<64 lowercase hex characters>"}]}
```

An unset/missing file grants nothing. Limits:64 KiB,64 grants, exact keys/no duplicates, no wildcards,
no final symlink, and no group/other write permissions on Unix. There is no public grant-write endpoint.
Use `MiniAssistantTargetFingerprint.Compute(ApprovedMcpServer)` to generate the hash, rather than duplicating
its JSON escaping in another language. It covers id, absolute command, ordered arguments, explicit absolute
workingDirectory, sorted explicit environment values, sorted allowed names and runtimeProfile. Values are
hashed only. The manager checks the expected hash against the same validated snapshot used for Connect,
so a configuration change cannot redirect a pinned call. Executable bytes are NOT included: normal updates
or replacement at a trusted fixed path remain operator trust, not binary attestation.

The adapter treats the known Observer application `{error:...}` text envelope as failure even if MCP transport
returned success. Exceptions and ambiguous invalid-result errors are Unknown dispatch, never false certainty
of zero actual calls. No BCS/Jira/Confluence tool was promoted to read-only by name.

Executed public-wiring fixtures before capability-discovery extension: **72 .NET tests passed,0 failed,0 skipped** (includes original52), and
**7 Node event/DOM-fixture tests passed**. The .NET fixture includes a real temporary POSIX stdio read child
with independent launch/call receipts and a fake model. Wrong pin/config retarget proves no child launch
and zero calls; matching pin proves one call and one fake synthesis. No real service or model is used.
TRX: `/tmp/small-yuki-mini-assistant-results/mini-assistant-wiring.trx`.

```sh
node --test tests/mini-assistant-ui.test.cjs
```

HTTP tests call the typed handler with synthetic HttpContext; Node tests use a minimal event/DOM fixture.
These do not prove a full browser layout, installed endpoint deployment, native window behavior or model
quality. Existing unrelated CS8604 warning in ApprovedMcpClientContractTests.cs remains; no new warning is
accepted. Source ownership excludes the root-owned manager implementation and existing dirty UI/icon/history
changes. New code does not write raw prompts/replies to Observer.


## Read discovery and invocation

Call `mini_assistant_capabilities` with `{}` first. It returns `schemaVersion`, `budgets`, existing `policy`,
`eligibleReads:[{serverId,toolName}]` and a safe optional `error`. It never starts a child, lists remote tools,
calls a model, or exposes hashes/command/args/environment. Only enabled, allowlisted, granted pairs matching
current validated configuration are eligible. Missing/stale grants are omitted. Actual invocation rechecks
its target pin, so discovery is not a permission token or a promise that configuration stays unchanged.

For one short answer:

```json
{"request":{"kind":"answer","input":"Кратко объясни разницу между timeout и cancellation."}}
```

For an approved read, choose an eligible pair and supply its explicitly reviewed tool parameters:

```json
{"request":{"kind":"approved_read","input":"Кратко опиши полученные данные.","approvedRead":{"serverId":"<eligibleReads.serverId>","toolName":"<eligibleReads.toolName>","arguments":{},"approved":true}}}
```

These are MCP tool argument objects for `mini_assistant`; the HTTP endpoint accepts the inner request object.
The examples are not executed automatically and do not install grants. The compact Control read form accepts
explicit server/tool/JSON parameters; automatic dropdown discovery is deferred. The local model never chooses
a pair or grants approval. Configuration fingerprints do not validate endpoint or model-output semantics.


## Final public fixture result and source review

On service version0.3.0 the focused suite is **74 passed,0 failed,0 skipped**, including capability-discovery
positive/stale/unknown/policy/error/privacy cases. Node remains **7 passed**. Existing unrelated nullable
warning CS8604 remains in ApprovedMcpClientContractTests.cs:59; the new Unix test guard was corrected and
introduces no platform warning.

Code-quality self-review: **PASS** within the MiniAssistant code and narrow DI/route/composer edits. Contracts,
operator-file parsing, fingerprint computation, approved transport adaptation, policy/discovery, endpoint and
UI are separated. Error/cancellation/dispatch semantics were read against tests. No automatic tools, model
retry, raw Observer payloads, grants/config writes or unrelated cleanup were introduced.

Atlas working-tree baseline `520331e298f44e12934c5a8ea1385c84`, pre-edit plan
`717b4aeb7dac430d8dcd146ef39d8145`, after assessment `cf6b841eedb8476c9f8cfef5c6fbf42d`:
comparison is **REVIEW/partial**, with max120 scope, existing app.js findings and incomplete new C# method
coverage. It is advisory source evidence, not a semantic PASS or test result. Origin validation was then
clarified into named endpoint/authority checks with unchanged boundary semantics. The integration lead owns
the final shared map refresh, live model corpus, installed-app validation and single durable Outcome.


Final post-clarity working-tree assessment: `20ed5bc690b54c89b29595eea7bd69d4`; comparison remains
REVIEW/partial with the same baseline/plan. The final focused run again passed74 tests (0 failed/skipped),
and all7 Node fixtures passed. No further production changes are pending in this ownership scope.
