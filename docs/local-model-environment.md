# Local model environment: evidence, blocks and complete answers

Implemented increment, 2026-10-30. Source validation is separate from installation.

## Weak-model responsibilities

`mini_assistant(kind=extract)` receives a host-generated catalog and chooses integer IDs. The host resolves IDs
into exact `value`/`evidence` strings. Unknown, duplicate, malformed and oversized selections are rejected without
repair calls. Source order, case, punctuation and Unicode are host-owned. Selection still does not prove relevance
or semantic completeness. The private model-output shape changed; the public result schema is unchanged.

The catalog allows 64 fragments of <=256 UTF-16 characters and selects <=16. More fragments are rejected before
generation. Restored output still obeys the public output character budget. Long unpunctuated spans may split at
the fragment limit; callers needing intact code declarations should use atomic-snippet workflows.

## Working volume through decomposition

`extract_document_items(input)` accepts explicit natural text only, <=16,000 UTF-16 characters. It uses the existing
`BoundedContextChunker` and runs <=8 independent extraction jobs sequentially. Block size follows the current
one-shot model budget and never exceeds 2,000 characters. Natural boundaries can exhaust the block cap before
16,000 characters; preflight then rejects all work and returns an explicit omission. Each block rechecks extraction
policy. The total deadline is 60 seconds; first failure stops later calls and retains attempted-block receipts,
chunk IDs and the unprocessed count. No generated summary substitutes for source evidence. No filesystem,
external MCP, shell or transcript access is added. This expands working material, not the physical model window.

## Changing models

Both host registrations derive mini budgets from the existing `YukiOptions` snapshot: configured context window,
answer tokens and request timeout. A conservative character estimate reserves 1,024 tokens for overhead and
uses eight budget units per source character, capped at 2,000. This is not a tokenizer proof; templates, global
rules and backend differences still need live qualification. The external runtime window must match the host
configuration. Restart the host after changing models/settings; silent external model replacement is not detected.

Existing controls: `SMALL_YUKI_MODEL`, `SMALL_YUKI_CONTEXT_SIZE`, `SMALL_YUKI_MAX_RESPONSE_TOKENS`,
`SMALL_YUKI_REQUEST_TIMEOUT_SECONDS` and `SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS`.

Declare `SMALL_YUKI_MODEL_SUPPORTS_THINKING=true` for a qualified capable model. Thinking is then enabled by
default; `SMALL_YUKI_ENABLE_THINKING=false` explicitly disables it. Unsupported/undeclared models do not receive
an enabled thinking flag. For llama.cpp, the request includes `thinking_budget_tokens` and adds a separate reserve
of min(512, answerTokens/2) to `max_tokens`. Backend support needs qualification; an ignored parameter cannot be
assumed enforced. The installed llama.cpp build 9637 returned a final answer with reasoning enabled in a live
synthetic check. Reasoning text is not added to history or shown by these changes.

## Long responses

The ordinary orchestration path now continues an open assistant message through native llama.cpp prefill, rather than asking the model to rewrite a quoted partial answer. Generated segments join verbatim, including split words and whitespace. Prior normal-chat transcript is not replayed in continuation calls. The default continuation
allowance is now 32 instead of 3 (configurable 0..128). A six-part fixture confirms completion past the old allowance. A real low-token-budget letter test verifies continuation to the requested final phrase.
A timeout during continuation now preserves all previously generated answer text, instead of replacing it with a
generic timeout message. First-stage timeout metadata is explicitly interrupted. ACP preserves the same visible
text and completeness note. Continuation caps, cancellation, repeated output and unavailable runtime still impose
real stop conditions; this does not guarantee arbitrarily long or semantically complete output.

Structured mini extraction remains one-shot: an invalid/truncated JSON selection is never exposed as accepted data.
Full prose answers use the ordinary answer/continuation path, not the short mini profile.

## Validation

- Real Qwen3.5-4B Q4_K_M, llama.cpp 9637, context 8192: initial corpus 1/5; tuned prose instructions 7/9 on the
  expanded corpus; host ID selection 9/9, repeated 9/9. Different corpus sizes are not interchangeable accuracy estimates.
- Final .NET suite with the extraction and long-answer live gates enabled: 592 passed, 9 unrelated opt-in tests skipped. Focused thinking wire checks: 7 passed.
- Real rebuilt MCP stdio with isolated state: evidence extraction and two-block document extraction passed.
- Real thinking request: nonempty final answer, finish=stop; no reasoning body stored in evidence artifacts.
- Existing CS8604 warning in ApprovedMcpClientContractTests.cs remains unrelated.
- Final real long answer: 3,535 characters, four continuations, natural stop, requested final phrase present. Native prefill preserves split words and whitespace; no prior normal-chat transcript is replayed.
- Code-quality self-review: PASS for the changed scope. Independent tracker critic and installed-app validation remain pending.

Evidence copies are in the initiating workspace under `outputs/yuki-resilience-20261030/`.

## ACP / Harness comparison and remaining continuity work

The current ACP host stores sessions in a process-local HashSet, advertises loadSession=false and reads prompts
serially. Cancellation only acknowledges a message. Its protocolVersion string also differs from current ACP v1's
integer version. These remain compatibility/recovery work, not proof of Rider integration.

JetBrains documents an external subprocess agent connection; the open Kotlin SDK supplies client/runtime and
transport examples, not the private Rider AI client implementation. ACP load/resume capabilities must be negotiated.
DeepSeek Harness offers a useful pattern: one event log, explicit flush barrier, single-writer session handles and
recovery of interrupted turns. Automatic takeover still needs a separate local supervisor, pre-supplied task cards,
durable queue, idempotency keys, workspace ownership fencing and a return-to-Codex handoff. A disconnected UI is
not proof that the remote agent stopped; read-only/prepared tasks are the initial takeover scope.

Sources inspected:
- https://www.jetbrains.com/help/ai-assistant/acp.html
- https://github.com/agentclientprotocol/kotlin-sdk
- https://agentclientprotocol.com/protocol/v1/session-setup
- https://agentclientprotocol.com/protocol/initialization
- https://github.com/deepseek-ai/deepseek-harness/blob/master/docs/subsystems/persistence.md

## Final review and map status

Code-quality self-review PASS: evidence catalog, orchestration, wire transport, chunking, model budget and host
registrations were inspected against the final tests. Restored output bounds, ID validation, cancellation,
no extra tool authority, Unicode boundaries, exact prefill joins and preservation after timeout were checked.
The first long-answer test exposed a missed closing requirement; the next prompt-only attempt repeated text.
Native assistant prefill fixed this without weakening the marker assertion. Legacy tests were updated to inspect
native message roles and exact whitespace; no existing privacy assertion was removed.

Atlas baseline c0eb8e719c3b41059ce2e79879d864de and forecast 8199afea726f46d6a09b980c7bfc6984 cover two key methods.
An intermediate after measurement was captured; the Atlas listener later became unavailable. Final map refresh
and comparison are unqualified, and the existing snapshot must not be presented as current.
