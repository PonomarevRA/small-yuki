using System.Text.Json;

namespace SmallYuki.Mcp;

public sealed class YukiToolService(LlamaServerClient llama, LanceMemoryStore memory, LocalPolicyStore policy, LocalFileReader fileReader, WorkspaceFileWriter fileWriter, LocalModelTaskQueue tasks, InteractionHistoryStore history, TaskOrchestrationService orchestration, ApprovedMcpClientManager externalMcp, SimpleAppBuilder simpleApps)
{
    public async Task<SummaryResult> SummarizeAsync(string text, string detail, CancellationToken cancellationToken)
    {
        await policy.EnsureEnabledAsync(YukiCapability.Summarize, cancellationToken);
        var request = YukiRequestValidation.Summary(text, detail);

        var result = await llama.CompleteAsync(
            YukiPromptCatalog.WithRequestLanguage(YukiPromptCatalog.SummaryInstruction, request.Text),
            request.ToModelInput(),
            request.MaxTokens,
            cancellationToken,
            ModelRequestKind.Summary);

        await AppendHistoryAsync("summary", request.Text, result.Content, cancellationToken, result.IsTruncated);
        return new SummaryResult(result.Content, result.Usage);
    }

    public async Task<ExtractionResult> ExtractAsync(string text, string kind, CancellationToken cancellationToken)
    {
        await policy.EnsureEnabledAsync(YukiCapability.Extract, cancellationToken);
        var request = YukiRequestValidation.Extraction(text, kind);

        var initialResult = await llama.CompleteAsync(
            YukiPromptCatalog.ExtractionInstruction(request.Kind),
            request.ToModelInput(),
            600,
            cancellationToken,
            ModelRequestKind.Extraction);

        if (ExtractionSchemas.TryValidate(initialResult.Content, initialResult.IsTruncated, out var initialItems, out _))
        {
            await AppendHistoryAsync($"extract:{request.Kind}", request.Text, initialItems.GetRawText(), cancellationToken);
            return new ExtractionResult(initialItems, initialResult.Usage);
        }

        // Exactly one repair generation is permitted, and only after a completed response fails parsing, schema,
        // or truncation validation. Exceptions from either model request intentionally propagate without retrying.
        var repairedResult = await llama.CompleteAsync(
            YukiPromptCatalog.ExtractionRepairInstruction(request.Kind),
            request.ToModelInput(),
            600,
            cancellationToken,
            ModelRequestKind.Extraction);

        if (ExtractionSchemas.TryValidate(repairedResult.Content, repairedResult.IsTruncated, out var repairedItems, out var diagnosticCode))
        {
            await AppendHistoryAsync($"extract:{request.Kind}", request.Text, repairedItems.GetRawText(), cancellationToken);
            return new ExtractionResult(repairedItems, repairedResult.Usage);
        }

        return new ExtractionResult(
            ExtractionSchemas.EmptyItems(),
            repairedResult.Usage,
            new ExtractionDiagnostic(diagnosticCode, "repair", Guid.NewGuid().ToString("N"), RepairAttempted: true));
    }

    public async Task<MemoryItem> RememberAsync(string kind, string title, string content, string[]? tags, string? source, CancellationToken cancellationToken)
    {
        await policy.EnsureEnabledAsync(YukiCapability.MemoryWrite, cancellationToken);
        if (kind is not ("note" or "decision" or "constraint" or "handoff"))
        {
            throw new ArgumentException("kind must be note, decision, constraint, or handoff.", nameof(kind));
        }

        return await memory.RememberAsync(new MemoryWrite(kind, title, content, tags, source), cancellationToken);
    }

    /// <summary>Imports only content supplied in this request after the caller has explicitly approved the write.</summary>
    public async Task<KnowledgeImportResult> ImportKnowledgeAsync(KnowledgeImport input, CancellationToken cancellationToken)
    {
        await policy.EnsureEnabledAsync(YukiCapability.MemoryWrite, cancellationToken);
        return await memory.ImportKnowledgeAsync(input, cancellationToken);
    }

