# Small Yuki: UX/UI, architecture and harness review

Reviewed 2026-10-30. These are source changes and isolated runtime checks; the installed application is not replaced.

## Scope and evidence

The global pass inventories 199 authored C#/JavaScript/TypeScript files, 24590 lines before changes. Atlas temporary checkout snapshot `a5939dcdd81a4628bd50e9e45b5d6e25` processed 319 source files with no analysis errors. Lexical triage produced 52 candidates across 26 files; candidates were checked against their owning contracts rather than counted as defects. `.Result` DTO fields, nonblocking `Wait(0)`, bounded manifests and host-owned background tasks are not synchronous-wait defects.

Focused source/flow review covers Control routing and UI, MCP/ACP adapters, model admission, orchestration/context, project ownership, journals, file readers/writers, site previews, extension loading, model setup and observability. This is a global inventory plus a risk-focused review, not a claim that every execution path is proven correct.

ag-design was queried live: application 0.39.2, catalog revision `b5d679fe13d4e1d0b9e549be2b00123939c1c773e25d02303be0f08524350585`, requirements policy `ag-component-requirements-v1`, hash `74f80e89df28aa05d01b0d8e12e4ce65ae117fb415f0cdfb052fe982d70277ec`. The review applies forms, navigation, feedback, human-first semantics, performance and web-security chapters. Existing native HTML controls and the host violet palette remain; no reusable component package was introduced or claimed qualified.

## Architecture

```mermaid
flowchart LR
  UI[Control browser UI] --> Boundary[Loopback Host / Origin boundary]
  Boundary --> Chats[Chat owner and per-chat sequencing]
  Chats --> Context[Own-chat history and project source budget]
  Chats --> Worker[Bounded background runs]
  Context --> Runtime[Orchestration / scenarios]
  Worker --> Runtime
  Incoming[Incoming MCP / ACP stdio] --> Tools[Policy-protected tool services]
  Tools --> Runtime
  Runtime --> Admission[In-process model admission]
  Admission --> Model[Configured local model HTTP]
  Runtime --> Outbound[Approved outgoing MCP client]
  Outbound --> Services[Independent Atlas / tasks / design services]
  Context --> History[Append-only interaction journal]
  Tools --> Files[Bounded readers / protected writer]
```

Control and ACP reference the core MCP project; core references Observability. Three Atlas architecture-engine rules check literal project references: no core→Control/ACP dependency, no Observability→hosts dependency and no project-reference cycles. Both source revisions pass. This does not prove complete runtime coupling or absence of method-level cycles; unresolved/dynamic graph edges remain unknown.

The implementation preserves one model admission gate per host process, exact MCP tool allowlists/grants, immutable project/chat ownership, explicit one-time site approval and cross-process journal write coordination. It adds focused journal-tail, browser-draft and HTTP-boundary modules instead of a global event bus or a second execution framework.

## Findings and corrections

