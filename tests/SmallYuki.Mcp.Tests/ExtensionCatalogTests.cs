using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class ExtensionCatalogTests
{
    [Fact]
    public async Task Marketplace_package_is_inactive_until_enabled_and_reports_restart_required()
    {
        var root = CreateRoot();
        try
        {
            WritePackage(root, "sample-scenarios", "sample-check");
            var options = Options(root);
            var catalog = new ExtensionCatalog(options);

            var initial = Assert.Single(await catalog.ListAsync(CancellationToken.None), item => item.Id == "sample-scenarios");
            Assert.False(initial.IsEnabled);
            Assert.False(initial.IsActive);
            Assert.False(initial.RestartRequired);

            var change = await catalog.SetEnabledAsync("sample-scenarios", true, CancellationToken.None);
            var pending = Assert.Single(await catalog.ListAsync(CancellationToken.None), item => item.Id == "sample-scenarios");
            Assert.True(change.RestartRequired);
            Assert.True(pending.IsEnabled);
            Assert.False(pending.IsActive);
            Assert.True(pending.RestartRequired);
            Assert.Equal("restart-required", pending.Status);
            Assert.DoesNotContain(await catalog.ListEnabledToolsAsync(CancellationToken.None), item => item.ExtensionId == "sample-scenarios");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Startup_active_snapshot_does_not_change_when_desired_state_changes()
    {
        var root = CreateRoot();
        try
        {
            var options = Options(root);
            WritePackage(root, "sample-scenarios", "sample-check");
            var catalog = new ExtensionCatalog(options);
            await catalog.ListAsync(CancellationToken.None); // captures the process-start active snapshot
            await catalog.SetEnabledAsync("sample-scenarios", true, CancellationToken.None);
            Assert.DoesNotContain(await catalog.ListEnabledScenariosAsync(CancellationToken.None), item => item.Id == "sample-check");

            var restartCatalog = new ExtensionCatalog(options); // simulated restarted host captures desired enabled state
            Assert.Contains(await restartCatalog.ListEnabledScenariosAsync(CancellationToken.None), item => item.Id == "sample-check");
            await restartCatalog.SetEnabledAsync("sample-scenarios", false, CancellationToken.None);
            Assert.Contains(await restartCatalog.ListEnabledToolsAsync(CancellationToken.None), item => item.ExtensionId == "sample-scenarios");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Nested_symlink_and_invalid_manifest_are_isolated_with_safe_error_codes()
    {
        var root = CreateRoot();
        try
        {
            var options = Options(root);
            WritePackage(root, "bad-manifest", "bad-check", extra: ", \"unknown\": true");
            WritePackage(root, "linked-payload", "linked-check", integrityPath: "assets/payload.txt");
            var package = Path.Combine(options.DataPath, "extensions", "linked-payload");
            Directory.CreateDirectory(Path.Combine(package, "assets"));
            var target = Path.Combine(root, "payload.txt");
            await File.WriteAllTextAsync(target, "payload");
            File.CreateSymbolicLink(Path.Combine(package, "assets", "payload.txt"), target);

            var extensions = await new ExtensionCatalog(options).ListAsync(CancellationToken.None);

            Assert.Equal("extension_validation_failed", Assert.Single(extensions, item => item.Id == "bad-manifest").FailureReason);
            Assert.Equal("extension_link_not_allowed", Assert.Single(extensions, item => item.Id == "linked-payload").FailureReason);
            Assert.All(extensions.Where(item => item.Id is "bad-manifest" or "linked-payload"), item => Assert.False(item.IsActive));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void WritePackage(string root, string id, string scenarioId, string extra = "", string? integrityPath = null)
    {
        var directory = Path.Combine(root, "data", "extensions", id);
        Directory.CreateDirectory(directory);
        var files = integrityPath is null ? "{}" : $"{{ \"{integrityPath}\": \"{'0'}{new string('0', 63)}\" }}";
        File.WriteAllText(Path.Combine(directory, "extension.ts"),
            "export const extensionManifest = {\n" +
            $"  \"schemaVersion\": \"1\", \"id\": \"{id}\", \"name\": \"{id}\", \"version\": \"1.0.0\", \"description\": \"Local extension test.\",\n" +
            $"  \"integrity\": {{ \"algorithm\": \"sha256\", \"files\": {files} }},\n" +
            $"  \"scenarios\": [{{ \"id\": \"{scenarioId}\", \"title\": \"Check\", \"description\": \"Check supplied input.\", \"steps\": [\"analyze\", \"review\"] }}],\n" +
            $"  \"mcpTools\": [{{ \"id\": \"run\", \"title\": \"Run\", \"description\": \"Runs host scenario.\", \"kind\": \"task-scenario.run\", \"scenarioId\": \"{scenarioId}\" }}]{extra}\n" +
            "} as const;\n");
    }

    private static string CreateRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "small-yuki-extension-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static YukiOptions Options(string root) => new("http://127.0.0.1:8081/v1/", "test", Path.Combine(root, "data"), "test", 30, root, 16);
}
