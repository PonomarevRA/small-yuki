namespace SmallYuki.Mcp;

/// <summary>Explicit non-clinical conversation modes. They are not diagnosis or treatment modes.</summary>
public enum WellbeingMode
{
    CheckIn,
    Reflection,
    NextStep,
    SmallTalk
}

/// <summary>Caller-owned text for one opt-in wellbeing conversation. It is never persisted by this request.</summary>
public sealed record WellbeingConversationRequest(WellbeingMode Mode, string Message, bool Consent);

/// <summary>Result of the deterministic gate or a single bounded local-model response.</summary>
public sealed record WellbeingConversationResult(
    WellbeingMode Mode,
    bool Allowed,
    string Response,
    string? Escalation = null);

/// <summary>A short user-approved interaction artifact. It must never contain a chat transcript or model response.</summary>
public sealed record WellbeingArtifactWrite(WellbeingMode Mode, string Title, string Note);

/// <summary>Project-scoped compact artifact stored in the separate wellbeing LanceDB table.</summary>
public sealed record WellbeingArtifact(string Id, string ProjectId, WellbeingMode Mode, string Title, string Note, DateTimeOffset CreatedAt);
