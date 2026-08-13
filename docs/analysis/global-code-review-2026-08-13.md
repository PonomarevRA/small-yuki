# Global code review: human-ready feature structure

## Scope and evidence

This review covers `SmallYuki.Mcp`, `SmallYuki.Control` and `SmallYuki.Acp` after the local extension migration. It preserves public MCP tool names, Control `/api/*` routes, ACP protocol and the local-only security boundary.

The worktree already contains user-owned changes. Refactoring is therefore delivered as small feature slices, each with route/contract regression coverage; it is not a repository-wide namespace-only move.

## Confirmed navigation problems

| Area | Evidence | Consequence | Planned slice |
| --- | --- | --- | --- |
| Control chat | `Features/Chats/ChatEndpointMapping.cs` combines sessions, messages, attachments and task runs | hard to find route ownership or test one path | split endpoint mappings and handler |
| Orchestration | `Application/TaskOrchestrationService.cs` coordinates routing, coverage, stages, completion and persistence | business flow has too many reasons to change together | coordinator, coverage and completion slices |
| Review | `Application/SchemaMicroSkillExecutor.cs` dispatches three independent contracts | one protocol change risks the others | general, staged and evidence protocol slices |
| Scenarios | catalog, selection and stage execution are horizontally stored | feature ownership is implicit | scenarios feature slice |
| UI | `wwwroot/assets/app.js` owns every screen in one IIFE | view changes are difficult to isolate | ES modules by view, after API slices |
| Bootstrap | MCP, Control and ACP repeat service composition | lifecycle changes must be copied | shared feature registration extensions |

## Target layout

```text
src/SmallYuki.Mcp/
  Features/
    Chat/{Conversation,Orchestration,TaskRuns}
    Scenarios/{Catalog,Execution,Selection}
    Reviews/{Checklist,Evidence,Schema}
    Extensions/{Catalog,Manifest,Tools}
    Apps/{Design,Workspace}
    Connections/{ApprovedMcp}
  Platform/{Configuration,Policy,Model,History,Memory}
  Transport/Mcp/
src/SmallYuki.Control/Features/
  Chats/{Sessions,Messages,Attachments,TaskRuns}
```

Public DTO namespaces and tool/route names stay unchanged in this release. No new core assembly is introduced: Control and ACP continue to use the same compatible MCP feature types.

## Delivery order

1. Chat endpoints, shared context builder and task-run polling.
2. Review protocols and schema dispatcher.
3. Scenario selection, catalog, stage and continuation components.
4. Extension discovery, state, manifest validation and tools.
5. Orchestration coordinator, structured coverage and presentation.
6. Control JavaScript modules by view and shared DOM/API utilities.

Each slice must leave a compact façade, move behavior with its tests, and stay within the existing local-only policy boundary.

## Performance policy

“Zero allocation” applies only to deterministic hot loops, not to model, HTTP, JSON response or durable storage paths that inherently allocate. Candidate changes require a parity test and a local allocation/throughput assertion where meaningful.

- Avoid duplicate chat-history scans when building a request and its budget.
- Replace polling-path LINQ scans in `TaskRunRegistry` with one-pass loops; response snapshots still allocate their API DTOs deliberately.
- Avoid construction of context strings that are never consumed by `TaskScenarioRunner`.
- Cache or index durable history only with an explicit invalidation and recovery contract; do not change JSONL format as a micro-optimization.
- Do not apply pooling or unsafe span code unless measurement demonstrates a material benefit over readable code.

## Acceptance gates

- Existing MCP discovery/binding and ACP tests retain their contract names and JSON shape.
- Chat sessions, attachments, task-run capability headers, continuation semantics and extension enablement remain unchanged.
- Targeted feature tests and the full suite pass; live-model smoke remains opt-in.
- `git diff --check`, Control JavaScript syntax check and independent MCP/Control/ACP builds pass.
