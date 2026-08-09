namespace SmallYuki.Mcp;

/// <summary>Applies the standalone MCP workspace argument before shared host options are constructed.</summary>
internal static class McpLaunchOptions
{
    private const string InvalidArgumentsMessage =
        "MCP accepts zero arguments or exactly one --workspace <absolute-existing-directory> argument.";

    public static void Apply(string[] args)
    {
        var workspace = ParseWorkspace(args);
        if (workspace is not null)
        {
            Environment.SetEnvironmentVariable("SMALL_YUKI_WORKSPACE_ROOT", workspace);
        }
    }

    internal static string? ParseWorkspace(string[] args)
    {
        if (args.Length == 0)
        {
            return null;
        }

        if (args.Length == 1 && args[0].StartsWith("--workspace=", StringComparison.Ordinal))
        {
            return RequireWorkspaceValue(args[0]["--workspace=".Length..]);
        }

        if (args.Length == 2 && args[0] == "--workspace")
        {
            return RequireWorkspaceValue(args[1]);
        }

        throw new ArgumentException(InvalidArgumentsMessage);
    }

    private static string RequireWorkspaceValue(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith("-", StringComparison.Ordinal))
        {
            throw new ArgumentException(InvalidArgumentsMessage);
        }

        return value;
    }
}
