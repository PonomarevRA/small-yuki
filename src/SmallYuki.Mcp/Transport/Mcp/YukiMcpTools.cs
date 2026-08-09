using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace SmallYuki.Mcp;

[McpServerToolType]
public static class YukiMcpTools
{
    [McpServerTool(Name = "get_a2a_delegation_capabilities", Title = "Get A2A delegation capabilities", ReadOnly = true)]
    [Description("Returns the declared local microtask capability card for agents using MCP stdio. It does not call the model or inspect the workspace.")]
    public static A2aDelegationCapabilityCard GetA2aDelegationCapabilities() =>
        A2aDelegationCatalog.GetCapabilityCard();

    [McpServerTool(Name = "summarize_text", Title = "Summarize text", ReadOnly = true)]
    [Description("Creates a concise Russian summary of supplied text. The text is never sent outside the local llama-server.")]
    public static Task<SummaryResult> SummarizeText(
        YukiToolService service,
        [Description("Text to summarize, up to 24,000 characters.")] string text,
        [Description("brief or standard.")] string detail,
        CancellationToken cancellationToken) =>
        service.SummarizeAsync(text, detail, cancellationToken);

    [McpServerTool(Name = "extract_items", Title = "Extract structured items", ReadOnly = true)]
    [Description("Extracts tasks, events, contacts, or facts into JSON from supplied text.")]
    public static Task<ExtractionResult> ExtractItems(
        YukiToolService service,
        [Description("Text to inspect, up to 20,000 characters.")] string text,
        [Description("One of: tasks, events, contacts, facts.")] string kind,
        CancellationToken cancellationToken) =>
        service.ExtractAsync(text, kind, cancellationToken);

    [McpServerTool(Name = "run_schema_micro_skill", Title = "Run a schema micro-skill", ReadOnly = true)]
    [Description("Runs one local JSON-only micro-skill on caller-supplied snippets. Supported kinds: classify_issue, extract_acceptance_criteria, make_test_matrix, normalize_changelog, review_diff_checklist. Invalid model JSON returns a schema-invalid escalation and is never retried.")]
    public static Task<SchemaMicroSkillResult> RunSchemaMicroSkill(
        SchemaMicroSkillExecutor executor,
        [Description("Closed task card with kind, goal, input, and expected format.")] DelegationTaskCard task,
        [Description("Optional caller-provided snippets. Yuki does not discover or read files for this tool.")] DelegationSnippet[]? snippets,
        CancellationToken cancellationToken) =>
        executor.ExecuteAsync(new SchemaMicroSkillRequest(task, snippets), cancellationToken);

    [McpServerTool(Name = "delegate_a2a_microtask", Title = "Delegate an A2A microtask", ReadOnly = true)]
    [Description("Executes one declared A2A-over-MCP schema microtask from a caller-owned task card and explicit snippets. It makes at most one local model call; unsupported input or invalid JSON returns a structured escalation.")]
    public static Task<SchemaMicroSkillResult> DelegateA2aMicrotask(
        SchemaMicroSkillExecutor executor,
        [Description("Closed task card. Supported kinds are listed by get_a2a_delegation_capabilities.")] DelegationTaskCard task,
        [Description("Optional caller-owned evidence. Yuki never discovers workspace files for this handoff.")] DelegationSnippet[]? snippets,
        CancellationToken cancellationToken) =>
        executor.ExecuteAsync(new SchemaMicroSkillRequest(task, snippets), cancellationToken);

    [McpServerTool(Name = "list_task_scenarios", Title = "List task scenarios", ReadOnly = true)]
    [Description("Lists built-in and explicitly registered declarative task scenarios. Scenario stages are fixed local prompts with bounded context; listing does not call the model or read the workspace.")]
    public static Task<IReadOnlyList<TaskScenarioInfo>> ListTaskScenarios(
        TaskScenarioCatalog catalog,
        CancellationToken cancellationToken) =>
        catalog.ListAsync(cancellationToken);

