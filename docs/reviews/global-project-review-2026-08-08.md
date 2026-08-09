# Global project review — 2026-08-08

## Scope and role check

The required roles are present in `docs/roles.md`: Orchestrator, Architect, Developer, QA, UI-designer, and Critic. This review also used Scout for a bounded source map and an Archivist/context-curator function for the shared decision record. No external AGM service or remote agent was used.

## Confirmed product behaviour

- The local Control UI can chat with the model through `/api/chat`, including local sessions, deletion, context-budget feedback, attachments, and a compact execution disclosure.
- The UI kit is centralised at the web entry point. It provides tokens, responsive components, status styles, keyboard-friendly controls, and reduced-motion support.
- `?view=` routes support browser Back/Forward; visit history is local-only. Back/Forward no longer adds a false new visit to this log.
- The **Connect** and **About** routes explain local MCP/ACP connection, allowlist policy, persistence boundaries, and runtime limitations.

## Completed in this review

- `Program.cs` was reduced to composition only. Existing HTTP routes now have feature owners under `Features/Chats`, `Settings`, `Connections`, `Apps`, and `Runtime`; project routes remain under `Features/Projects`.
- The CSS UI-kit remains available from its stable `/assets/ui-kit.css` URL, but is now readable and feature-owned: tokens/foundation, components, responsive rules, and Chat/MCP/Builder/Projects/Settings sheets.
- Browser Back/Forward no longer writes a false additional entry to the persistent UI visit log.

## Architecture findings and accepted order

| Priority | Finding | Safe direction |
| --- | --- | --- |
| P0 | `SmallYuki.Control/Program.cs` owns composition and many unrelated HTTP routes. | Extract feature endpoint mappings without changing URL, DTO, or status contracts. |
| P0 | The UI kit and `app.js` are concentrated in single large assets. | Split assets by foundation/components/features while preserving selectors and DOM IDs. |
| P1 | `TaskOrchestrationService` and `SimpleAppBuilder` combine several responsibilities. | Extract internal helpers only after contract coverage protects the public behaviour. |
| P2 | MCP client and JSONL history are safety/persistence boundaries. | Do not move them before endpoint and persistence tests exist. |

This order deliberately avoids a broad namespace-only reorganisation. `Policy`, `Runtime`, `History`, and `Memory` remain explicit trusted boundaries, not generic feature folders.

## QA and resource baseline

- Final unit suite: **57 passed, 0 failed**; solution build: **0 warnings, 0 errors**.
- Test-run measurement: **1.34 s** elapsed; **119 MiB** peak memory footprint.
- Running Qwen 4B standalone baseline, three warm 96-token requests: **2.367 s mean**, **43.24–43.69 tokens/s**, **about 2.95–3.17 GiB RSS**, context 8192, one llama-server parallel slot.

One intermediate full run reported a failure in the workspace-attachment policy test. The same test then passed in isolation and the immediately following full run passed 57/57 without a code change. Treat this as an unconfirmed intermittent test observation and repeat the suite under load before making it a CI gate.

The model generation and its memory footprint are the measured bottlenecks. The server remains single-queued and uses one process; starting a second server would increase memory pressure. A complex transparent task may use 12 sequential model calls, so its response time must be presented as deliberate staged work rather than a fast chat operation.

## Coverage gaps and follow-up acceptance

The existing xUnit tests protect the MCP/core contracts but do not yet cover Control HTTP routes, ACP protocol transport, or browser navigation/a11y. Before changing the next safety-sensitive boundary, add host-level API tests with a local fake llama server and browser smoke checks for chat, projects, settings, history, Back/Forward, narrow layout, and reduced motion. Establish coverage and long-history/cold-start baselines before setting numeric thresholds.

## Sources of truth

- `CODE_SUMMARY.md` — current module map and non-negotiable boundaries.
- `docs/performance-review.md` — repeatable llama-server benchmark and tuning limits.
- `docs/roles.md` — role catalogue.
