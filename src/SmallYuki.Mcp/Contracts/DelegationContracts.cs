using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmallYuki.Mcp;

/// <summary>Closed, caller-owned request for a bounded local delegation; it never carries implicit IDE context.</summary>
public sealed record DelegationTaskCard(
    string? Kind,
    string? Goal,
    string? Input,
    string? Expected,
    string? DecisionOwner = null,
    ReviewDiffOptions? Review = null);

/// <summary>Optional, closed controls for the review_diff_checklist micro-skill only.</summary>
public sealed record ReviewDiffOptions(
    IReadOnlyList<string>? Modes = null,
    IReadOnlyList<string>? Invariants = null,
    EvidenceGraphOptions? EvidenceGraph = null);

/// <summary>
/// Opt-in controls for the closed <c>minimal_evidence_review</c> protocol. They carry no source text and cannot
/// grant workspace, history, shell, network, or MCP access.
/// </summary>
public sealed record EvidenceGraphOptions(
    IReadOnlyList<string>? RiskGates = null,
    bool AllowContinuation = false,
    string? Continuation = null);

/// <summary>Caller-provided context only; the packer never discovers or reads a workspace file by itself.</summary>
public sealed record DelegationSnippet(string? Source, int? StartLine, int? EndLine, string? Content, string? ContextRole = null);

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
    SchemaInvalid,
    /// <summary>The local loopback model endpoint did not accept or finish the bounded request.</summary>
    ModelUnavailable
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
    string? EscalationReason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReviewSchemaDiagnostic? SchemaDiagnostic = null)
{
    public bool IsCompleted => EscalationCode is null;
}

/// <summary>
/// Safe diagnostic for a rejected <c>review_diff_checklist</c> response. It deliberately contains no model text,
/// prompt, source code, or filesystem detail. <see cref="FieldPath"/> uses RFC 6901; <c>$</c> denotes a lexical
/// or root-level violation.
/// </summary>
public sealed record ReviewSchemaDiagnostic(
    string Status,
    string FormatId,
    string Category,
    string FieldPath,
    string ResponseSha256);
