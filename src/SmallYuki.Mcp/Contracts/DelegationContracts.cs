using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Closed, caller-owned request for a bounded local delegation; it never carries implicit IDE context.</summary>
public sealed record DelegationTaskCard(
    string? Kind,
    string? Goal,
    string? Input,
    string? Expected,
    string? DecisionOwner = null);

/// <summary>Caller-provided context only; the packer never discovers or reads a workspace file by itself.</summary>
public sealed record DelegationSnippet(string? Source, int? StartLine, int? EndLine, string? Content);

/// <summary>Stable reference retained after deduplication and bounded truncation of explicit context.</summary>
public sealed record DelegationEvidenceRef(string Source, int? StartLine, int? EndLine, int Characters, string Sha256);

/// <summary>Deterministically packed context and its visible evidence map.</summary>
public sealed record DelegationContextPack(string Content, IReadOnlyList<DelegationEvidenceRef> Evidence, bool WasTruncated);

/// <summary>Machine-readable reason why a task was not sent to the local model.</summary>
public enum DelegationEscalationCode
{
    UnsupportedKind,
    InputLimit,
    MissingExpectedContract,
    UnsafeRequest,
    SchemaInvalid
}

/// <summary>Deterministic route selected before a local-model request is allowed.</summary>
public sealed record DelegationRoute(
    string Kind,
    int InputLimit,
    int MaximumTokens,
    string Provenance,
    DelegationEscalationCode? EscalationCode = null,
    string? EscalationReason = null)
{
    public bool IsAccepted => EscalationCode is null;
}

/// <summary>
/// Closed request for a schema micro-skill. Context is supplied by the caller as snippets; this contract cannot
/// express a file path, a search query, or a tool invocation.
/// </summary>
public sealed record SchemaMicroSkillRequest(DelegationTaskCard Task, IReadOnlyList<DelegationSnippet>? Snippets = null);

/// <summary>
/// Result of one schema micro-skill attempt. <see cref="Output"/> is present only after strict validation against
/// the code-owned schema for <see cref="Kind"/>; invalid model JSON is returned as an escalation instead.
/// </summary>
public sealed record SchemaMicroSkillResult(
    string Kind,
    JsonElement? Output,
    IReadOnlyList<DelegationEvidenceRef> Evidence,
    string Provenance,
    DelegationEscalationCode? EscalationCode = null,
    string? EscalationReason = null)
{
    public bool IsCompleted => EscalationCode is null;
}
