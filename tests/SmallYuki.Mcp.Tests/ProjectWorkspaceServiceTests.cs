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
    public async Task Completed_project_chat_turn_is_persisted_as_an_ordered_pair()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-project-pair-{Guid.NewGuid():N}");
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        Directory.CreateDirectory(Path.Combine(workspace, "notes-app"));
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", data, "test", 30, workspace, 16);
            var projects = new ProjectWorkspaceService(options);
            var created = await projects.RegisterAppliedAppAsync(Applied("notes-app"), CancellationToken.None);

            await projects.AppendExchangeAsync(created.Id, "Проверь разметку", "Проверка завершена.", true, CancellationToken.None);
            var reloaded = await new ProjectWorkspaceService(options).FindAsync(created.Id, CancellationToken.None);

            Assert.NotNull(reloaded);
            Assert.Equal(["user", "assistant"], reloaded.Messages.Select(message => message.Role));
            Assert.Equal(["Проверь разметку", "Проверка завершена."], reloaded.Messages.Select(message => message.Content));
            Assert.True(reloaded.Messages[1].WasTruncated);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Partial_project_exchange_persists_the_typed_completion_reason_without_guessing()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-project-completion-{Guid.NewGuid():N}");
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        Directory.CreateDirectory(Path.Combine(workspace, "notes-app"));
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", data, "test", 30, workspace, 16);
            var projects = new ProjectWorkspaceService(options);
            var created = await projects.RegisterAppliedAppAsync(Applied("notes-app"), CancellationToken.None);
            var completion = new CompletionMetadata(
                "partial",
                "Генерация остановлена после всех разрешённых продолжений. Видимый результат сохранён как частичный.",
                true,
                "length",
                1,
                1,
                true,
                false);

            await projects.AppendExchangeAsync(
                created.Id,
                "Составь план",
                "Первая часть\n\nВторая часть",
                true,
                CancellationToken.None,
                "length",
                completion);
            var reloaded = await new ProjectWorkspaceService(options).FindAsync(created.Id, CancellationToken.None);

            var assistant = Assert.Single(reloaded!.Messages, message => message.Role == "assistant");
            Assert.True(assistant.WasTruncated);
            Assert.Equal("length", assistant.FinishReason);
            Assert.Equal(completion, assistant.Completion);
            Assert.True(assistant.Completion!.ContinuationLimitReached);
            Assert.False(assistant.Completion.NoProgressDetected);
            Assert.Equal("Генерация остановлена после всех разрешённых продолжений. Видимый результат сохранён как частичный.", assistant.Completion.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Failed_exchange_validation_leaves_the_project_chat_unchanged()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-project-failed-exchange-{Guid.NewGuid():N}");
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        Directory.CreateDirectory(Path.Combine(workspace, "notes-app"));
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", data, "test", 30, workspace, 16);
            var projects = new ProjectWorkspaceService(options);
            var created = await projects.RegisterAppliedAppAsync(Applied("notes-app"), CancellationToken.None);

            await Assert.ThrowsAsync<ArgumentException>(() => projects.AppendExchangeAsync(
                created.Id, "Проверь разметку", "   ", false, CancellationToken.None));

            var reloaded = await new ProjectWorkspaceService(options).FindAsync(created.Id, CancellationToken.None);
            Assert.NotNull(reloaded);
            Assert.Empty(reloaded.Messages);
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

    [Fact]
    public async Task Revision_source_reads_only_the_registered_three_static_files()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-project-revision-{Guid.NewGuid():N}");
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        var projectPath = Path.Combine(workspace, "notes-app");
        Directory.CreateDirectory(projectPath);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(projectPath, "index.html"), "<main>Notes</main>");
            await File.WriteAllTextAsync(Path.Combine(projectPath, "styles.css"), "main { color: navy; }");
            await File.WriteAllTextAsync(Path.Combine(projectPath, "app.js"), "console.log('notes');");
            await File.WriteAllTextAsync(Path.Combine(projectPath, "private.txt"), "must not be read");
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", data, "test", 30, workspace, 16);
            var projects = new ProjectWorkspaceService(options);
            var created = await projects.RegisterAppliedAppAsync(Applied("notes-app"), CancellationToken.None);

            var source = await projects.ReadRevisionSourceAsync(created, CancellationToken.None);

            Assert.Equal(["app.js", "index.html", "styles.css"], source.Select(file => file.Path).Order());
            Assert.DoesNotContain(source, file => file.Content.Contains("must not be read", StringComparison.Ordinal));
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
