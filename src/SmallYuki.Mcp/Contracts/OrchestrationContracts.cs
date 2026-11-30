namespace SmallYuki.Mcp;

/// <summary>Deterministic, metadata-only map prepared before a weak local model sees a code task.</summary>
public sealed record WorkspaceFileCandidate(string Path, string Extension, long Bytes, int Relevance);

/// <summary>Output of a role-isolated local task run. Each phase is an independent virtual subchat.</summary>
public sealed record OrchestrationPhase(
    string Role,
    string Purpose,
    string Output,
    bool IsTruncated = false,
    string? FinishReason = null,
    CompletionStatus CompletionStatus = CompletionStatus.Complete,
    int ContinuationCount = 0,
    int ContinuationCap = 0,
    bool NoProgressDetected = false);

/// <summary>Bounded local-model capability and complexity decision shown before task execution.</summary>
public sealed record TaskScopeDecision(
    bool IsComplex,
    bool IsWithinLocalCapability,
    string Decision,
    string? EscalationReason = null);

/// <summary>One required decomposition question and its evidence-bound answer or stated information gap.</summary>
public sealed record TaskClarificationQuestion(int Number, string Question, string Answer);

/// <summary>A role in the sequential local pipeline and its explicitly bounded responsibility.</summary>
public sealed record TaskRoleAssignment(int Sequence, string Role, string Duties);

/// <summary>
/// Transparent, non-private task decomposition. It records scope, the six required questions, and role ownership;
/// it is not a representation of hidden model reasoning.
/// </summary>
public sealed record TaskDecomposition(
    TaskScopeDecision Scope,
    IReadOnlyList<TaskClarificationQuestion> ClarificationQuestions,
    IReadOnlyList<TaskRoleAssignment> RoleAssignments,
    bool IsEscalated);

/// <summary>Caller-selected display detail for a completed orchestration run.</summary>
public enum OrchestrationDetailLevel
{
    Compact,
    Full
}

/// <summary>Safe public status of the bounded workspace scout; no value includes a host filesystem path.</summary>
public enum OrchestrationScanStatus
{
    NotRequested,
    NotCodeTask,
    Completed,
    CompletedWithSkippedEntries,
    EntryLimitReached,
    CandidateLimitReached,
    WorkspaceUnavailable
}

/// <summary>Content-free presentation of one completed role phase.</summary>
public sealed record OrchestrationPhaseSummary(
    string Role,
    string Purpose,
    bool IsTruncated,
    string? FinishReason);

/// <summary>Append-only chat/API metadata for a host-assembled completion. Status is never inferred by the client.</summary>
public sealed record CompletionMetadata(
    string Status,
    string Message,
    bool IsTruncated,
    string? FinishReason,
    int ContinuationsUsed,
    int ContinuationCap,
    bool ContinuationLimitReached,
    bool NoProgressDetected)
{
    public static CompletionMetadata From(OrchestrationResult result) => new(
        result.CompletionStatus.ToString().ToLowerInvariant(),
        MessageFor(result.CompletionStatus, result.ContinuationLimitReached, result.NoProgressDetected),
        result.IsTruncated,
        result.FinishReason,
        result.ContinuationsUsed,
        result.ContinuationCap,
        result.ContinuationLimitReached,
        result.NoProgressDetected);

    /// <summary>
    /// Converts a prompt-skill completion receipt without inferring state from its visible text.
    /// </summary>
    /// <param name="result">Host-assembled text and authoritative runtime terminal state.</param>
    /// <returns>Content-free metadata for the chat response.</returns>
    public static CompletionMetadata From(CompletionAssembly result) => new(
        result.Status.ToString().ToLowerInvariant(),
        MessageFor(result.Status, result.ContinuationLimitReached, result.NoProgressDetected),
        result.Status != CompletionStatus.Complete, result.FinishReason, result.ContinuationsUsed,
        result.ContinuationCap, result.ContinuationLimitReached, result.NoProgressDetected);

    private static string MessageFor(CompletionStatus status, bool limitReached, bool noProgress) =>
        status switch
        {
            CompletionStatus.Complete => "Ответ собран полностью.",
            CompletionStatus.Partial when limitReached => "Генерация остановлена после всех разрешённых продолжений. Видимый результат сохранён как частичный.",
            CompletionStatus.Partial => "Генерация остановлена по лимиту ответа. Видимый результат может быть неполным.",
            CompletionStatus.Interrupted when noProgress => "Продолжение не добавило нового текста. Видимый результат сохранён как неполный.",
            _ => "Генерация была прервана. Видимый результат сохранён как неполный."
        };
}