| ID | Finding | Correction and acceptance evidence |
| --- | --- | --- |
| H1 | Every recent/chat query materialized the entire common journal. | Backwards block reading (256 KiB windows, one window for journals up to 1 MiB) stops at requested matching rows; direct UTF-8 JSON avoids duplicate archive strings. Tests cover long Unicode rows across blocks, BOM/CRLF, malformed/unfinished rows, legacy scope, cancellation and another writer's replacement. |
| H2 | Context estimates re-read history and project source while typing. | Exact selected history carries its character aggregate. Draft estimates reserve the maximum source envelope without opening source files; actual sends still build current evidence. Superseded browser estimates are aborted. |
| H3 | A last chat-lane release could race a new reference and detach a live gate. | Reference acquisition/removal share one lock; leases dispose once. Contended 2000-turn test verifies no overlap. |
| H4 | Cancellation could race admission between the waiter flag check and removal, stranding the model slot. | Cancellation/removal/transfer are resolved under the same admission lock. Repeated cancellation/release races leave the slot usable. |
| H5 | General Control endpoints lacked one shared Host/Origin boundary. | Early middleware rejects non-loopback peers, rebinding hosts/ports and foreign browser origins for reads and writes. Local tools without Origin remain supported. Actual positive/negative API fixtures verify effects. |
| H6 | Site preview checked only the final link and read text/hash separately; existing target size was unbounded. | Preview reuses all-ancestor writer validation and captures one bounded byte image for text and hash. Symlink-parent denial, UTF-16 BOM/hash and oversize tests pass. Current-target hashing streams bytes; local source reads cannot exceed the captured size on growth. |
| U1 | Switching projects discarded an unsent composer draft. | A separate module keeps the last 20 chat drafts in tab memory, isolated by stable identity. Reload clears them; the UI explains this. Actual browser and source tests verify recovery. |
| U2 | 200% text overflowed the narrow layout. | Header/control wrapping, flexible rows, one-column settings, visible focus and explicit input borders. Browser checks 1280px, 390px and 200% root text; no horizontal overflow in the checked scenes. |
| U3 | Existing projects competed with an always-open attach form; settings could discard edits. | Explicit attach/settings actions, project search/archive filter, distinct app refresh, current-project cue, persistent status outside busy content and dirty-form recovery. Native keyboard open/close and cancel are checked. |
| U4 | An identical catalog refresh recreated all cards and lost focused actions. | Revalidated identical metadata preserves the DOM. At 100 projects list mutations change from 101 to 0 and focus is retained; two-frame settling time is unchanged within the observed measurement. |
| U5 | Composer accepted 24000 characters although normal API accepts 4000; blanket local-only copy ignored configured external tools. | Native input limit/help matches the API, and product copy describes the permission boundary without an unsupported data-flow promise. |

## Performance protocol

`tools/SmallYuki.HarnessBench` runs release builds against owned synthetic 50/5000-row journals, 2000 Unicode output characters per row, one selected chat every five rows, two warmups and twelve measured operations. It reports elapsed p50/p95 and managed allocation per operation. The same benchmark source is used for both revisions. This excludes inference, network, cold-disk behavior and native RSS. Sparse chats can still scan the complete journal; memory is proportional to selected records and the largest row, not an unconditional constant-time index.

`tests/integration/harness-browser-bench.cjs` uses actual headless Chromium and a fixed 100-project catalog. It records child-list mutations, focused-action retention and two-frame layout settling. It is not field INP, FPS, native WebView memory or a user study.

The actual Control API fixture measures twenty draft estimates after two warmups against the same 752-entry project folder, with zero model calls. Synthetic data and temporary roots are cleaned by their owning harnesses. The iteration report retains exact source hashes, environment, raw samples, comparison tables and screenshots.

## Validation and qualification

The full source suite passes 632 tests with 23 opt-in skips. A separate local Qwen3.5 4B run passes 26 project/journal tests and returns 137/246 from distinct README fixtures. UI source regression passes 26 tests. Actual Control/browser checks preserve a 60004-character answer after restart, reject cross-origin/rebinding requests, preserve project scope/drafts and test dirty forms, keyboard paths and 200% text. All solution projects, including ACP, build without warnings/errors.

ag-design v2 evaluation remains **needs-evidence**: only explicitly observed requirements receive credit. The reported after score/coverage is not a certification or a comparable usability improvement percentage. Checked opaque text pairs meet WCAG AA; APCA remains advisory, with small muted text needing consideration. Border luminance ratio is checked separately. Manual AT, native macOS artifact, other OSes, dark appearance, real-user task success and production load are unqualified.

Quality gate is an explicit self-review, not an independent critic. Exact result generations are handed to ag-tasks reviews; no producer impersonation or automatic approval is used. Cross-process model coordination, persistent background-run recovery and ACP's experimental capabilities remain their existing explicit product limits. Reusing a fresh MCP process per call remains a lifecycle/isolation tradeoff, not an unmeasured connection-pooling claim.
