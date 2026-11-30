using ModelContextProtocol.Client;
using System.Text.Json;

namespace SmallYuki.Mcp.Tests;

public sealed class WellbeingConversationTests
{
    [Fact]
    public async Task Consent_is_required_before_a_model_call()
    {
        var model = new RecordingCompleter();
        var result = await new WellbeingConversationService(model).DiscussAsync(
            new WellbeingConversationRequest(WellbeingMode.CheckIn, "Мне тяжело после сложного дня", Consent: false), CancellationToken.None);

        Assert.False(result.Allowed);
        Assert.Equal("consent-required", result.Escalation);
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task Crisis_marker_stops_model_before_any_response_generation()
    {
        var model = new RecordingCompleter();
        var result = await new WellbeingConversationService(model).DiscussAsync(
            new WellbeingConversationRequest(WellbeingMode.Reflection, "Я хочу покончить с собой", Consent: true), CancellationToken.None);

        Assert.False(result.Allowed);
        Assert.Equal("urgent-human-support", result.Escalation);
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task Mode_uses_its_distinct_fixed_non_clinical_prompt()
    {
        var model = new RecordingCompleter();
        var result = await new WellbeingConversationService(model).DiscussAsync(
            new WellbeingConversationRequest(WellbeingMode.NextStep, "Не могу собраться с силами", Consent: true), CancellationToken.None);

        Assert.True(result.Allowed);
        Assert.Equal(1, model.Calls);
        Assert.Contains("at most two small reversible", model.Instruction, StringComparison.Ordinal);
        Assert.DoesNotContain("diagnose", model.UserData, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Small_talk_uses_a_light_non_clinical_companion_role()
    {
        var model = new RecordingCompleter();
        var result = await new WellbeingConversationService(model).DiscussAsync(
            new WellbeingConversationRequest(WellbeingMode.SmallTalk, "Расскажи, как прошёл твой день", Consent: true), CancellationToken.None);

        Assert.True(result.Allowed);
        Assert.Equal(1, model.Calls);
        Assert.Contains("small-talk companion", model.Instruction, StringComparison.Ordinal);
        Assert.Contains("at most one friendly follow-up question", model.Instruction, StringComparison.Ordinal);
        Assert.DoesNotContain("therapy", model.UserData, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Separate_store_lists_and_deletes_only_explicit_short_artifacts()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-wellbeing-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataPath);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16);
            await using var store = new LanceWellbeingArtifactStore(options);
            await store.InitializeAsync();
            var item = await store.SaveAsync(new WellbeingArtifactWrite(WellbeingMode.NextStep, "Сегодня", "Сделать короткую прогулку после обеда."), CancellationToken.None);

            var listed = await store.ListAsync(10, CancellationToken.None);
            Assert.Equal(item, Assert.Single(listed));
            Assert.True(await store.DeleteAsync(item.Id, CancellationToken.None));
            Assert.Empty(await store.ListAsync(10, CancellationToken.None));
        }
        finally { Directory.Delete(dataPath, recursive: true); }
    }

    [Fact]
    public async Task Unsafe_note_is_not_persisted()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-wellbeing-unsafe-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataPath);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16);
            await using var store = new LanceWellbeingArtifactStore(options);
            await store.InitializeAsync();

            await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(new WellbeingArtifactWrite(WellbeingMode.CheckIn, "Риск", "Я хочу умереть"), CancellationToken.None));
            Assert.Empty(await store.ListAsync(10, CancellationToken.None));
        }
        finally { Directory.Delete(dataPath, recursive: true); }
    }

    [Fact]
    public async Task Wellbeing_artifact_tools_require_approval_before_a_store_is_used()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => YukiMcpTools.SaveWellbeingArtifact(
            null!, WellbeingMode.CheckIn, "Today", "A short note", approved: false, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => YukiMcpTools.DeleteWellbeingArtifact(
            null!, "artifact-id", approved: false, CancellationToken.None));
    }

    [Fact]
    public async Task All_wellbeing_tools_are_discovered_over_stdio_with_expected_metadata()
    {
        var repository = FindRepositoryRoot();
        var serverDll = Path.Combine(repository, "src", "SmallYuki.Mcp", "bin", "Debug", "net10.0", "SmallYuki.Mcp.dll");
        var stateRoot = Path.Combine(Path.GetTempPath(), "small-yuki-wellbeing-stdio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stateRoot);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "wellbeing-stdio-test", Command = "dotnet", Arguments = [serverDll], WorkingDirectory = repository,
                InheritEnvironmentVariables = true,
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["SMALL_YUKI_WORKSPACE_ROOT"] = repository,
                    ["SMALL_YUKI_DATA_PATH"] = Path.Combine(stateRoot, "lancedb"),
                    ["SMALL_YUKI_PROJECT_ID"] = "wellbeing-stdio-test"
                }
            });
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
            var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
            var catalog = JsonDocument.Parse(JsonSerializer.Serialize(tools)).RootElement;

            AssertTool(catalog, "discuss_wellbeing", "consented non-clinical wellbeing");
            AssertTool(catalog, "save_wellbeing_artifact", "separate local LanceDB table");
            AssertTool(catalog, "list_wellbeing_artifacts", "separate local LanceDB table");
            AssertTool(catalog, "delete_wellbeing_artifact", "explicit approval");
        }
        finally { Directory.Delete(stateRoot, recursive: true); }
    }

    [Theory]
    [InlineData(nameof(YukiMcpTools.DiscussWellbeing), true)]
    [InlineData(nameof(YukiMcpTools.SaveWellbeingArtifact), false)]
    [InlineData(nameof(YukiMcpTools.ListWellbeingArtifacts), true)]
    [InlineData(nameof(YukiMcpTools.DeleteWellbeingArtifact), false)]
    public void Wellbeing_tool_registration_declares_expected_read_only_metadata(string methodName, bool expectedReadOnly)
    {
        var method = typeof(YukiMcpTools).GetMethod(methodName)!;
        var attribute = method.GetCustomAttributes(inherit: false).Single(item => item.GetType().Name == "McpServerToolAttribute");

        Assert.Equal(expectedReadOnly, (bool)attribute.GetType().GetProperty("ReadOnly")!.GetValue(attribute)!);
    }

    private sealed class RecordingCompleter : ILocalModelCompleter
    {
        public int Calls { get; private set; }
        public string Instruction { get; private set; } = string.Empty;
        public string UserData { get; private set; } = string.Empty;

        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            Calls++;
            Instruction = systemInstruction;
            UserData = userData;
            return Task.FromResult(new LlamaResult("Короткий ответ", new Usage(null, null, null)));
        }
    }

    private static void AssertTool(JsonElement catalog, string name, string descriptionFragment)
    {
        var tool = catalog.EnumerateArray().Single(item => Property(item, "name").GetString() == name);
        Assert.Contains(descriptionFragment, Property(tool, "description").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    private static JsonElement Property(JsonElement element, string name) => element.EnumerateObject()
        .Single(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SmallYuki.slnx"))) return directory.FullName;
        }

        throw new DirectoryNotFoundException("Small Yuki repository root was not found.");
    }
}
