namespace SmallYuki.Mcp;

/// <summary>
/// Chooses only known, read-only microtask kinds before the model is called. Unknown or unsafe requests return an
/// escalation packet; the router never lets model text grant tools, workspace access, or external MCP access.
/// </summary>
public static class DelegationRouter
{
    private static readonly IReadOnlyDictionary<string, (int InputLimit, int Tokens)> Routes =
        new Dictionary<string, (int, int)>(StringComparer.Ordinal)
        {
            ["summary"] = (TextLimits.SummaryMaximum, 480),
            ["extract"] = (TextLimits.ExtractionMaximum, 600),
            ["classify_issue"] = (12_000, 320),
            ["extract_acceptance_criteria"] = (12_000, 400),
            ["make_test_matrix"] = (12_000, 480),
            ["normalize_changelog"] = (12_000, 400),
            // Opt-in evidence review has an independent, compact protocol; legacy review remains unchanged.
            ["minimal_evidence_review"] = (12_000, 320),
            // Opt-in two-stage review. The caller retains the complete atomic execution path; there is no automatic
            // promotion from the one-pass legacy contract.
            ["review_diff_checklist_staged"] = (30_000, 320),
            // Review findings carry cited evidence and a reproducible path, so this one closed skill receives the
            // larger bounded output budget. It is still one local-model call only.
            ["review_diff_checklist"] = (12_000, 960)
        };

    /// <summary>Closed kinds the deterministic router can admit for one schema micro-skill call.</summary>
    public static IReadOnlySet<string> AcceptedKinds { get; } = Routes.Keys.ToHashSet(StringComparer.Ordinal);

    /// <summary>Validates the card without reading files, history, memory, or any external source.</summary>
    public static DelegationRoute Route(DelegationTaskCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var kind = card.Kind?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(kind) || !Routes.TryGetValue(kind, out var settings))
        {
            return Escalate(kind ?? "unknown", DelegationEscalationCode.UnsupportedKind, "Этот тип микро-задачи не поддерживается локальным router.");
        }

        if (string.IsNullOrWhiteSpace(card.Goal) || string.IsNullOrWhiteSpace(card.Expected))
        {
            return Escalate(kind, DelegationEscalationCode.MissingExpectedContract, "Нужны явная цель и ожидаемый формат результата.");
        }

        var input = card.Input ?? string.Empty;
        if (input.Length > settings.InputLimit)
        {
            return Escalate(kind, DelegationEscalationCode.InputLimit, $"Вход превышает лимит {settings.InputLimit} символов.");
        }

        return new DelegationRoute(kind, settings.InputLimit, settings.Tokens, "deterministic-router");
    }

    private static DelegationRoute Escalate(string kind, DelegationEscalationCode code, string reason) =>
        new(kind, 0, 0, "deterministic-router", code, reason);
}
