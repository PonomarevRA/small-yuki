# UI review: simple app builder

## Scope

The Control UI has a separate **Приложения** route for small autonomous projects. It is not coupled to the normal chat endpoint.

## App builder interaction

1. A user enters a project name, chooses one supported static template (checklist, notes, or landing page), and describes one small task.
2. `POST /api/simple-app/propose` returns a proposal. The UI shows every planned path and its purpose before any write.
3. The apply button stays disabled until the user checks the one-time approval box.
4. `POST /api/simple-app/apply` sends only a proposal ID plus `approved: true`.
5. The applied proposal is invalidated in the UI, so a second write needs a new preview and confirmation.

The page always explains the boundary: it is for a simple self-contained HTML/CSS/JS application, not package installation, shell execution, deletes, renames, or complex product development. It also preserves browser Back/Forward behavior through the existing `?view=builder` navigation and visit history.

## Write policy

The app-builder page reads the existing local policy and displays whether `fileWriteEnabled` is on. A plan can be prepared while writing is off, but the backend remains the authority for rejecting application. The wording intentionally does not promise that a toggle changes the backend policy by itself.

## Manual QA checklist

- Navigate to **Приложения**, then use browser Back/Forward; verify the route and visit list are retained.
- With file writing disabled, request a proposal. Verify the warning remains visible and no Apply call happens before confirmation.
- Inspect a proposal with zero files. Verify Apply is blocked.
- Confirm a valid proposal once. Verify the button becomes disabled and the UI reports the backend result.
- Enter invalid project names and verify the request is not sent.
