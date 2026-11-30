# Small Yuki: agent chat review, 2026-10-30

Scope: native macOS delivery, full/mini/dot state, sidebar and conversation. OpenAI guidance is adapted to a local harness; the app does not require ChatKit, OpenAI API, cloud connectivity or the ag-design service at runtime.

## Source-backed guidance

[ChatKit theming](https://developers.openai.com/api/docs/guides/chatkit-themes) exposes coordinated density, colors, typography, start-screen prompts, composer and contextual header controls. Applied here: compact composition, useful draft-only starters, stable selected-chat title and a bounded composer. Concrete pixel dimensions are host decisions, not OpenAI requirements.

[OpenAI UI guidelines](https://developers.openai.com/plugins/concepts/ui-guidelines) concern ChatGPT plugin surfaces, rather than native macOS windows. Relevant principles are system typography, consistent spacing, restrained color, clear hierarchy and a continuously usable composer. Applied here: a 4px spacing lattice, stable rail/list axes and readable answers without decorative assistant cards.

[ChatKit history](https://openai.github.io/chatkit-js/api/openai/chatkit/type-aliases/historyoption/) distinguishes history from per-thread actions. [Response actions](https://openai.github.io/chatkit-js/api/openai/chatkit/type-aliases/threaditemactionsoption/) describe retry/feedback as optional server-backed features. Yuki uses its existing durable chat catalog; search does not change the selected chat, copy transfers the complete original answer, and unavailable operations are not simulated.

## Corrections

- Replaced automatically grouped toolbar identity/navigation with a public flat titlebar accessory. Real macOS window controls, NSToolbar and menus remain.
- Rail56 + conversation column264: selected/hover/focus states, project scope, search and independently scrolling list.
- Reused `createSidebarController`, `bindNavigation` and reviewed send/plus SVG icons from the fixed local `@ag-design/components`0.30.2 tarball. The exact offline artifact is pinned in `assets/vendor/ag-design/manifest.json`.
- Full and mini conversation use one vertical transcript scroll axis. Long Markdown/code/table cells wrap; the composer and header retain their own space.
- Draft input remains usable while the model is unavailable. Sending still requires actual readiness; no automatic replay or extra MCP authority is introduced.
- Fixed owned llama-server argv for `Application Support`, quoted filenames and non-ASCII paths. The previous shell launcher concealed this bug in Control's model manager.

## Evidence and limits

`tests/native/NativeShellTests.swift` measures the actual own-window WebKit layout and AppKit state. `RuntimeLifecycleTests.swift` tests a SIGTERM-ignoring owned child without killing an independent process. UI tests cover full-answer copy, starter behavior, selected-chat search and offline drafting. Canonical Debug .NET regression includes real argv capture.

AG sidebar/catalog entries remain draft. Consumer source/native fixtures do not establish full design-system admission, manual VoiceOver, physical drag/hover, multi-monitor or fullscreen qualification. Usage accounting remains pending; no synthetic passing record or counter increment was created. Ordinary background normal runs have no server cancel endpoint yet; their UI must not claim that a browser disconnect cancelled execution. Fast mode retains its explicit abort semantics.