    public async Task<IReadOnlyList<MemorySearchHit>> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        await policy.EnsureEnabledAsync(YukiCapability.Search, cancellationToken);
        return await memory.SearchAsync(query, limit, cancellationToken);
    }

    public Task<LocalFileContent> ReadLocalFileAsync(string path, CancellationToken cancellationToken) =>
        fileReader.ReadAsync(path, cancellationToken);

    /// <summary>Applies a caller-approved workspace batch and stores only its metadata in interaction history.</summary>
    public async Task<WorkspaceFileApplyResult> ApplyWorkspaceFilesAsync(WorkspaceFileBatch batch, CancellationToken cancellationToken)
    {
        var result = await fileWriter.ApplyAsync(batch, cancellationToken);
        var manifest = JsonSerializer.Serialize(result.Files);
        await AppendHistoryAsync("apply_workspace_files", manifest, JsonSerializer.Serialize(result), cancellationToken);
        return result;
    }

    /// <summary>Creates a deterministic static-web preview; this does not call the model or write files.</summary>
    public SimpleAppProposal ProposeSimpleApp(SimpleAppProposalRequest request) => simpleApps.Propose(request);

    /// <summary>Consumes one approved static-web preview and delegates its fixed files to the workspace writer.</summary>
    public Task<SimpleAppApplyResult> ApplySimpleAppPlanAsync(SimpleAppApplyRequest request, CancellationToken cancellationToken) =>
        simpleApps.ApplyAsync(request, cancellationToken);

    public async Task<QueuedTaskResult> EnqueueSummaryAsync(string text, string detail, CancellationToken cancellationToken)
    {
        await policy.EnsureEnabledAsync(YukiCapability.Summarize, cancellationToken);
        var request = YukiRequestValidation.Summary(text, detail);

        return tasks.EnqueueSummary(workerCancellationToken => SummarizeAsync(request.Text, request.Detail, workerCancellationToken));
    }

    public QueuedTaskResult GetQueuedTask(string id) => tasks.Get(id);

    /// <summary>Lists only tools allowed in the local MCP client configuration; this never invokes them.</summary>
    public Task<IReadOnlyList<ApprovedMcpTool>> ListApprovedMcpToolsAsync(CancellationToken cancellationToken) =>
        externalMcp.ListToolsAsync(cancellationToken);

    public Task<McpClientStatus> GetMcpClientStatusAsync(CancellationToken cancellationToken) =>
        externalMcp.GetStatusAsync(cancellationToken);

    /// <summary>Runs a caller-approved MCP request. Model orchestration cannot call this method.</summary>
    public Task<ApprovedMcpToolResult> CallApprovedMcpToolAsync(ApprovedMcpToolCall request, CancellationToken cancellationToken) =>
        externalMcp.CallApprovedToolAsync(request, cancellationToken);

    /// <summary>Runs Scout twice before planning, drafting, and critiquing a complex local task.</summary>
    public Task<OrchestrationResult> OrchestrateTaskAsync(string task, CancellationToken cancellationToken) =>
        orchestration.RunAsync(task, cancellationToken);

    /// <summary>Returns the compact default orchestration projection or an explicitly requested full legacy result.</summary>
    public Task<OrchestrationResponse> OrchestrateTaskPresentationAsync(
        string task,
        string? detailLevel,
        CancellationToken cancellationToken) =>
        orchestration.RunForDisplayAsync(task, ParseDetailLevel(detailLevel), cancellationToken);

    private async Task AppendHistoryAsync(string operation, string input, string output, CancellationToken cancellationToken, bool outputMayBeTruncated = false)
    {
        if ((await policy.GetAsync(cancellationToken)).IsEnabled(YukiCapability.HistoryWrite))
        {
            await history.AppendAsync(operation, input, output, cancellationToken, outputMayBeTruncated);
        }
    }

    public async Task<HealthResult> HealthAsync(CancellationToken cancellationToken) =>
        new(await llama.IsHealthyAsync(cancellationToken), await memory.CountAsync(cancellationToken), llama.QueueStatus, tasks.Status);

    private static OrchestrationDetailLevel ParseDetailLevel(string? detailLevel)
    {
        if (string.IsNullOrWhiteSpace(detailLevel) || string.Equals(detailLevel, "compact", StringComparison.OrdinalIgnoreCase))
        {
            return OrchestrationDetailLevel.Compact;
        }

        if (string.Equals(detailLevel, "full", StringComparison.OrdinalIgnoreCase))
        {
            return OrchestrationDetailLevel.Full;
        }

        throw new ArgumentException("detailLevel must be compact or full.", nameof(detailLevel));
    }
}
