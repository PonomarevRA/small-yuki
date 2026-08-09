namespace SmallYuki.Mcp;

public static class TextLimits
{
    public const int SummaryMaximum = 24_000;
    public const int ExtractionMaximum = 20_000;
    public const int SearchMaximum = 1_000;
    public const int FileReadMaximumBytes = 100_000;
    public const int WorkspaceFileWriteMaximumBytes = 100_000;
    public const int WorkspaceFileWriteMaximumFiles = 32;
    public const int WorkspaceFileWriteMaximumTotalBytes = 500_000;
    public const int WorkspaceFilePathMaximum = 240;

    public static string Require(string? value, string name, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{name} must not be empty.", name);
        }

        if (value.Length > maximum)
        {
            throw new ArgumentException($"{name} must be at most {maximum} characters.", name);
        }

        return value.Trim();
    }
}
