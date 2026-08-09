namespace SmallYuki.Mcp.Tests;

public sealed class McpLaunchOptionsTests
{
    private static readonly object EnvironmentGate = new();

    [Fact]
    public void ParseWorkspace_AllowsNoArguments()
    {
        Assert.Null(McpLaunchOptions.ParseWorkspace([]));
    }

    [Fact]
    public void Apply_NoArgumentsPreservesEnvironmentWorkspace()
    {
        const string workspace = "/private/tmp/yuki-environment-workspace";
        WithWorkspaceRoot(workspace, () =>
        {
            McpLaunchOptions.Apply([]);

            Assert.Equal(workspace, Environment.GetEnvironmentVariable("SMALL_YUKI_WORKSPACE_ROOT"));
        });
    }

    [Theory]
    [InlineData("--workspace", "/private/tmp/yuki-workspace")]
    [InlineData("--workspace=/private/tmp/yuki-workspace")]
    public void ParseWorkspace_AcceptsOneWorkspaceArgument(params string[] args)
    {
        Assert.Equal("/private/tmp/yuki-workspace", McpLaunchOptions.ParseWorkspace(args));
    }

    [Theory]
    [InlineData("--workspace")]
    [InlineData("--workspace=")]
    [InlineData("--workspace", "--workspace")]
    [InlineData("--workspace", "/private/tmp/one", "--workspace", "/private/tmp/two")]
    [InlineData("--unknown")]
    public void ParseWorkspace_RejectsMalformedOrDuplicateArguments(params string[] args)
    {
        var error = Assert.Throws<ArgumentException>(() => McpLaunchOptions.ParseWorkspace(args));

        Assert.Equal(
            "MCP accepts zero arguments or exactly one --workspace <absolute-existing-directory> argument.",
            error.Message);
    }

    [Fact]
    public void Apply_ExplicitWorkspaceOverridesEnvironmentBeforeYukiOptionsConstruction()
    {
        var environmentWorkspace = CreateTemporaryDirectory();
        var argumentWorkspace = CreateTemporaryDirectory();
        try
        {
            WithWorkspaceRoot(environmentWorkspace, () =>
            {
                McpLaunchOptions.Apply(["--workspace", argumentWorkspace]);

                var options = YukiOptions.FromEnvironment();

                Assert.Equal(YukiOptions.NormalizeWorkspaceRoot(argumentWorkspace), options.WorkspaceRoot);
            });
        }
        finally
        {
            Directory.Delete(environmentWorkspace, recursive: true);
            Directory.Delete(argumentWorkspace, recursive: true);
        }
    }

    private static void WithWorkspaceRoot(string? workspaceRoot, Action action)
    {
        lock (EnvironmentGate)
        {
            const string name = "SMALL_YUKI_WORKSPACE_ROOT";
            var original = Environment.GetEnvironmentVariable(name);
            try
            {
                Environment.SetEnvironmentVariable(name, workspaceRoot);
                action();
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, original);
            }
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var root = Path.Combine("/private/tmp", $"small-yuki-mcp-launch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }
}
