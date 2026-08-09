# UI/QA review: mascot beside the chat

## Scope and role check

This review covers the normal **Chat** screen, the supplied 4 × 7 Chihuahua
sprite sheet, and the requirement that the mascot never cover an interactive
chat element. The existing role map already contains the requested
orchestrator, architect, developer, QA, UI-designer, and critic. No additional
delegation role is required for this change: the developer owns implementation;
UI-designer, QA, and critic own this acceptance review. Asset licensing and
provenance remain a release-owner check, rather than a new runtime role.

The mascot is decorative. It must not state or imply that a model has actually
thought, searched, verified a fact, or completed a subtask. The text-based API
run card remains the source of truth.

## Interaction and status contract

The sprite sheet is 1432 × 2506 pixels with 358 × 358 cells. The implementation
may crop it through a single decorative element using the supplied pixel
coordinates; it must not create 28 separate image nodes or use an unbounded
timer for each frame.

| Confirmed UI state | Animation | Rule |
| --- | --- | --- |
| Chat opened / runtime reachable / no request in flight | `sit_idle_look`, loop, 4 fps | Default calm state; use the first frame when motion is reduced. |
| User has submitted a message and `/api/chat` is pending | `explore`, loop, 5 fps | It means only “request is awaiting a response”; no label such as “model is thinking” or “checking facts”. |
| API response received successfully | `tail_wag`, 7 fps, one short cycle | Then return to `sit_idle_look`; do not restart it while rendering historical messages. |
| API request failed or runtime is offline | static first `sit_idle_look` frame | Error/status text stays visible; motion must not hide or soften the failure. |
| Route is not Chat, tab is backgrounded, or mascot is outside its viewport | paused/static | Resume only when the chat is active and the element is visible. |

`walk`, `sniff`, and the sit/stand transition clips should not be assigned to a
status in the first release. They suggest locomotion or inspection and would
make an unverified action look real. They remain usable future assets only
after an explicit, user-visible state contract exists.

## Layout acceptance criteria

1. At viewport widths of **980px and above**, place the chat stack (message
   panel plus composer) and a separate mascot column in a grid. The mascot
   column is part of document flow, not `position: fixed` or `absolute` over
   the panel. Give it a 12–18px gap and a visual size between 112px and 150px.
2. The chat stack keeps its available width and all message bodies, progress
   cards, textarea, send button, refresh button, scrollbars, and focus outlines
   remain reachable. The mascot may never be painted over them, including at
   200% browser zoom.
3. From **761px to 979px**, use an allocated horizontal mascot strip below the
   composer; do not squeeze the composer beside the sprite.
4. At **760px and below**, retain that separate compact strip below the
   composer, using a sprite viewport no taller than 88px. It remains in normal
   document flow and cannot cover the input or send button. Its state remains
   fully available through the existing runtime and run-status text.
5. The mascot must not change the height calculation or scroll position of
   `.chat-panel` while a request resolves. It must not create horizontal scroll
   at 320px, 400px, 768px, 1024px, or 1440px.
6. The supplied PNG is RGBA. Verify on the actual app background that its black
   preview field is transparent; if it is embedded black pixels, pause asset
   release and obtain a transparently exported asset rather than applying CSS
   blend modes that degrade contrast.

## Accessibility and performance criteria

- Mark the sprite wrapper `aria-hidden="true"`; it has no focus target, title,
  tooltip, keyboard handler, or live-region text. Existing `aria-live` runtime
  and API status messages remain unchanged.
- In `prefers-reduced-motion: reduce`, stop all frame timers/animations and
  render exactly one idle frame. The saved preference must be respected after
  navigation and while a request is pending.
- Pause animation on `document.visibilityState === "hidden"` and when the chat
  route is inactive. Resume at the specified FPS rather than accumulating timer
  ticks in the background.
- Use one managed animation controller with a cancellable timer or
  `requestAnimationFrame`; changing state cancels the previous loop before
  starting another. A run that fails, completes, or navigates away must leave
  no active timer.
- Do not send animation state, image data, or user text to the model, history,
  MCP, or network. The sprite is loaded from the local static asset.
- Test CPU in an idle tab and while a request is pending: frame switching must
  not trigger chat reflows or history reloads, and must be paused when hidden.

## QA matrix

| Scenario | Expected result |
| --- | --- |
| Initial Chat load, healthy runtime | Idle sprite loops; chat controls and text are unobscured. |
| Submit valid message | Only after submit: explore begins, Send disables, existing “request pending” UI remains truthful. |
| Successful response | One wag cycle plays after response is appended; then idle. API trace drives visible progress, not the mascot. |
| 4xx/5xx/network error | Existing error message appears; mascot is static; no success animation. |
| Runtime health is offline before/after a request | Runtime text says unavailable and mascot is static. |
| Navigate Chat → Settings → Chat during pending request | No duplicate animation loops; inactive route does not animate; returning state agrees with actual request outcome. |
| Back/forward history and refresh chat | No completion animation for historical entries or refresh-only rendering. |
| `prefers-reduced-motion: reduce` | Static idle frame in every status; no periodic CPU wakeups. |
| Keyboard-only and screen reader pass | Tab order and announcements are identical to the pre-mascot chat; no decorative label is announced. |
| Responsive / zoom pass | At widths 320, 400, 760, 768, 980, 1024, 1440 and at 200% zoom: no overlap, clipping, horizontal scroll, or inaccessible composer. |

## Critic questions before release

1. Does the pending animation say only that the UI is waiting for `/api/chat`,
   rather than claiming the model is reasoning or verifying anything?
2. Is the sprite provably transparent against both the light canvas and chat
   surface, and is its use/licence recorded for distribution?
3. Can a pending request, route change, response, or error leave a stale timer
   or success animation running?
4. At 200% zoom and on a 320px viewport, can every chat control still be seen,
   focused, and used without the mascot overlapping it?
5. Does reduced motion produce a fully static decorative image while preserving
   all textual status feedback?
