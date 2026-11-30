# Bounded MCP workflows in Small Yuki

Yuki is the MCP client. Atlas, ag-tasks and ag-design remain independent services; no Yuki model is embedded in them. This iteration adds a host-controlled read workflow over the existing local stdio transport. It does not install or reconfigure an MCP server.

## Entry points

The MCP server advertises `run_mcp_task`; the Control chat recognizes:

- `/atlas <projectId> <query> | <question>` — locate methods and explain their implementation.
- `/api <projectId> <query> | <question>` — request a method description from the same Atlas evidence.
- `/tasks <spaceId> | <question>` — summarize at most two returned task records.
- `/site <project-name> | <description>` — prepare a small static landing-page proposal using ag-design guidance.
- `/mcp <serverId> [tool-name-substring] | <question>` — choose one granted text read tool and validate generated arguments against its advertised schema.

`SMALL_YUKI_ATLAS_PROJECT_ID` and `SMALL_YUKI_TASKS_SPACE_ID` provide optional explicit scope for chat defaults. Natural MWR questions use the declared Atlas project; missing scope returns `needs_context`. Natural Russian requests beginning with «создай/сделай/собери» and mentioning a site use the design preview. Defaults are server IDs `code-atlas-agent`, `ag-tasks`, `ag-design`; the structured MCP request accepts an explicit server ID.

## Operator setup

Keep the existing global MCP policy, explicit local executable, workspace-bound working directory and exact per-server tool allowlist. Additionally, supply exact target-pinned read grants through `SMALL_YUKI_MINI_READ_CAPABILITIES_PATH` as documented in [mini-assistant-harness.md](mini-assistant-harness.md). Use `MiniAssistantTargetFingerprint.Compute(ApprovedMcpServer)`; a handwritten hash or a server's read-only annotation does not grant access. Grant-file creation remains an operator action; no model/public endpoint can write grants.

Natural project lookup: «найди информацию про historic-portfolio в code-atlas» uses the `atlas-project` recipe. It resolves an exact catalog name (or an explicit configured project id), pins returned snapshot IDs and reads representative Controller/Formula nodes. It returns project-registration and code-navigation sources; this is an overview, not a complete architecture audit. Missing, duplicate or truncated project catalogs require clarification instead of guessing.

Required recipe tools:

| Recipe | Exact read tools |
| --- | --- |
| Atlas / API | `search_nodes`, `describe_node` |
| Atlas project overview | `list_projects`, `search_nodes` |
| Tasks | `tasks_list`, `tasks_get` |
| Site | `design_brief`, `design_rule_section` |
| Generic | Only the specific reviewed read tools chosen by the operator |

For the packaged Python Code Atlas stdio entry point, an explicit `PYTHONPATH` may be needed in the server profile. Each entry must be an existing absolute directory; environment inheritance stays disabled. HOME, USER and PATH remain explicitly controlled. Fingerprints cover executable, arguments, directory, environment, allowlist and runtime profile. Server selection never starts unrelated configured targets.

## Execution and evidence

The host limits a workflow to six read dispatches and 90 seconds. Every call rechecks the grant, policy, allowlist and original target fingerprint. A configuration/grant retarget during the workflow is rejected. Schema metadata is data, never permission. The validator covers the documented common object/primitive/array/enum/union/bounds subset; unsupported validation keywords, external references, patterns and formats are rejected rather than ignored. This is not a full JSON Schema implementation.

Atlas binds node and snapshot IDs to actual search results, filters methods through `memberFacts.kind`, reads both when only two candidates remain, and otherwise asks the model for bounded integer selections. It follows at most two direct returned callee IDs. Current-source mismatches and identity mismatches stop the workflow. Lexical `sourceStatement` and `sourceExpression` preserve lambda arguments that abbreviated call labels omit. The answer includes host-owned source IDs, file coordinates and exact projected expressions alongside a concise model explanation. Projection omissions are explicit; a model explanation still requires review and is not a mathematical proof. Large/truncated Atlas descriptions that require section navigation are reported incomplete in this iteration.

Tasks can read only returned task IDs. Generic MCP selection reveals one schema at a time. Set `SMALL_YUKI_MCP_JSON_SCHEMA_CONSTRAINT=true` only for an endpoint verified to support OpenAI-compatible JSON Schema output. The qualified llama-server profile uses it for bounded ID selection, selected-tool arguments and site copy. Other endpoints keep the ordinary generation path; rejection does not trigger an unconstrained fallback. Returned data is still validated by the host. Successful text evidence is projected within a per-model context budget; tool failures, non-text replies, unsupported schemas and unknown dispatch outcomes do not produce a model-only success answer. No dispatch is retried. Cancellation bounds waits even for an uncooperative adapter; cancellation does not prove that an already dispatched remote operation stopped.

Supplied evidence answers reuse the existing native-prefill continuation assembly. A continuation receives only current-task evidence and a bounded answer tail, without importing a prior conversation. Unicode text is counted as JSON text rather than artificially inflated Cyrillic escape sequences; the existing 100,000-character transport limit remains.

## Site preview

