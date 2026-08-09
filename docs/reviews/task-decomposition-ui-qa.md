# UI/QA review: transparent task decomposition

## Intent

The chat must make the small model's task-decomposition policy visible without
claiming access to its private reasoning. The UI therefore renders only the
structured `decomposition` object returned by the local API, plus the existing
metadata-only `subchats` trace.

The browser never creates a task plan, marks a role as executed, or fills a
missing answer. While a request is running, it can only say that the local API
is evaluating the request. Completed state begins after the single HTTP
response is received.

## Supported response contract

New servers can return this shape alongside `message` and `subchats`:

```json
{
  "decomposition": {
    "scope": {
      "isComplex": true,
      "isWithinLocalCapability": true,
      "decision": "…",
      "escalationReason": "…"
    },
    "clarificationQuestions": [
      { "number": 1, "question": "…", "answer": "…" }
    ],
    "roleAssignments": [
      { "role": "Scout", "duties": "…", "sequence": 1 }
    ],
    "isEscalated": false
  }
}
```

For a complex request the panel shows the six returned questions, role duties
and their order. When `scope.isWithinLocalCapability` is `false`, or
`isEscalated` is `true`, it displays the API's limitation/reason rather than
presenting a made-up solution. A simple task states that roles and the six
questions were not started.

Older servers that provide only `message` and `subchats` keep the previous UI:
there is no decomposition panel and no client-side fallback that could invent
progress.

## Manual QA

1. Send a simple request. Verify that the temporary card says only that the API
   is evaluating scope; after the response, verify the explicit simple-task
   decision and no invented six-question list.
2. Send a complex request. Verify all six API-returned questions and the role
   duties appear in the displayed order. Confirm that text is inserted with
   `textContent`, including hostile HTML-looking task text.
3. Return `isWithinLocalCapability: false` or `isEscalated: true`. Verify the
   limitation is visually distinct and no claim says the task was completed.
4. Use a legacy response with no `decomposition`. Verify the chat answer and
   existing role trace work without console errors.
5. Simulate an HTTP failure. Verify the card reports only the API failure, not
   an incomplete plan or a role completion.

`node --check src/SmallYuki.Control/wwwroot/assets/app.js` is the required
static UI check; API contract and rendering behaviour are covered by the
Control integration suite.
