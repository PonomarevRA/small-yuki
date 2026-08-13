using System.Text.Json;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>Deterministic fixtures for the bounded app-design seam; they do not call a live local model.</summary>
public sealed class ModelAssistedAppDesignerTests
{
    [Fact]
    public async Task Three_valid_svg_app_iterations_prepare_exact_files_and_apply_only_after_approval()
    {
        var root = CreateRoot();
        try
        {
            var (builder, policy) = CreateBuilder(root);
            var model = new ScriptedAppDesignCompleter(
                DesignResponses("Первая итерация", "Первый бросок", "1")
                    .Concat(DesignResponses("Вторая итерация", "Улучшить бросок", "2"))
                    .Concat(DesignResponses("Третья итерация", "Сбросить счёт", "3"))
                    .ToArray());
            var designer = new ModelAssistedAppDesigner(model, builder, null!);
            const string projectName = "svg-fishing";

            for (var iteration = 1; iteration <= 3; iteration++)
            {
                var design = await designer.DesignAsync(
                    new ModelAppDesignRequest($"Итерация {iteration}: сделай автономный счётчик бросков", projectName, "notes"),
                    CancellationToken.None);

                Assert.Equal(4, design.Phases.Count);
                Assert.Equal(["svg-fishing/index.html", "svg-fishing/styles.css", "svg-fishing/app.js"], design.Proposal.Files.Select(file => file.Path));
                Assert.Contains("<svg", FilePreview(design.Proposal, "index.html"), StringComparison.Ordinal);
                Assert.Contains("styles.css", FilePreview(design.Proposal, "index.html"), StringComparison.Ordinal);
                Assert.Contains("app.js", FilePreview(design.Proposal, "index.html"), StringComparison.Ordinal);
                Assert.Contains("addEventListener('click'", FilePreview(design.Proposal, "app.js"), StringComparison.Ordinal);

                if (iteration == 1)
                {
                    Assert.False(Directory.Exists(Path.Combine(root, projectName)));
                }
                else
                {
                    Assert.Contains($"version {iteration - 1}", await File.ReadAllTextAsync(Path.Combine(root, projectName, "app.js")), StringComparison.Ordinal);
                }

                await policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, CancellationToken.None);
                await builder.ApplyAsync(new SimpleAppApplyRequest(design.Proposal.ProposalId, Approved: true), CancellationToken.None);
                var appRoot = Path.Combine(root, projectName);
                Assert.Equal(["app.js", "index.html", "styles.css"], Directory.GetFiles(appRoot).Select(Path.GetFileName).Order());
                Assert.Contains($"version {iteration}", await File.ReadAllTextAsync(Path.Combine(appRoot, "app.js")), StringComparison.Ordinal);
            }

            Assert.Equal(12, model.Calls.Count);
            Assert.All(model.Calls, call => Assert.True(call.MaxTokens is 180 or 4_800));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("forbidden")]
    [InlineData("import")]
    [InlineData("static-import")]
    [InlineData("fourth-path")]
    [InlineData("protocol-relative-html")]
    [InlineData("protocol-relative-css")]
    [InlineData("protocol-relative-js")]
    public async Task Invalid_generated_source_fails_closed_before_a_proposal_or_workspace_mutation(string invalidKind)
    {
        var root = CreateRoot();
        try
        {
            var (builder, _) = CreateBuilder(root);
            var model = new ScriptedAppDesignCompleter(
                "Короткое описание.",
                "Заголовок; действие; доступность.",
                "Только автономная страница.",
                InvalidSource(invalidKind));
            var designer = new ModelAssistedAppDesigner(model, builder, null!);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.DesignAsync(
                new ModelAppDesignRequest("Создай локальную страницу", "invalid-source", "notes"),
                CancellationToken.None));

            if (invalidKind == "fourth-path")
            {
                Assert.Contains("outside the allowed static-app files", error.Message, StringComparison.Ordinal);
            }
            Assert.False(Directory.Exists(Path.Combine(root, "invalid-source")));
            Assert.Equal(4, model.Calls.Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Revision_uses_only_the_supplied_three_file_snapshot_and_never_writes_automatically()
    {
        var root = CreateRoot();
        try
        {
            var (builder, policy) = CreateBuilder(root);
            var currentFiles = new[]
            {
                new GeneratedStaticAppFile("index.html", "<main id=\"old\"><svg aria-label=\"old\"></svg></main>"),
                new GeneratedStaticAppFile("styles.css", ".old { color: gray; }"),
                new GeneratedStaticAppFile("app.js", "document.addEventListener('click', () => {});")
            };
            var model = new ScriptedAppDesignCompleter(Source("Пересмотр", "Сделать ещё бросок", "revision"));
            var designer = new ModelAssistedAppDesigner(model, builder, null!);
            var project = new LocalProject("project-1", "revision-svg", "notes", "test", "revision-svg", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, []);

            var design = await designer.DesignRevisionAsync(project, "Добавь кнопку следующего броска", currentFiles, CancellationToken.None);

            Assert.Single(model.Calls);
            Assert.Equal(4_800, model.Calls[0].MaxTokens);
            Assert.All(currentFiles, file => Assert.Contains($"--- {file.Path} ---\n{file.Content}", model.Calls[0].Data, StringComparison.Ordinal));
            Assert.Equal(["revision-svg/index.html", "revision-svg/styles.css", "revision-svg/app.js"], design.Proposal.Files.Select(file => file.Path));
            Assert.False(Directory.Exists(Path.Combine(root, "revision-svg")));

            await policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, CancellationToken.None);
            await builder.ApplyAsync(new SimpleAppApplyRequest(design.Proposal.ProposalId, Approved: true), CancellationToken.None);
            Assert.Contains("version revision", await File.ReadAllTextAsync(Path.Combine(root, "revision-svg", "app.js")), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static (SimpleAppBuilder Builder, LocalPolicyStore Policy) CreateBuilder(string root)
    {
        var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", Path.Combine(root, "data"), "test", 30, root, 16);
        var policy = new LocalPolicyStore(options);
        return (new SimpleAppBuilder(new WorkspaceFileWriter(options, policy), policy), policy);
    }

    private static string CreateRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-app-design-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static string FilePreview(SimpleAppProposal proposal, string fileName) =>
        proposal.Files.Single(file => file.Path.EndsWith(fileName, StringComparison.Ordinal)).Preview;

    private static string[] DesignResponses(string title, string action, string version) =>
    [
        $"Описание {title}.",
        $"{title}; {action}; aria-live для статуса.",
        "Только автономные HTML, CSS и JavaScript без сети.",
        Source(title, action, version)
    ];

    private static string Source(string title, string action, string version) => JsonSerializer.Serialize(new
    {
        files = new[]
        {
            new { path = "index.html", content = $"<!doctype html><html lang=\"ru\"><head><link rel=\"stylesheet\" href=\"styles.css\"></head><body><main><h1>{title}</h1><svg viewBox=\"0 0 24 24\" role=\"img\" aria-label=\"Удочка\"><path d=\"M2 20L20 4\" /></svg><button id=\"cast\">{action}</button><output id=\"status\" aria-live=\"polite\"></output></main><script src=\"app.js\"></script></body></html>" },
            new { path = "styles.css", content = "main { max-width: 42rem; } svg { width: 4rem; }" },
            new { path = "app.js", content = $"// version {version}\ndocument.getElementById('cast').addEventListener('click', () => {{ document.getElementById('status').textContent = 'Готово'; }});" }
        }
    });

    private static string InvalidSource(string kind) => kind switch
    {
        "missing" => JsonSerializer.Serialize(new { files = new[] { new { path = "index.html", content = "<main>Missing</main>" }, new { path = "styles.css", content = "main {}" } } }),
        "duplicate" => JsonSerializer.Serialize(new { files = new[] { new { path = "index.html", content = "<main>First</main>" }, new { path = "index.html", content = "<main>Second</main>" }, new { path = "styles.css", content = "main {}" }, new { path = "app.js", content = "window.x = 1;" } } }),
        "forbidden" => JsonSerializer.Serialize(new { files = new[] { new { path = "index.html", content = "<main>Unsafe</main>" }, new { path = "styles.css", content = "main {}" }, new { path = "app.js", content = "fetch('/outside');" } } }),
        "import" => JsonSerializer.Serialize(new { files = new[] { new { path = "index.html", content = "<main>Unsafe</main>" }, new { path = "styles.css", content = "main {}" }, new { path = "app.js", content = "import('./extra.js');" } } }),
        "static-import" => JsonSerializer.Serialize(new { files = new[] { new { path = "index.html", content = "<main>Unsafe</main>" }, new { path = "styles.css", content = "main {}" }, new { path = "app.js", content = "import value from './extra.js';" } } }),
        "fourth-path" => JsonSerializer.Serialize(new { files = new[] { new { path = "index.html", content = "<main>Safe</main>" }, new { path = "styles.css", content = "main {}" }, new { path = "app.js", content = "window.x = 1;" }, new { path = "extra.js", content = "window.y = 2;" } } }),
        "protocol-relative-html" => JsonSerializer.Serialize(new { files = new[] { new { path = "index.html", content = "<img src=\"//cdn.example.test/icon.svg\">" }, new { path = "styles.css", content = "main {}" }, new { path = "app.js", content = "window.x = 1;" } } }),
        "protocol-relative-css" => JsonSerializer.Serialize(new { files = new[] { new { path = "index.html", content = "<main>Unsafe</main>" }, new { path = "styles.css", content = "main { background: url(//cdn.example.test/background.svg); }" }, new { path = "app.js", content = "window.x = 1;" } } }),
        "protocol-relative-js" => JsonSerializer.Serialize(new { files = new[] { new { path = "index.html", content = "<main>Unsafe</main>" }, new { path = "styles.css", content = "main {}" }, new { path = "app.js", content = "const remote = '//cdn.example.test/app.js';" } } }),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private sealed class ScriptedAppDesignCompleter(params string[] responses) : IAppDesignModelCompleter
    {
        private readonly Queue<string> _responses = new(responses);

        public List<(string Instruction, string Data, int MaxTokens)> Calls { get; } = [];

        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            Calls.Add((systemInstruction, userData, maxTokens));
            return Task.FromResult(new LlamaResult(_responses.Dequeue(), new Usage(null, null, null), false, "stop"));
        }
    }
}