The fixed small-site recipe reads the current `button` component brief and addressed `actions` agent guidance. General catalog responses were too large, so the recipe requests these bounded documents explicitly. The host takes the title from the user's quoted brand or the explicit project label; the model produces only intro/button copy; the host HTML-encodes it and renders three offline files: `index.html`, `styles.css`, `app.js`. It does not accept arbitrary generated JavaScript or fetch model-supplied resources. This is a modest static landing template, not an unrestricted site-building agent or qualified AG component integration.

The chat's «Посмотреть файлы сайта» button opens the existing protected file proposal. Saving files uses the existing one-time approval, write policy, expiry and target-state checks. A chat response cannot apply files. No service-side task changes, deployment or publishing are performed.

The composition uses readable fluid text and a narrow single-column layout instead of claiming Golden Canon geometry qualification. The only interactive operation is a native disclosure button; no meaningful independent business operation requires a WebMCP registration. No browser flags or WebMCP runtime are installed. Browser checks cover only the generated fixture and existing preview transition, not accessibility certification or general AG component qualification.

## Validation, 2026-10-30

- Full .NET suite: **610 passed, 19 skipped, 0 failed**. Three actual local MCP/model scenarios were explicitly enabled; skipped cases are other opt-in model/Docker checks.
- Actual local Qwen3.5 4B with an 8,192-token server context completed Atlas MWR, ag-tasks YUKI-4 and ag-design coffee-site workflows in isolated Yuki policy/config/grant directories. Existing installed BCS configuration was not modified.
- Contracts cover exact node/snapshot binding, lexical lambda preservation, invented selections, unsupported/invalid arguments before dispatch, read errors, cancellation, HTML escaping, addressed discovery, grant revocation, target replacement and explicit PYTHONPATH validation.
- JavaScript syntax check and 18 existing UI regressions passed. Isolated headless Chromium verified chat-to-file-preview, zero automatic apply calls, keyboard disclosure and no horizontal overflow at 1280 and 390 pixels. The live site uses the explicit brand «Тихий двор».
- Code-quality self-review: PASS in the changed scope. This is not an independent critic approval.

These are source/test results. The installed Small Yuki bundle has not been rebuilt, replaced or enabled with new grants. Remote HTTP/SSE MCP transports, mutating ag-tasks operations, automatic Codex takeover/reconnect, general multi-task checkpoint recovery and broad model capability discovery remain separate work.

## Local Atlas activation, 2026-10-31

The previous isolated workflow qualification did not configure the installed user profile. The local Small Yuki profile is now explicitly configured with the installed Atlas stdio executable and exact read grants for `list_projects`, `search_nodes`, and `describe_node`. Existing BCS configuration is preserved. Configuration and grants are backed up and target-pinned with the application's fingerprint implementation; no model-facing configuration writer was added.

The natural project lookup is qualified separately through the real Control HTTP endpoint, real Atlas MCP and the local model. Its receipts must show the actual catalog and search calls. A source build, isolated fixture, or installed MCP transport alone does not establish that the installed profile has a working connection. Project overviews use representative captured code-navigation evidence; they do not claim a full code audit, fresh snapshot, runtime health or completed development.

## Caller questions and schema-bound recipes, 2026-10-31

The current caller route recognizes plain Russian «атлас» and queries the current project instead of reusing a previous formula topic. Project names are resolved from the live catalog: exact match first, then only a unique single-edit correction for long names. Ambiguous corrections stop visibly. For the generic calculator question the reviewed Atlas recipe first searches integration proxies, reads source expressions, and optionally reads incoming interface neighborhoods through the exact read grant `get_neighbors`. It renders coordinates directly; the local model cannot replace them with remembered formula prose. Static inferred edges are labelled as candidates, and bounded coverage never proves absence of other callers.

`McpWorkflowPatterns` binds known recipes after fresh tool discovery and before dispatch. Each result includes stages, call budget and a fingerprint of the fresh granted tool schemas. Missing required tools or schemas stop before any recipe dispatch. The fingerprint is descriptive metadata; per-call grants, target pins and argument validation remain authoritative. Other MCP servers retain the generic bounded select → arguments → read route. Discovery does not automatically establish the business meaning of an arbitrary tool.

LangGraph distinguishes predefined workflows from model-directed agents and supplies state/checkpoint mechanisms for resumable execution ([workflows](https://docs.langchain.com/oss/javascript/langgraph/workflows-agents), [persistence](https://docs.langchain.com/oss/python/langgraph/persistence)). The C# recipe binding is the minimal current implementation, **not an embedded LangGraph runtime**. A future engine boundary should preserve chat/run identity, source hashes, project/snapshot scope, bounded evidence, cancellation and exact permissions; persist checkpoints outside the application bundle; and avoid replaying unknown external side effects. The current patch does not claim automatic task resumption or arbitrary graph generation.

Prompt skills now use configured output tokens and length continuations, keeping all assembled text and propagating complete/partial/interrupted metadata to HTTP and history. A late timeout or failed continuation preserves the generated prefix. Only the generated continuation tail is bounded; the archived answer is not clipped. Older llama.cpp builds echo substantial exact assistant prefixes; these are removed once at the runtime boundary to avoid duplicated output. Current runtime behavior must be qualified when changing models/backends.
