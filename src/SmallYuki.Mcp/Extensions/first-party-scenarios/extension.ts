export const extensionManifest = {
  "schemaVersion": "1",
  "id": "first-party-scenarios",
  "name": "First-party scenarios",
  "version": "1.0.0",
  "description": "Bounded declarative scenarios implemented by the local Yuki host.",
  "integrity": { "algorithm": "sha256", "files": {} },
  "scenarios": [
    { "id": "review", "title": "Review", "description": "Evidence-first review with an independent final check.", "steps": ["analyze", "review", "summarize"] },
    { "id": "summarize", "title": "Summarize", "description": "Extract the structure, write a concise summary, then check coverage.", "steps": ["analyze", "summarize", "review"] },
    { "id": "analyze", "title": "Analyze", "description": "Frame the question, analyze supplied evidence, and state a checked recommendation.", "steps": ["analyze", "decide", "review"] },
    { "id": "plan", "title": "Plan", "description": "Turn supplied constraints into a small actionable plan and review it.", "steps": ["analyze", "plan", "review"] },
    { "id": "acceptance", "title": "Acceptance criteria", "description": "Derive testable criteria and independently check their coverage.", "steps": ["analyze", "test", "review"] },
    { "id": "decision", "title": "Decision brief", "description": "Compare supplied options, make a bounded recommendation, and check assumptions.", "steps": ["analyze", "decide", "review"] }
  ],
  "mcpTools": [
    { "id": "review", "title": "Run review scenario", "description": "Runs the bounded first-party review scenario.", "kind": "task-scenario.run", "scenarioId": "review" },
    { "id": "summarize", "title": "Run summarize scenario", "description": "Runs the bounded first-party summarize scenario.", "kind": "task-scenario.run", "scenarioId": "summarize" },
    { "id": "analyze", "title": "Run analyze scenario", "description": "Runs the bounded first-party analyze scenario.", "kind": "task-scenario.run", "scenarioId": "analyze" },
    { "id": "plan", "title": "Run plan scenario", "description": "Runs the bounded first-party plan scenario.", "kind": "task-scenario.run", "scenarioId": "plan" },
    { "id": "acceptance", "title": "Run acceptance scenario", "description": "Runs the bounded first-party acceptance scenario.", "kind": "task-scenario.run", "scenarioId": "acceptance" },
    { "id": "decision", "title": "Run decision scenario", "description": "Runs the bounded first-party decision scenario.", "kind": "task-scenario.run", "scenarioId": "decision" }
  ]
} as const;
