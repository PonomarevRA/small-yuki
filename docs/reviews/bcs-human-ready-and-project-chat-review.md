# Review: BCS, human-ready status, project chat and iterative app builder

**Scope:** read-only architecture and critical review. Evidence was checked
against the current source, UI, scripts and existing tests on 2026-08-08. This
review does not claim that the configured corporate BCS gateway is reachable;
that requires an explicit user-approved diagnostic on the target Mac.

## Executive result

The BCS boundary is materially safer than a model-connected MCP client: normal
chat cannot invoke BCS, the UI exposes one fixed read-only search, and the
child process has an exact tool allowlist. The project is partly human-ready:
the security boundaries and the deterministic three-file app templates are
readable, but the product contract currently contradicts implementation in
three important areas.

1. Chat history is written as `orchestrated-task`, while the chat page reloads
   only `chat`. The persistent JSONL remains on disk, but a restart makes the
   conversation appear empty.
2. The default chat has a hard five-pass, 260-token-per-pass pipeline. It is
   neither streamed nor marked as incomplete when `llama-server` ends due to
   its token limit. This is the likely source of visibly cut-off messages.
3. The current app builder is deliberately deterministic and has no model
   iterations, project record, file preview, project chat or browser link.
   It cannot yet satisfy a promise of an independently evolving application.

The required direction is not arbitrary autonomous coding. It is a bounded
**plan → review → apply → project chat → new reviewed revision** lifecycle,
where the model can improve a strict `SimpleAppSpec`, but never owns paths,
filesystem writes, commands, dependencies or approval.

## BCS MCP review

### Verified execution path

```mermaid
flowchart LR
  C["Normal POST /api/chat"] --> O["TaskOrchestrationService"]
  O --> L["Loopback llama-server"]
  Q["Explicit BCS form"] --> B["BcsSearchService"]
  B --> P["McpClientEnabled policy"]
  P --> A["Exact allowlist"]
  A --> S["bcs-mcp-gateway / confluence.search_saved_chunks"]
```

`POST /api/chat` has no `ApprovedMcpClientManager` or `BcsSearchService`
dependency. It therefore cannot honestly claim that BCS was queried. The only
Control endpoint that can call BCS is
`POST /api/mcp-client/bcs/search`; it requires `approved:true`, fixes the
server and tool, and returns server/tool/provenance.

`ApprovedMcpClientManager` provides useful protections: a configured command
must be an existing absolute local file, tools are exact non-wildcard names,
stdio does not inherit the full parent environment, calls time out in at most
120 seconds, and the result has a 100,000-character cap.

### Trust and remaining risks

BCS is not a no-network capability. The special `bcs-runtime` profile passes
`HOME`, `USER` and `PATH` to the trusted wrapper. That is intentionally enough
for a wrapper such as `mcp-compose.sh` to access its own `.env`, Keychain and
Docker/corporate network. It must consequently stay an administrator-selected
high-trust local executable, never an inferred server from a prompt or a
generic "connect MCP" preset.

| Priority | Finding | Evidence | Required outcome |
| --- | --- | --- | --- |
| P0 | No invocation audit or request identity exists for BCS. | `BcsSearchService` returns a result only; `InteractionHistoryStore` is not used. | Persist metadata only: invocation id, time, server/tool, allowlist revision, argument/result hashes, outcome and truncation. Do not store BCS body, `.env`, stderr or credentials in chat history. |
| P0 | The result is sent raw to a `pre` element and `isTruncated` is not displayed. | `BcsSearchResult` includes `IsTruncated`; `renderBcsResult` does not render it. | Show a visible **partial result** status and a safe length/preview; give the user an explicit "copy raw result" control only if policy permits. |
| P1 | Diagnostics start every configured MCP server because `ListToolsAsync` iterates all servers. | `DiagnoseAsync` calls manager-wide `ListToolsAsync`. | Add `ListToolsForServerAsync(bcs-mcp-gateway)` or pass a server id, so BCS diagnostics never start unrelated trusted children. |
| P1 | BCS result has no structured error code or catalog revision. | Generic 502 is returned by Control. | Return stable codes (`policy_disabled`, `not_configured`, `allowlist_denied`, `catalog_unavailable`, `timeout`, `tool_error`) and catalog timestamp/revision. |
| P1 | Existing `call_approved_mcp_tool` remains broad for external MCP clients. | `YukiMcpTools` exposes generic call with approval. | Keep it external-client-only, document that it is not callable by role orchestration, and add tests showing a BCS result cannot trigger a second call. |

### BCS acceptance

1. A normal chat mentioning BCS starts no child process and returns
   `externalMcp: not-requested` in its execution metadata.