    [McpServerTool(Name = "run_task_scenario", Title = "Run a task scenario", ReadOnly = true)]
    [Description("Runs a declared multi-stage local scenario using caller-supplied task, input, and optional explicit snippets. The small model receives bounded stage context only; it never reads files or invokes external tools.")]
    public static Task<TaskScenarioRunResult> RunTaskScenario(
        TaskScenarioRunner runner,
        [Description("Scenario id returned by list_task_scenarios.")] string scenarioId,
        [Description("Concrete task for this run, up to 4,000 characters.")] string task,
        [Description("Caller-owned material, up to 12,000 characters together with snippets.")] string? input,
        [Description("Optional caller-owned evidence. Yuki never discovers files for a scenario.")] DelegationSnippet[]? snippets,
        CancellationToken cancellationToken) =>
        runner.RunAsync(new TaskScenarioRunRequest(scenarioId, task, input, snippets), cancellationToken);

    [McpServerTool(Name = "register_task_scenario", Title = "Register a task scenario", ReadOnly = false, Idempotent = false)]
    [Description("Registers or updates one local declarative scenario after explicit approval. Only a title, description, and 2-5 code-owned stage names are accepted; custom prompts, tools, filesystem access, and external MCP calls are not supported.")]
    public static Task<TaskScenarioInfo> RegisterTaskScenario(
        TaskScenarioCatalog catalog,
        [Description("Scenario definition. Id is lowercase kebab-case; allowed steps are analyze, plan, draft, review, summarize, test, decide.")] TaskScenarioDefinition scenario,
        [Description("Must be true to persist this individual scenario change.")] bool approved,
        CancellationToken cancellationToken)
    {
        if (!approved)
        {
            throw new InvalidOperationException("Set approved to true to register a task scenario.");
        }

        return catalog.RegisterAsync(scenario, cancellationToken);
    }

    [McpServerTool(Name = "knowledge_search", Title = "Search local project knowledge", ReadOnly = true)]
    [Description("Searches only the current project's local LanceDB knowledge store. It does not access files or the network.")]
    public static Task<IReadOnlyList<MemorySearchHit>> KnowledgeSearch(
        YukiToolService service,
        [Description("Search query, up to 1,000 characters.")] string query,
        [Description("Number of matches from 1 through 5.")] int limit,
        CancellationToken cancellationToken) =>
        service.SearchAsync(query, limit, cancellationToken);

    [McpServerTool(Name = "remember_note", Title = "Store a local memory note", ReadOnly = false, Idempotent = false)]
    [Description("Explicitly stores a user-approved note in the local project LanceDB store. This server never writes memory automatically.")]
    public static Task<MemoryItem> RememberNote(
        YukiToolService service,
        [Description("note, decision, constraint, or handoff.")] string kind,
        [Description("Short memory title.")] string title,
        [Description("Reusable project information to store.")] string content,
        [Description("Optional tags.")] string[]? tags,
        [Description("Optional source label or relative local path.")] string? source,
        CancellationToken cancellationToken) =>
        service.RememberAsync(kind, title, content, tags, source, cancellationToken);

    [McpServerTool(Name = "import_knowledge", Title = "Import supplied project knowledge", ReadOnly = false, Idempotent = false)]
    [Description("Stores explicitly caller-supplied project knowledge with source provenance. It never reads a file, URL, workspace, or network source; duplicate content in the current project returns the existing item.")]
    public static Task<KnowledgeImportResult> ImportKnowledge(
        YukiToolService service,
        [Description("Short knowledge title.")] string title,
        [Description("Knowledge content supplied directly by the caller, up to 24,000 characters.")] string content,
        [Description("Required human-readable source label; Yuki treats it as data and never follows it.")] string sourceLabel,
        [Description("Required source calendar date in ISO YYYY-MM-DD format.")] DateOnly sourceDate,
        [Description("Optional tags, normalized to lowercase unique labels.")] string[]? tags,
        [Description("Must be true to confirm this individual knowledge import.")] bool approved,
        CancellationToken cancellationToken)
    {
        if (!approved)
        {
            throw new InvalidOperationException("Set approved to true to import supplied knowledge.");
        }

        return service.ImportKnowledgeAsync(new KnowledgeImport(title, content, sourceLabel, sourceDate, tags), cancellationToken);
    }

