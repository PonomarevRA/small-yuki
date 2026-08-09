namespace SmallYuki.Mcp;

/// <summary>Deterministic, metadata-only map prepared before a weak local model sees a code task.</summary>
public sealed record WorkspaceFileCandidate(string Path, string Extension, long Bytes, int Relevance);

/// <summary>Output of a role-isolated local task run. Each phase is an independent virtual subchat.</summary>
public sealed record OrchestrationPhase(
    string Role,
    string Purpose,
    string Output,
    bool IsTruncated = false,
    string? FinishReason = null);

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
    OrchestrationScanStatus ScanStatus = OrchestrationScanStatus.NotRequested);
