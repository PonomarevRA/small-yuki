using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;

namespace SmallYuki.Mcp.Tests;

/// <summary>Exercises registered stdio MCP discovery and JSON argument binding rather than calling a tool method.</summary>
public sealed class ReviewDiffChecklistMcpTransportTests
{
    [Fact]
    public async Task Async_scenario_progress_tools_are_discovered_over_stdio()
    {
        var repository = FindRepositoryRoot();
        var serverDll = Path.Combine(repository, "src", "SmallYuki.Mcp", "bin", "Debug", "net10.0", "SmallYuki.Mcp.dll");
        var stateRoot = Path.Combine(Path.GetTempPath(), "small-yuki-progress-stdio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stateRoot);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "progress-stdio-test", Command = "dotnet", Arguments = [serverDll], WorkingDirectory = repository,
                InheritEnvironmentVariables = true,
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["SMALL_YUKI_WORKSPACE_ROOT"] = repository,
                    ["SMALL_YUKI_DATA_PATH"] = Path.Combine(stateRoot, "lancedb"),
                    ["SMALL_YUKI_PROJECT_ID"] = "progress-stdio-test"
                }
            });
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
            var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
            Assert.Contains(tools, tool => tool.Name == "start_task_scenario");
            Assert.Contains(tools, tool => tool.Name == "get_execution_progress");
            Assert.Contains(tools, tool => tool.Name == "get_execution_result");
        }
        finally { Directory.Delete(stateRoot, recursive: true); }
    }

    [Fact]
    public async Task Async_scenario_stdio_execution_returns_incremental_safe_progress_then_final_artifact()
    {
        await using var llama = LoopbackLlamaStub.Start("safe final answer", expectedRequests: 4);
        var repository = FindRepositoryRoot();
        var serverDll = Path.Combine(repository, "src", "SmallYuki.Mcp", "bin", "Debug", "net10.0", "SmallYuki.Mcp.dll");
        var stateRoot = Path.Combine(Path.GetTempPath(), "small-yuki-progress-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stateRoot);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "progress-e2e-test", Command = "dotnet", Arguments = [serverDll], WorkingDirectory = repository,
                InheritEnvironmentVariables = true,
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["SMALL_YUKI_WORKSPACE_ROOT"] = repository,
                    ["SMALL_YUKI_DATA_PATH"] = Path.Combine(stateRoot, "lancedb"),
                    ["SMALL_YUKI_PROJECT_ID"] = "progress-e2e-test",
                    ["SMALL_YUKI_LLAMA_BASE_URL"] = llama.BaseUrl
                }
            });
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
            var started = await CallToolOutputAsync(client, "start_task_scenario", new Dictionary<string, object?>
            {
                ["scenarioId"] = "analyze", ["task"] = "Analyze supplied data", ["input"] = "CALLER_INPUT_SENTINEL", ["snippets"] = null
            }, timeout.Token);
            var execution = started.GetProperty("execution");
            var executionId = execution.GetProperty("id").GetString();
            var capabilityKey = started.GetProperty("capabilityKey").GetString();
            Assert.False(string.IsNullOrWhiteSpace(executionId));
            Assert.False(string.IsNullOrWhiteSpace(capabilityKey));

            var denied = await CallToolOutputAsync(client, "get_execution_progress", new Dictionary<string, object?>
            {
                ["executionId"] = executionId, ["capabilityKey"] = "wrong", ["afterSequence"] = 0
            }, timeout.Token);
            Assert.False(denied.GetProperty("found").GetBoolean());

            JsonElement progress = default;
            for (var attempt = 0; attempt < 100; attempt++)
            {
                progress = await CallToolOutputAsync(client, "get_execution_progress", new Dictionary<string, object?>
                {
                    ["executionId"] = executionId, ["capabilityKey"] = capabilityKey, ["afterSequence"] = 0
                }, timeout.Token);
                if (progress.GetProperty("execution").GetProperty("status").GetString() is "Complete" or "Partial" or "Failed") break;
                await Task.Delay(25, timeout.Token);
            }

            var progressText = progress.GetRawText();
            Assert.Contains("stage_started", progressText, StringComparison.Ordinal);
            Assert.DoesNotContain("CALLER_INPUT_SENTINEL", progressText, StringComparison.Ordinal);
            Assert.DoesNotContain("safe final answer", progressText, StringComparison.Ordinal);
            var lastSequence = progress.GetProperty("execution").GetProperty("events").EnumerateArray().Last().GetProperty("sequence").GetInt64();
            var delta = await CallToolOutputAsync(client, "get_execution_progress", new Dictionary<string, object?>
            {
                ["executionId"] = executionId, ["capabilityKey"] = capabilityKey, ["afterSequence"] = lastSequence
            }, timeout.Token);
            Assert.Empty(delta.GetProperty("execution").GetProperty("events").EnumerateArray());

            var result = await CallToolOutputAsync(client, "get_execution_result", new Dictionary<string, object?>
            {
                ["executionId"] = executionId, ["capabilityKey"] = capabilityKey
            }, timeout.Token);
            Assert.True(result.GetProperty("found").GetBoolean());
            Assert.Equal("safe final answer", result.GetProperty("result").GetProperty("finalAnswer").GetString());
            Assert.DoesNotContain("stages", result.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("CALLER_INPUT_SENTINEL", result.GetRawText(), StringComparison.Ordinal);
        }
        finally { Directory.Delete(stateRoot, recursive: true); }
    }

    [Fact]
    public async Task First_party_typescript_extension_tools_are_discovered_and_dispatched_over_stdio()
    {
        await using var llama = LoopbackLlamaStub.Start("extension-stage", expectedRequests: 4);
        var repository = FindRepositoryRoot();
        var serverDll = Path.Combine(repository, "src", "SmallYuki.Mcp", "bin", "Debug", "net10.0", "SmallYuki.Mcp.dll");
        var stateRoot = Path.Combine(Path.GetTempPath(), "small-yuki-extension-stdio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stateRoot);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "extension-stdio-test", Command = "dotnet", Arguments = [serverDll], WorkingDirectory = repository,
                InheritEnvironmentVariables = true,
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["SMALL_YUKI_WORKSPACE_ROOT"] = repository,
                    ["SMALL_YUKI_DATA_PATH"] = Path.Combine(stateRoot, "lancedb"),
                    ["SMALL_YUKI_PROJECT_ID"] = "extension-stdio-test",
                    ["SMALL_YUKI_LLAMA_BASE_URL"] = llama.BaseUrl
                }
            });
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
            var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
            Assert.Contains(tools, tool => tool.Name == "ext__first-party-scenarios__analyze");

            var result = await client.CallToolAsync("ext__first-party-scenarios__analyze", new Dictionary<string, object?>
            {
                ["task"] = "Analyze the supplied evidence", ["input"] = "Evidence", ["snippets"] = null
            }, cancellationToken: timeout.Token);
            Assert.False(result.IsError == true);
            Assert.Contains("extension-stage", JsonSerializer.Serialize(result), StringComparison.Ordinal);
        }
        finally { Directory.Delete(stateRoot, recursive: true); }
    }

    [Fact]
    public async Task Registered_stdio_tool_is_discovered_and_binds_review_request_to_insufficient_context()
    {
        var repository = FindRepositoryRoot();
        var serverDll = Path.Combine(repository, "src", "SmallYuki.Mcp", "bin", "Debug", "net10.0", "SmallYuki.Mcp.dll");
        Assert.True(File.Exists(serverDll), "Build SmallYuki.Mcp before the MCP transport test.");
        var stateRoot = Path.Combine(Path.GetTempPath(), "small-yuki-review-mcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stateRoot);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "review-contract-test",
                Command = "dotnet",
                Arguments = [serverDll],
                WorkingDirectory = repository,
                InheritEnvironmentVariables = true,
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["SMALL_YUKI_WORKSPACE_ROOT"] = repository,
                    ["SMALL_YUKI_DATA_PATH"] = Path.Combine(stateRoot, "lancedb"),
                    ["SMALL_YUKI_PROJECT_ID"] = "review-transport-test"
                }
            });
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);

            var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
            Assert.Contains(tools, tool => tool.Name == "run_schema_micro_skill");
            var result = await client.CallToolAsync("run_schema_micro_skill", new Dictionary<string, object?>
            {
                ["task"] = new
                {
                    kind = "review_diff_checklist", goal = "Review path", input = "Explicit snippets", expected = "strict JSON",
                    review = new { modes = new[] { "concurrency" } }
                },
                ["snippets"] = new[] { new { source = "Only.cs", startLine = 1, endLine = 1, content = "await ClaimAsync();", contextRole = "claim" } }
            }!, cancellationToken: timeout.Token);

            Assert.False(result.IsError == true);
            var resultJson = JsonSerializer.Serialize(result);
            Assert.Contains("insufficient_context", resultJson, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(stateRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Registered_stdio_tool_binds_minimal_evidence_review_and_returns_inconclusive()
    {
        var repository = FindRepositoryRoot();
        var serverDll = Path.Combine(repository, "src", "SmallYuki.Mcp", "bin", "Debug", "net10.0", "SmallYuki.Mcp.dll");
        Assert.True(File.Exists(serverDll), "Build SmallYuki.Mcp before the MCP transport test.");
        var stateRoot = Path.Combine(Path.GetTempPath(), "small-yuki-evidence-mcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stateRoot);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "minimal-evidence-contract-test", Command = "dotnet", Arguments = [serverDll], WorkingDirectory = repository,
                InheritEnvironmentVariables = true,
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["SMALL_YUKI_WORKSPACE_ROOT"] = repository,
                    ["SMALL_YUKI_DATA_PATH"] = Path.Combine(stateRoot, "lancedb"),
                    ["SMALL_YUKI_PROJECT_ID"] = "minimal-evidence-transport-test"
                }
            });
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
            var result = await client.CallToolAsync("run_schema_micro_skill", new Dictionary<string, object?>
            {
                ["task"] = new
                {
                    kind = "minimal_evidence_review", goal = "Review path", input = "Explicit snippets", expected = "strict union",
                    review = new { evidenceGraph = new { riskGates = new[] { "concurrency" } } }
                },
                ["snippets"] = new[] { new { source = "Producer.cs", startLine = 1, endLine = 1, content = "await channel.Writer.WriteAsync(command);", contextRole = "producer" } }
            }!, cancellationToken: timeout.Token);

            Assert.False(result.IsError == true);
            Assert.Contains("inconclusive", JsonSerializer.Serialize(result), StringComparison.Ordinal);
        }
        finally { Directory.Delete(stateRoot, recursive: true); }
    }

    [Fact]
    public async Task Registered_stdio_tool_binds_staged_review_and_rejects_missing_concurrency_path_without_model_call()
    {
        var repository = FindRepositoryRoot();
        var serverDll = Path.Combine(repository, "src", "SmallYuki.Mcp", "bin", "Debug", "net10.0", "SmallYuki.Mcp.dll");
        Assert.True(File.Exists(serverDll), "Build SmallYuki.Mcp before the MCP transport test.");
        var stateRoot = Path.Combine(Path.GetTempPath(), "small-yuki-staged-review-mcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stateRoot);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "staged-review-contract-test", Command = "dotnet", Arguments = [serverDll], WorkingDirectory = repository,
                InheritEnvironmentVariables = true,
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["SMALL_YUKI_WORKSPACE_ROOT"] = repository,
                    ["SMALL_YUKI_DATA_PATH"] = Path.Combine(stateRoot, "lancedb"),
                    ["SMALL_YUKI_PROJECT_ID"] = "staged-review-transport-test"
                }
            });
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
            var result = await client.CallToolAsync("run_schema_micro_skill", new Dictionary<string, object?>
            {
                ["task"] = new
                {
                    kind = "review_diff_checklist_staged", goal = "Review concurrency path", input = "Explicit snippets", expected = "strict staged JSON",
                    review = new { modes = new[] { "concurrency" } }
                },
                ["snippets"] = new[] { new { source = "Producer.cs", startLine = 1, endLine = 1, content = "await channel.Writer.WriteAsync(command);", contextRole = "producer-enqueue" } }
            }!, cancellationToken: timeout.Token);

            Assert.False(result.IsError == true);
            Assert.Contains("insufficient_context", JsonSerializer.Serialize(result), StringComparison.Ordinal);
        }
        finally { Directory.Delete(stateRoot, recursive: true); }
    }

    [Fact]
    public async Task Registered_stdio_tool_returns_completed_review_from_a_controlled_loopback_model()
    {
        const string modelResponse = """
            {"status":"completed","findings":[{"severity":"major","file":"Worker.cs","lineStart":10,"lineEnd":10,"title":"Visible producer path","mechanism":"The supplied producer awaits the shown operation.","reproduction":["Prepare command","Run producer","Observe operation"],"evidence":["await Enqueue(command);"],"confidence":0.8}]}
            """;
        await using var llama = LoopbackLlamaStub.Start(modelResponse);

        var resultJson = await RunReviewThroughStdioAsync(llama.BaseUrl, "review-completed-transport-test");
        var toolOutput = ReadToolOutput(resultJson);

        Assert.Equal("completed", toolOutput.GetProperty("output").GetProperty("status").GetString());
        Assert.Contains("Visible producer path", toolOutput.GetRawText(), StringComparison.Ordinal);
        Assert.False(toolOutput.TryGetProperty("schemaDiagnostic", out _));
    }

    [Fact]
    public async Task Registered_stdio_tool_returns_safe_schema_diagnostic_from_a_controlled_loopback_model()
    {
        const string modelResponse = "PRIVATE_RAW_MODEL_RESPONSE_714";
        await using var llama = LoopbackLlamaStub.Start(modelResponse);

        var resultJson = await RunReviewThroughStdioAsync(llama.BaseUrl, "review-schema-invalid-transport-test");
        var toolOutput = ReadToolOutput(resultJson);

        Assert.Equal("schema_invalid", toolOutput.GetProperty("schemaDiagnostic").GetProperty("status").GetString());
        Assert.Equal("invalid_json", toolOutput.GetProperty("schemaDiagnostic").GetProperty("category").GetString());
        Assert.Equal("review-result/v2", toolOutput.GetProperty("schemaDiagnostic").GetProperty("formatId").GetString());
        Assert.DoesNotContain(modelResponse, resultJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Registered_stdio_tool_returns_safe_model_unavailable_result_when_loopback_endpoint_is_refused()
    {
        var port = FindUnusedLoopbackPort();
        var resultJson = await RunReviewThroughStdioAsync($"http://127.0.0.1:{port}/v1/", "review-model-unavailable-transport-test");
        var toolOutput = ReadToolOutput(resultJson);

        Assert.Equal("ModelUnavailable", toolOutput.GetProperty("escalationCode").GetString());
        Assert.Equal("Локальная модель недоступна или не ответила в установленный срок.", toolOutput.GetProperty("escalationReason").GetString());
        Assert.DoesNotContain("Worker.cs", toolOutput.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("await Enqueue(command);", toolOutput.GetRawText(), StringComparison.Ordinal);
    }

    private static async Task<string> RunReviewThroughStdioAsync(string llamaBaseUrl, string projectId)
    {
        var repository = FindRepositoryRoot();
        var serverDll = Path.Combine(repository, "src", "SmallYuki.Mcp", "bin", "Debug", "net10.0", "SmallYuki.Mcp.dll");
        Assert.True(File.Exists(serverDll), "Build SmallYuki.Mcp before the MCP transport test.");
        var stateRoot = Path.Combine(Path.GetTempPath(), "small-yuki-review-wire-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stateRoot);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = projectId,
                Command = "dotnet",
                Arguments = [serverDll],
                WorkingDirectory = repository,
                InheritEnvironmentVariables = true,
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["SMALL_YUKI_WORKSPACE_ROOT"] = repository,
                    ["SMALL_YUKI_DATA_PATH"] = Path.Combine(stateRoot, "lancedb"),
                    ["SMALL_YUKI_PROJECT_ID"] = projectId,
                    ["SMALL_YUKI_LLAMA_BASE_URL"] = llamaBaseUrl,
                    ["SMALL_YUKI_MODEL"] = "qa-loopback"
                }
            });
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
            var result = await client.CallToolAsync("run_schema_micro_skill", new Dictionary<string, object?>
            {
                ["task"] = new
                {
                    kind = "review_diff_checklist", goal = "Review path", input = "Explicit snippets", expected = "strict JSON",
                    review = new { modes = new[] { "general" } }
                },
                ["snippets"] = new[]
                {
                    new { source = "Worker.cs", startLine = 10, endLine = 10, content = "await Enqueue(command);", contextRole = "producer-enqueue" }
                }
            }!, cancellationToken: timeout.Token);

            Assert.False(result.IsError == true);
            return JsonSerializer.Serialize(result);
        }
        finally
        {
            Directory.Delete(stateRoot, recursive: true);
        }
    }

    private static JsonElement ReadToolOutput(string wireResult)
    {
        using var wire = JsonDocument.Parse(wireResult);
        var text = wire.RootElement.GetProperty("content")[0].GetProperty("text").GetString();
        Assert.False(string.IsNullOrWhiteSpace(text));
        using var output = JsonDocument.Parse(text!);
        return output.RootElement.Clone();
    }

    private static async Task<JsonElement> CallToolOutputAsync(
        McpClient client,
        string tool,
        IReadOnlyDictionary<string, object?> arguments,
        CancellationToken cancellationToken)
    {
        var result = await client.CallToolAsync(tool, arguments, cancellationToken: cancellationToken);
        Assert.False(result.IsError == true);
        return ReadToolOutput(JsonSerializer.Serialize(result));
    }

    private sealed class LoopbackLlamaStub : IAsyncDisposable
    {
        private readonly HttpListener _listener;
        private readonly Task _request;

        private LoopbackLlamaStub(HttpListener listener, string response, int expectedRequests)
        {
            _listener = listener;
            _request = ServeAsync(listener, response, expectedRequests);
        }

        public string BaseUrl { get; private init; } = string.Empty;

        public static LoopbackLlamaStub Start(string response, int expectedRequests = 1)
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            var listener = new HttpListener();
            var baseUrl = $"http://127.0.0.1:{port}/v1/";
            listener.Prefixes.Add(baseUrl);
            listener.Start();
            return new LoopbackLlamaStub(listener, response, expectedRequests) { BaseUrl = baseUrl };
        }

        private static async Task ServeAsync(HttpListener listener, string content, int expectedRequests)
        {
            for (var requestIndex = 0; requestIndex < expectedRequests; requestIndex++)
            {
                var context = await listener.GetContextAsync();
                Assert.Equal("/v1/chat/completions", context.Request.Url!.AbsolutePath);
                Assert.Equal("POST", context.Request.HttpMethod);
                var body = JsonSerializer.Serialize(new
                {
                    choices = new[] { new { message = new { content }, finish_reason = "stop" } },
                    usage = new { }
                });
                var bytes = Encoding.UTF8.GetBytes(body);
                context.Response.StatusCode = (int)HttpStatusCode.OK;
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Close();
            try { await _request; }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
        }
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SmallYuki.slnx"))) return directory.FullName;
        }

        throw new DirectoryNotFoundException("Small Yuki repository root was not found.");
    }

    private static int FindUnusedLoopbackPort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