    [McpServerTool(Name = "read_local_file", Title = "Read a local text file", ReadOnly = true)]
    [Description("Reads a UTF-8 text file from the configured local workspace only. Paths outside the workspace and files over 100 KB are rejected.")]
    public static Task<LocalFileContent> ReadLocalFile(
        YukiToolService service,
        [Description("Relative path within SMALL_YUKI_WORKSPACE_ROOT.")] string path,
        CancellationToken cancellationToken) =>
        service.ReadLocalFileAsync(path, cancellationToken);

    [McpServerTool(Name = "read_yuki_configuration", Title = "Read safe Yuki configuration", ReadOnly = true)]
    [Description("Reads a fixed non-secret projection of Yuki's own configuration. It never reads arbitrary files, starts MCP servers, or returns command paths and environment values.")]
    public static Task<YukiConfigurationSnapshot> ReadYukiConfiguration(
        LocalYukiConfigurationReader configuration,
        CancellationToken cancellationToken) =>
        configuration.ReadAsync(cancellationToken);

    [McpServerTool(Name = "apply_workspace_files", Title = "Apply prepared workspace files", ReadOnly = false, Idempotent = false)]
    [Description("Creates or overwrites a caller-prepared batch of UTF-8 text files in the configured workspace. All paths are validated before any write. Delete, rename, shell execution, and network access are not supported.")]
    public static Task<WorkspaceFileApplyResult> ApplyWorkspaceFiles(
        YukiToolService service,
        [Description("One through 32 relative workspace files. Each file is limited to 100 KB and the batch to 500 KB.")] WorkspaceFileBatch batch,
        [Description("Must be true to confirm this individual filesystem write operation.")] bool approved,
        CancellationToken cancellationToken)
    {
        if (!approved)
        {
            throw new InvalidOperationException("Set approved to true to apply workspace files.");
        }

        return service.ApplyWorkspaceFilesAsync(batch, cancellationToken);
    }

    [McpServerTool(Name = "propose_simple_app", Title = "Preview a simple static app", ReadOnly = true)]
    [Description("Builds a deterministic no-write preview for a small standalone static web app. It never asks the model to generate code and never writes files.")]
    public static SimpleAppProposal ProposeSimpleApp(
        YukiToolService service,
        [Description("Short description of the app, up to 2,000 characters.")] string task,
        [Description("Safe lowercase kebab-case folder name to create inside the workspace.")] string projectName,
        [Description("Optional template: checklist, notes, landing, or fishing-game. Defaults to checklist.")] string? appType) =>
        service.ProposeSimpleApp(new SimpleAppProposalRequest(task, projectName, appType));

    [McpServerTool(Name = "design_simple_app", Title = "Design a simple static app in visible local-model phases", ReadOnly = true)]
    [Description("Runs visible local planning phases, then returns a deterministic no-write static app preview. fishing-game uses sequential role subchats before fixed HTML/JS/SVG rendering. The model never generates executable files or writes to disk.")]
    public static Task<ModelAppDesign> DesignSimpleApp(
        YukiAppDesignToolService service,
        [Description("Short app goal, up to 2,000 characters.")] string task,
        [Description("Safe lowercase kebab-case folder name to create inside the workspace after separate approval.")] string projectName,
        [Description("Optional template: checklist, notes, landing, or fishing-game. Defaults to checklist.")] string? appType,
        CancellationToken cancellationToken) =>
        service.DesignAsync(new ModelAppDesignRequest(task, projectName, appType), cancellationToken);

    [McpServerTool(Name = "apply_simple_app_plan", Title = "Apply a proposed simple static app", ReadOnly = false, Idempotent = false)]
    [Description("Applies exactly one unexpired simple-app preview through the protected workspace writer. The proposal is single-use and all generated paths are returned before applying.")]
    public static Task<SimpleAppApplyResult> ApplySimpleAppPlan(
        YukiToolService service,
        [Description("proposalId returned by propose_simple_app.")] string proposalId,
        [Description("Must be true to confirm this individual filesystem write operation.")] bool approved,
        CancellationToken cancellationToken) =>
        service.ApplySimpleAppPlanAsync(new SimpleAppApplyRequest(proposalId, approved), cancellationToken);

