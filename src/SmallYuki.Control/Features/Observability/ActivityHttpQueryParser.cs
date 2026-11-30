using System.Globalization;

namespace SmallYuki.Control.Features.Observability;

/// <summary>Parses only the portable HTTP query grammar; old mini-chat parsing remains unchanged.</summary>
internal static class ActivityHttpQueryParser
{
    private static readonly HashSet<string> Keys = new(StringComparer.Ordinal)
    { "limit", "journalEpoch", "afterSequence", "beforeSequence", "sessionId", "operation", "q", "projectId" };

    /// <summary>Rejects duplicate/unknown keys, noncanonical integers and malformed Unicode before any event read.</summary>
    public static bool TryParse(HttpRequest request, out ActivityHttpQuery? result)
    {
        result = null;
        if (!JournalQueryValidation.ValidWireUnicode(request.QueryString.Value ?? "")) return false;
        var query = request.Query;
        foreach (var pair in query)
            if (!Keys.Contains(pair.Key) || pair.Value.Count != 1) return false;
        var limit = 100;
        if (query.TryGetValue("limit", out var limitText) &&
            (!int.TryParse(limitText.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out limit) ||
             limit is < 1 or > 100 || limit.ToString(CultureInfo.InvariantCulture) != limitText.ToString())) return false;
        var hasAfter = query.ContainsKey("afterSequence");
        var hasBefore = query.ContainsKey("beforeSequence");
        var hasEpoch = query.ContainsKey("journalEpoch");
        if (hasAfter && hasBefore || hasEpoch != (hasAfter || hasBefore)) return false;
        long? after = null;
        long? before = null;
        if (hasAfter) { if (!JournalQueryValidation.TrySequence(query["afterSequence"].ToString(), out var value)) return false; after = value; }
        if (hasBefore) { if (!JournalQueryValidation.TrySequence(query["beforeSequence"].ToString(), out var value)) return false; before = value; }
        var epoch = query["journalEpoch"].FirstOrDefault();
        if (hasEpoch && (string.IsNullOrEmpty(epoch) || !JournalQueryValidation.ValidScalars(epoch, 128))) return false;
        var session = Filter(query["sessionId"].FirstOrDefault());
        var operation = Filter(query["operation"].FirstOrDefault());
        var text = Filter(query["q"].FirstOrDefault());
        var project = Filter(query["projectId"].FirstOrDefault());
        if (!JournalQueryValidation.ValidScalars(session, 128) || !JournalQueryValidation.ValidScalars(operation, 128) || !JournalQueryValidation.ValidScalars(project, 128) || !JournalQueryValidation.ValidScalars(text, 512)) return false;
        result = new(limit, epoch, after, before, session, operation, text, project);
        return true;
    }

    private static string? Filter(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