2. A disabled `McpClientEnabled`, missing gateway, missing allowlist or
   `approved:false` returns its stable error before a child process starts.
3. Diagnostics starts only `bcs-mcp-gateway`; the advertised tool must be the
   exact `confluence.search_saved_chunks` from the current configuration.
4. One confirmed search performs exactly one MCP call; timeout, tool error and
   truncation retain server/tool/provenance and contain no secret-bearing
   stderr in UI, history or audit.
5. A response from BCS is untrusted reference data. If later summarized, it is
   quoted as data to the model and cannot select another tool, path or write.

## Human-ready review

### What is already clear

- `CODE_SUMMARY.md`, XML summaries and the source folders describe most
  security and runtime boundaries well.
- Persistent state is intentionally outside the macOS bundle:
  `~/Library/Application Support/small-yuki/`. The install/update scripts do
  not delete it.
- The workspace writer has valuable path, symlink, VCS and `.env*` guards.
- The UI explains that BCS is a trusted network-capable child and separates it
  from ordinary chat.

Build checks completed in this review: `SmallYuki.Mcp` and
`SmallYuki.Control` build without warnings, and `node --check` succeeds.
The test host cannot bind its internal localhost socket in the restricted
review sandbox, so a full `dotnet test` result must be collected in the normal
developer environment/CI.

### P0 product inconsistencies

| Priority | Observed behavior | Why it is confusing | Acceptance for the correction |
| --- | --- | --- | --- |
| P0 | `TaskOrchestrationService` appends operation `orchestrated-task`; `renderChat` filters only `chat`. | Data survives but is invisible after reload/restart, so it looks lost. | Introduce one enum such as `ConversationTurn`; save `conversationId`, input, answer, status, language and timestamp atomically. Chat reload selects the same enum. A restart test must show the prior turns. |
| P0 | UI accepts 24,000 input characters; Control rejects more than 4,000. | The client permits text the server refuses. | One shared maximum and an in-place counter/error before submission. |
| P0 | Five serial phases use 260 tokens each; response parsing discards `finish_reason`. | Users see a cut-off answer without a truthful status, and short questions pay five model calls. | Parse and expose completion reason. Mark `incomplete` rather than silently presenting partial text. Router chooses one pass for a simple chat and the Scout pipeline only for a bounded code task. |
| P0 | History trims saved output to 8,000 chars with an ellipsis, but has no `truncated` field or full-artifact pointer. | The history cannot distinguish intentional concise output from data loss. | Persist `isTruncated`, original character count and a bounded artifact reference or state clearly that long content is intentionally unavailable. |
| P1 | Prompts say summaries are Russian; Critic switches to Russian only when input contains Cyrillic. | The requested language is not a stable contract. | Detect request language once, validate it against a small supported set, pass `responseLanguage` to every phase and use it in empty/error/stream states. Default to the request language; user can override explicitly. |

## Proposed contract: iterative simple-app builder

The first version must preserve the current safety boundary and restrict the
model to a data specification. Its supported scope: static HTML/CSS/JS,
maximum three views, local browser storage, no packages, backend, login,
payments, database, external API, shell or test execution.

### State and ownership

```mermaid
stateDiagram-v2
  [*] --> Draft
  Draft --> Planned: model spec + deterministic validation
  Planned --> Approved: user reviews files/diff
  Approved --> Applied: guarded workspace writer
  Applied --> RevisionPlanned: project-chat request
  RevisionPlanned --> Approved
  Draft --> Rejected
  Planned --> Expired
  Approved --> Conflict: workspace fingerprint changed
  Conflict --> Draft
```

Each app has a durable `ProjectRecord` outside the bundle:

```text
projectId, displayName, workspaceRelativeRoot, templateId/version,
conversationId, status, createdAt, updatedAt, lastAppliedRevision,
workspaceFingerprint, previewManifestHash, openUrl
```

Each revision is immutable and contains `revisionId`, parent revision,
`SimpleAppSpec`, model/validator outcome, file manifest with old/new hashes,
preview text/diff, limits, language, approval status and audit id. Full source
remains in the workspace, not duplicate history. Sensitive values are rejected
before storage.

### Multi-iteration flow

1. **Clarify/route.** Deterministic router accepts a small supported request or
   returns a concrete escalation reason. It chooses a request language.
2. **Model spec (optional).** A local model produces strict JSON only:
   template enum, title, navigation labels, fields, local state and short copy.
   It cannot output files, paths, commands, dependencies or tool calls.
