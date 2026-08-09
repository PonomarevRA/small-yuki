# UI review: simple app builder and explicit BCS calls

## Scope

The Control UI has a separate **Приложения** route for small autonomous projects and a separate **Запрос в BCS** form on the MCP connection route. Neither feature is coupled to the normal chat endpoint.

## App builder interaction

1. A user enters a project name, chooses one supported static template (checklist, notes, or landing page), and describes one small task.
2. `POST /api/simple-app/propose` returns a proposal. The UI shows every planned path and its purpose before any write.
3. The apply button stays disabled until the user checks the one-time approval box.
4. `POST /api/simple-app/apply` sends only a proposal ID plus `approved: true`.
5. The applied proposal is invalidated in the UI, so a second write needs a new preview and confirmation.

The page always explains the boundary: it is for a simple self-contained HTML/CSS/JS application, not package installation, shell execution, deletes, renames, or complex product development. It also preserves browser Back/Forward behavior through the existing `?view=builder` navigation and visit history.

## Write policy

The app-builder page reads the existing local policy and displays whether `fileWriteEnabled` is on. A plan can be prepared while writing is off, but the backend remains the authority for rejecting application. The wording intentionally does not promise that a toggle changes the backend policy by itself.

## BCS interaction

The UI never infers an MCP call from chat text or from an `@bcs` prefix. Instead it has an explicit submit action that calls `POST /api/mcp-client/bcs/search` with `approved: true`. Its result panel labels the configured server, exact tool, provenance, output, and failures as MCP data rather than a model answer.

BCS diagnostics are exposed as an explicit button for `GET /api/mcp-client/bcs/diagnostics` and are never invoked automatically while opening the page. If the backend does not provide that endpoint, the UI reports the failed explicit request as unavailable diagnostics, not as a successful BCS integration test.

The BCS Gateway preset persists the non-secret `bcs-runtime` profile rather than asking the user to type environment values. At launch, the controller resolves only `HOME`, `USER`, and `PATH`; it still disables inherited environment variables. The UI makes this profile visible, but never displays, collects, or stores proxy values, tokens, passwords, keychain values, or `.env` secrets.

## Manual QA checklist

- Navigate to **Приложения**, then use browser Back/Forward; verify the route and visit list are retained.
- With file writing disabled, request a proposal. Verify the warning remains visible and no Apply call happens before confirmation.
- Inspect a proposal with zero files. Verify Apply is blocked.
- Confirm a valid proposal once. Verify the button becomes disabled and the UI reports the backend result.
- Enter invalid project names and verify the request is not sent.
- Open **Подключение**. Verify BCS query is visibly separate from chat and says it is not linked to chat.
- Add the BCS preset and verify its card names the `HOME`/`USER`/`PATH` minimal runtime profile without showing their values or any secret field.
- When the BCS endpoints are absent, press Diagnostics and verify the UI says unavailable; opening the page itself must not start a child process or a background test.
- When BCS endpoints are configured, verify every result identifies server, tool, provenance, and error separately from a chat response.
