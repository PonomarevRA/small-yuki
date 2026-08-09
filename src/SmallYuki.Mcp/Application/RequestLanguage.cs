namespace SmallYuki.Mcp;

/// <summary>Provides a bounded language hint without translating or interpreting the user's request.</summary>
public static class RequestLanguage
{
    /// <summary>Returns a prompt fragment that keeps the response in the request's primary writing system.</summary>
    public static string ResponseInstruction(string request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request);

        var cyrillic = request.Count(character => character is >= '\u0400' and <= '\u04ff');
        var latin = request.Count(character => character is >= 'A' and <= 'Z' or >= 'a' and <= 'z');

        if (cyrillic > latin)
        {
            return "Respond entirely in Russian, matching the user's request. Do not switch languages.";
        }

        if (latin > cyrillic)
        {
            return "Respond entirely in English, matching the user's request. Do not switch languages.";
        }

        return "Respond entirely in the same natural language as the user's request. Do not switch languages.";
    }
}
