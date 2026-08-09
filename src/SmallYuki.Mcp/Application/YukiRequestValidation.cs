namespace SmallYuki.Mcp;

/// <summary>Input limits and supported task variants shared by immediate and queued operations.</summary>
internal static class YukiRequestValidation
{
    public static SummaryRequest Summary(string text, string detail)
    {
        var normalizedDetail = detail?.Trim();
        if (normalizedDetail is not ("brief" or "standard"))
        {
            throw new ArgumentException("detail must be brief or standard.", nameof(detail));
        }

        return new SummaryRequest(
            TextLimits.Require(text, nameof(text), TextLimits.SummaryMaximum),
            normalizedDetail,
            normalizedDetail == "brief" ? 220 : 480);
    }

    public static ExtractionRequest Extraction(string text, string kind)
    {
        var normalizedKind = kind?.Trim();
        if (normalizedKind is not ("tasks" or "events" or "contacts" or "facts"))
        {
            throw new ArgumentException("kind must be tasks, events, contacts, or facts.", nameof(kind));
        }

        return new ExtractionRequest(
            TextLimits.Require(text, nameof(text), TextLimits.ExtractionMaximum),
            normalizedKind);
    }
}

internal sealed record SummaryRequest(string Text, string Detail, int MaxTokens)
{
    public string ToModelInput() => $"Detail: {Detail}.\n\n{Text}";
}

internal sealed record ExtractionRequest(string Text, string Kind)
{
    public string ToModelInput() => $"Kind: {Kind}.\n\n{Text}";
}