/// <summary>Default bounded projection of a completed orchestration run.</summary>
public sealed record CompactOrchestrationResult(
    string FinalAnswer,
    string Plan,
    IReadOnlyList<string> RisksOrGaps,
    IReadOnlyList<WorkspaceFileCandidate> Candidates,
    IReadOnlyList<OrchestrationPhaseSummary> PhaseSummaries,
    bool IsTruncated,
    string? FinishReason,
    OrchestrationScanStatus ScanStatus);

/// <summary>
/// Presentation returned to callers. Compact is the default and cannot contain role output; full is an explicit
/// legacy mode that preserves the existing detailed execution artifact.
/// </summary>
public sealed record OrchestrationResponse(
    OrchestrationDetailLevel DetailLevel,
    CompactOrchestrationResult? Compact,
    OrchestrationResult? Full)
{
    public static OrchestrationResponse FromCompact(CompactOrchestrationResult compact) =>
        new(OrchestrationDetailLevel.Compact, compact, null);

    public static OrchestrationResponse FromFull(OrchestrationResult full) =>
        new(OrchestrationDetailLevel.Full, null, full);
}

/// <summary>Final answer plus traceable role outputs for a complex local task.</summary>
public sealed record OrchestrationResult(
    string TaskId,
    bool CodeTask,
    IReadOnlyList<WorkspaceFileCandidate> FileMap,
    IReadOnlyList<OrchestrationPhase> Subchats,
    string FinalAnswer,
    bool IsTruncated = false,
    string? FinishReason = null,
    TaskDecomposition? Decomposition = null,
    IReadOnlyList<ChatAttachment>? Attachments = null,
    OrchestrationScanStatus ScanStatus = OrchestrationScanStatus.NotRequested,
    int ContinuationsUsed = 0,
    bool ContinuationLimitReached = false,
    CompletionStatus CompletionStatus = CompletionStatus.Complete,
    int ContinuationCap = 0,
    bool NoProgressDetected = false,
    IReadOnlyList<ContextChunk>? ContextChunks = null,
    ContextOmission? ContextOmission = null);

/// <summary>Host-owned lifecycle of a visible normal-chat task run; it never represents an agent identity.</summary>
public enum TaskRunStatus { Queued, Running, Complete, Partial, Failed }

/// <summary>One deterministic work unit. Text is caller-visible input, not model reasoning or a prompt.</summary>
public sealed record WorkPlanUnit(string Id, string Title, string Status);

/// <summary>
/// Content-free lifecycle event for polling. Stage identifiers and labels are host-owned fixed vocabulary; event
/// details never contain prompts, caller source, snippets, filesystem paths, or raw model output.
/// </summary>
public sealed record TaskRunEvent(
    long Sequence,
    DateTimeOffset At,
    string Kind,
    string Status,
    string? StageId = null,
    string? StageLabel = null);

/// <summary>Explicit coverage accounting. A run cannot report complete while any planned unit is omitted.</summary>
public sealed record TaskRunCoverage(int Planned, int Completed, int Omitted, bool IsExhaustive);

/// <summary>Safe snapshot for Control polling; the final answer is deliberately never included here.</summary>
public sealed record TaskRunSnapshot(
    string Id,
    TaskRunStatus Status,
    IReadOnlyList<WorkPlanUnit> WorkPlan,
    IReadOnlyList<TaskRunEvent> Events,
    TaskRunCoverage Coverage,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool HasResult = false);

/// <summary>
/// Versioned, content-free progress view for browsers and other Control clients. It is deliberately separate from
/// <see cref="TaskRunSnapshot"/> so the internal enum and caller-visible work-plan titles never become a wire
/// compatibility or disclosure boundary.
/// </summary>
public sealed record TaskRunProgressSnapshot(
    string FormatId,
    string Id,
    string Status,
    IReadOnlyList<TaskRunProgressStage> Stages,
    TaskRunProgressCoverage Coverage,
    IReadOnlyList<TaskRunProgressArtifact> Artifacts,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long LatestSequence);

/// <summary>Host-owned stage state. Labels are from a fixed vocabulary, never from a request, prompt, or model output.</summary>
public sealed record TaskRunProgressStage(string Id, string Label, string Status);

/// <summary>Compact accounting projected with each progress update.</summary>
public sealed record TaskRunProgressCoverage(int Planned, int Completed, int Omitted);

/// <summary>
/// Metadata for a caller-visible result becoming available. It is not the result body and it never includes a
/// token, file name, path, prompt, raw model response, or hidden reasoning.
/// </summary>
public sealed record TaskRunProgressArtifact(string Id, string Kind, string Label, string Status, string? StageId = null);

