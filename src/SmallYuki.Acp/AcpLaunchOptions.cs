namespace SmallYuki.Acp;

/// <summary>Applies the ACP-specific workspace argument before the shared host options are constructed.</summary>
internal static class AcpLaunchOptions
{
    public static void Apply(string[] args)
    {
        string? workspace = null;
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (argument.StartsWith("--workspace=", StringComparison.Ordinal))
            {
                workspace = argument["--workspace=".Length..];
                continue;
            }

            if (argument == "--workspace" && index + 1 < args.Length)
            {
                workspace = args[++index];
                continue;
            }

            throw new ArgumentException("ACP accepts only --workspace <absolute-existing-directory>.");
        }

        if (!string.IsNullOrWhiteSpace(workspace))
        {
            Environment.SetEnvironmentVariable("SMALL_YUKI_WORKSPACE_ROOT", workspace);
        }
    }
}