3. **Validate and render.** Template registry owns the folder tree and methods.
   Validate schema, text limits, UI complexity, escaping and policy; render
   deterministic files; build diff and workspace fingerprint.
4. **Progress events.** Server emits named milestones, not hidden reasoning:
   `received`, `scoping`, `specifying`, `validating`, `rendering`,
   `preview_ready`, `waiting_for_approval`, `applying`, `complete` or `failed`.
   Each event has a turn/revision id, percentage or indeterminate state and a
   human-readable summary. This is an honest thinking *emulation*; do not
   stream private chain-of-thought or invent model work not performed.
5. **Apply once.** The user reviews full files/diff and confirms one revision.
   Revalidate all hashes before the first write. If anything changed, create no
   writes and return `workspace_conflict`.
6. **Project chat.** "Open project chat" sends the project record, selected
   revision, current tree and explicitly selected, bounded file snippets. The
   chat may create a *new revision plan* only. It never writes automatically.
7. **Open in browser.** `openUrl` is a local `file:` URL only after apply, or
   an explicitly started loopback preview process in a later feature. The
   current builder must not claim a live preview server because it starts no
   process.

### API sketch

```text
POST /api/projects/propose             -> { projectId, revisionId, events[] }
GET  /api/projects/{id}                -> ProjectRecord + revision summaries
GET  /api/projects/{id}/revisions/{id} -> full preview/diff (bounded)
POST /api/projects/{id}/revisions/{id}/approve -> approved revision only
POST /api/projects/{id}/revisions/{id}/apply   -> requires approved:true
POST /api/projects/{id}/chat           -> a new revision proposal, never write
GET  /api/projects/{id}/events         -> SSE/progress polling for this project
```

Use a durable project/revision store for metadata and conversations. An
in-memory 15-minute proposal alone is insufficient: restarting the app must
show the project, prior approved/applied revisions and a safe "recreate
preview" state. Pending approvals may expire; applied revision history must
remain.

## UI and project-chat acceptance

1. The project list opens a project, shows applied revision, workspace-relative
   path, files, known limits and a link to view the generated local page.
2. A project chat has its own `conversationId`; entering it never merges with
   global chat or BCS result history. It carries a compact selected context,
   not the entire workspace.
3. Every generation displays progress milestones and cancel/retry controls.
   On `finish_reason=length` the final card visibly says **incomplete**, never
   looks complete.
4. The initial task, all UI messages and generated copy respond in the
   detected request language. Existing Russian-only template text is localized
   by a trusted catalog, not free model output.
5. "Edit" produces a new immutable revision and a full diff. It cannot change
   `workspaceRelativeRoot`, template security limits or allowed operations.
6. After app restart, history and project list reload from the persistent data
   root. A disabled history policy affects future optional conversation content
   only; it must not delete project metadata/audit records.
7. A browser link uses a canonical local path inside the configured workspace;
   traversal, symlink and unapproved network URLs are rejected.

## Roles and delivery order

The requested roles are covered by the existing role map: architect,
orchestrator, developer, QA, UI-designer and critic. **Scout** and
**context-curator** are already useful additions. For this feature, add two
explicit responsibilities rather than broad new agents:

| Added responsibility | Owner | Purpose |
| --- | --- | --- |
| Safety/policy reviewer | architect + critic | Validates project/revision state transitions, BCS provenance and file-write boundaries. |
| Localization reviewer | UI-designer + QA | Owns language detection, catalog coverage, incomplete/error wording and accessibility of progress. |

Recommended P0 delivery sequence:

1. Fix the conversation history contract and input/output truncation metadata;
   add restart and `finish_reason=length` tests.
2. Add explicit progress events/polling and the cheap-task router; do not add
   fake hidden-thought output.
3. Introduce persistent project/revision metadata and project-scoped chat
   before allowing iterative edits.
4. Add strict `SimpleAppSpec` validation and optional model spec generation;
   retain deterministic template rendering and preview-before-write.
5. Close BCS audit/status gaps and run the explicit gateway diagnostic in the
   user environment, then complete security, UI and persistence regression.

## Source anchors

- `src/SmallYuki.Control/Program.cs`
- `src/SmallYuki.Control/wwwroot/assets/app.js`
- `src/SmallYuki.Mcp/Application/BcsSearchService.cs`
- `src/SmallYuki.Mcp/Runtime/ApprovedMcpClientManager.cs`
- `src/SmallYuki.Mcp/Application/TaskOrchestrationService.cs`
- `src/SmallYuki.Mcp/Application/SimpleAppBuilder.cs`
- `src/SmallYuki.Mcp/History/InteractionHistoryStore.cs`
- `scripts/macos-app-launcher.sh`