/// <summary>One replayable progress transition for <c>task-run-progress/v1</c>.</summary>
public sealed record TaskRunProgressUpdate(
    string FormatId,
    long Sequence,
    DateTimeOffset At,
    string Kind,
    string Status,
    TaskRunProgressStage? Stage,
    TaskRunProgressCoverage Coverage,
    IReadOnlyList<TaskRunProgressArtifact> Artifacts);

/// <summary>
/// Admits the creating same-origin Control client to poll one in-memory run. The key is never persisted, logged,
/// included in events, or placed in a URL; clients retain it in session-scoped browser storage only.
/// </summary>
public sealed record TaskRunAdmission(TaskRunSnapshot Run, string CapabilityKey, string? ChatId = null);

/// <summary>
/// The completed, caller-visible chat artifact for one admitted run. It remains process-local and is available
/// only from the capability-key protected result endpoint; lifecycle events must never carry model output.
/// </summary>
public sealed record TaskRunChatArtifact(
    string Message,
    IReadOnlyList<OrchestrationPhase> Subchats,
    bool IsTruncated,
    string? FinishReason,
    TaskDecomposition? Decomposition,
    string ChatId,
    ChatContextBudget? Context,
    ResponseTruncation? Truncation,
    IReadOnlyList<ChatAttachment>? Attachments,
    CompletionMetadata? Completion,
    WorkspaceProjectContextSummary? WorkspaceProject = null);

/// <summary>Host-confirmed lifecycle update emitted by a fixed declarative scenario, never model reasoning.</summary>
public sealed record TaskScenarioProgress(string StageId, string StageLabel, bool Started, CompletionStatus? CompletionStatus = null);

/// <summary>Stable, code-owned vocabulary for execution-progress/v1 displays.</summary>
public static class ExecutionProgressLabels
{
    public static string ScenarioStage(string step) => step switch
    {
        "analyze" => "Analysis",
        "plan" => "Planning",
        "draft" => "Drafting",
        "review" => "Review",
        "summarize" => "Summary",
        "test" => "Verification",
        "decide" => "Decision",
        _ => "Scenario stage"
    };

    public const string CorrectiveReview = "Corrective review";

    public static string WorkUnit(int position) => $"Work item {position}";
}

/// <summary>Capability-protected async MCP execution state; no model or caller text is included.</summary>
public enum ScenarioExecutionStatus { Queued, Running, Complete, Partial, Failed }

/// <summary>Code-owned stage status exposed to MCP polling clients.</summary>
public sealed record ScenarioExecutionStage(string Id, string Label, string Status);

/// <summary>Content-free execution event used by the execution-progress/v1 MCP contract.</summary>
public sealed record ScenarioExecutionEvent(
    long Sequence,
    DateTimeOffset At,
    string Kind,
    string Status,
    string? StageId = null,
    string? StageLabel = null);

/// <summary>Safe, bounded progress projection for an asynchronously started scenario.</summary>
public sealed record ScenarioExecutionProgress(
    string Id,
    ScenarioExecutionStatus Status,
    IReadOnlyList<ScenarioExecutionStage> Stages,
    IReadOnlyList<ScenarioExecutionEvent> Events,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Capability issued only to the MCP caller that started an in-process scenario execution.</summary>
public sealed record ScenarioExecutionAdmission(ScenarioExecutionProgress Execution, string CapabilityKey);

/// <summary>Safe read result for progress polling; an invalid capability is deliberately indistinguishable from absence.</summary>
public sealed record ScenarioExecutionProgressRead(bool Found, ScenarioExecutionProgress? Execution);

/// <summary>
/// Final caller-visible artifact allowed through the async execution-result boundary. Stage artifacts are purposely
/// excluded: callers can observe code-owned lifecycle while the final answer remains the only model-derived text.
/// </summary>
public sealed record ScenarioExecutionArtifact(
    string FinalAnswer,
    CompletionStatus CompletionStatus,
    bool IsTruncated,
    string? FinishReason,
    int ContinuationsUsed,
    int ContinuationCap,
    bool ContinuationLimitReached);

/// <summary>
/// Safe read result for the final scenario artifact. The artifact is available only after completion and is never
/// duplicated into the progress snapshot or events.
/// </summary>
public sealed record ScenarioExecutionResultRead(bool Found, ScenarioExecutionStatus? Status, ScenarioExecutionArtifact? Result);

/// <summary>Host-confirmed lifecycle of one structured normal-chat work unit.</summary>
public sealed record StructuredCoverageProgress(string UnitId, bool Started, CompletionStatus? CompletionStatus = null);

/// <summary>
/// Host-confirmed lifecycle update for the normal orchestration pipeline. It deliberately identifies a fixed
/// pipeline stage rather than exposing a model thought, prompt, or generated phase text.
/// </summary>
public sealed record OrchestrationProgress(string StageId, string StageLabel, bool Started, CompletionStatus? CompletionStatus = null);
