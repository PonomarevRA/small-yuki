using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class ProjectWorkspaceServiceTests
{
    [Fact]
    public async Task Registered_project_and_its_chat_survive_service_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-project-{Guid.NewGuid():N}");
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        Directory.CreateDirectory(Path.Combine(workspace, "notes-app"));
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", data, "test", 30, workspace, 16);
            var projects = new ProjectWorkspaceService(options);
            var created = await projects.RegisterAppliedAppAsync(Applied("notes-app"), CancellationToken.None);
            await projects.AppendMessageAsync(created.Id, "user", "Добавь короткое описание", false, CancellationToken.None);

            var reloaded = new ProjectWorkspaceService(options);
            var loaded = await reloaded.FindAsync(created.Id, CancellationToken.None);

            Assert.NotNull(loaded);
            Assert.Equal("notes-app", loaded.Name);
            Assert.Single(loaded.Messages);
            Assert.Equal("Добавь короткое описание", loaded.Messages[0].Content);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Preview_only_resolves_safe_static_files_inside_registered_project()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-project-{Guid.NewGuid():N}");
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        var projectPath = Path.Combine(workspace, "notes-app");
        Directory.CreateDirectory(projectPath);
        await File.WriteAllTextAsync(Path.Combine(projectPath, "index.html"), "<h1>Local</h1>");
        await File.WriteAllTextAsync(Path.Combine(projectPath, ".env"), "secret");
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", data, "test", 30, workspace, 16);
            var projects = new ProjectWorkspaceService(options);
            var created = await projects.RegisterAppliedAppAsync(Applied("notes-app"), CancellationToken.None);

            var preview = await projects.ResolvePreviewAsync(created.Id, "index.html", CancellationToken.None);

            Assert.NotNull(preview);
            Assert.Equal("text/html; charset=utf-8", preview.ContentType);
            await Assert.ThrowsAsync<ArgumentException>(() => projects.ResolvePreviewAsync(created.Id, ".env", CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() => projects.ResolvePreviewAsync(created.Id, "../outside.html", CancellationToken.None));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static SimpleAppApplyResult Applied(string name) => new(
        "proposal",
        name,
        "notes",
        new WorkspaceFileApplyResult([], 0, 0, 0));
}