    [McpServerTool(Name = "enqueue_summary", Title = "Queue a text summary", ReadOnly = false, Idempotent = false)]
    [Description("Queues an explicit text fragment for local summarization and returns immediately with a task ID. The task is held only in this running MCP process.")]
    public static Task<QueuedTaskResult> EnqueueSummary(
        YukiToolService service,
        [Description("Text to summarize, up to 24,000 characters.")] string text,
        [Description("brief or standard.")] string detail,
        CancellationToken cancellationToken) =>
        service.EnqueueSummaryAsync(text, detail, cancellationToken);

    [McpServerTool(Name = "get_queued_task", Title = "Read queued task status", ReadOnly = true)]
    [Description("Returns the status and completed result of a task created by enqueue_summary.")]
    public static QueuedTaskResult GetQueuedTask(
        YukiToolService service,
        [Description("Task ID returned by enqueue_summary.")] string taskId) =>
        service.GetQueuedTask(taskId);

    [McpServerTool(Name = "list_approved_mcp_tools", Title = "List approved external MCP tools", ReadOnly = true)]
    [Description("Lists only tools declared in this device's local MCP allowlist. It starts local stdio servers to inspect their advertised tools but never invokes a tool.")]
    public static Task<IReadOnlyList<ApprovedMcpTool>> ListApprovedMcpTools(
        YukiToolService service,
        CancellationToken cancellationToken) =>
        service.ListApprovedMcpToolsAsync(cancellationToken);

    [McpServerTool(Name = "approved_mcp_status", Title = "Read external MCP client status", ReadOnly = true)]
    [Description("Returns whether external MCP calls are globally enabled and which local server ids are configured. It does not start a child process.")]
    public static Task<McpClientStatus> ApprovedMcpStatus(
        YukiToolService service,
        CancellationToken cancellationToken) =>
        service.GetMcpClientStatusAsync(cancellationToken);

    [McpServerTool(Name = "call_approved_mcp_tool", Title = "Call an approved external MCP tool", ReadOnly = false, Idempotent = false)]
    [Description("Runs one explicitly approved external MCP tool. serverId and toolName must appear in the local allowlist; the result exposes normalized content, error/truncation metadata, and a reason. This is never triggered by Yuki's model orchestration.")]
    public static Task<ApprovedMcpToolResult> CallApprovedMcpTool(
        YukiToolService service,
        [Description("Local MCP server id from mcp-servers.json.")] string serverId,
        [Description("Explicitly allowed tool name.")] string toolName,
        [Description("JSON object matching the external tool input schema.")] JsonElement arguments,
        [Description("Must be true to confirm this individual tool invocation.")] bool approved,
        CancellationToken cancellationToken)
    {
        if (!approved)
        {
            throw new InvalidOperationException("Set approved to true to execute an external MCP tool.");
        }

        return service.CallApprovedMcpToolAsync(new ApprovedMcpToolCall(serverId, toolName, arguments), cancellationToken);
    }

    [McpServerTool(Name = "orchestrate_task", Title = "Run a role-based local task", ReadOnly = true)]
    [Description("Runs the sequential local role pipeline. The default compact response contains the final plan, bounded candidates, scan status, and phase summaries; set detailLevel to full only to receive legacy subchat detail.")]
    public static Task<OrchestrationResponse> OrchestrateTask(
        YukiToolService service,
        [Description("Task to decompose and solve, up to 4,000 characters.")] string task,
        [Description("compact (default) or full for the legacy detailed result.")] string? detailLevel = "compact",
        CancellationToken cancellationToken = default) =>
        service.OrchestrateTaskPresentationAsync(task, detailLevel, cancellationToken);

    [McpServerTool(Name = "small_yuki_health", Title = "Check local health", ReadOnly = true)]
    [Description("Checks the local llama-server and LanceDB state without logging prompt contents.")]
    public static Task<HealthResult> Health(
        YukiToolService service,
        CancellationToken cancellationToken) =>
        service.HealthAsync(cancellationToken);
}
