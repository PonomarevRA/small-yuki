using System.Text.Json;
using System.Text.Json.Nodes;
using SmallYuki.Mcp;

namespace SmallYuki.Acp;

/// <summary>
/// Minimal safe ACP adapter. It accepts text prompts only and maps them to a local summary task.
/// It intentionally exposes no shell, network, or unrestricted file-system tools.
/// </summary>
internal sealed class AcpProtocolHost(YukiToolService service, TextReader input, TextWriter output)
{
    private readonly HashSet<string> _sessions = new(StringComparer.Ordinal);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (await input.ReadLineAsync(cancellationToken) is { } line)
        {
            await HandleLineAsync(line, cancellationToken);
        }
    }

    private async Task HandleLineAsync(string line, CancellationToken cancellationToken)
    {
        try
        {
            using var request = JsonDocument.Parse(line);
            await HandleRequestAsync(request.RootElement, cancellationToken);
        }
        catch (Exception exception)
        {
            await WriteErrorAsync(null, -32000, exception.Message);
        }
    }

    private async Task HandleRequestAsync(JsonElement request, CancellationToken cancellationToken)
    {
        var method = request.GetProperty("method").GetString();
        var id = request.TryGetProperty("id", out var requestId) ? requestId.Clone() : (JsonElement?)null;
        var parameters = request.TryGetProperty("params", out var value) ? value : default;

        switch (method)
        {
            case "initialize":
                await WriteResponseAsync(id, new
                {
                    protocolVersion = "0.13.3",
                    agentCapabilities = new { loadSession = false, sessionCapabilities = new { } },
                    agentInfo = new { name = "small-yuki", version = "0.1.0" }
                });
                break;
            case "session/new":
                await CreateSessionAsync(id);
                break;
            case "session/prompt":
                await PromptSessionAsync(id, parameters, cancellationToken);
                break;
            case "session/cancel":
                await WriteResponseAsync(id, new { });
                break;
            default:
                await WriteErrorAsync(id, -32601, $"Method not implemented: {method}");
                break;
        }
    }

    private async Task CreateSessionAsync(JsonElement? id)
    {
        var sessionId = Guid.NewGuid().ToString("N");
        _sessions.Add(sessionId);
        await WriteResponseAsync(id, new { sessionId, modes = new[] { new { id = "safe", name = "Safe local tasks" } } });
    }

    private async Task PromptSessionAsync(JsonElement? id, JsonElement parameters, CancellationToken cancellationToken)
    {
        var sessionId = parameters.GetProperty("sessionId").GetString() ?? string.Empty;
        if (!_sessions.Contains(sessionId))
        {
            await WriteErrorAsync(id, -32602, "Unknown ACP session.");
            return;
        }

        var answer = await service.OrchestrateTaskAsync(AcpPromptText.Extract(parameters), cancellationToken);
        var responseText = answer.FinalAnswer;
        if (answer.IsTruncated) responseText += "\n\n" + CompletionMetadata.From(answer).Message;
        await WriteNotificationAsync("session/update", new
        {
            sessionId,
            update = new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text = responseText } }
        });
        await WriteResponseAsync(id, new { stopReason = "end_turn" });
    }

    private Task WriteResponseAsync(JsonElement? id, object result) =>
        WriteAsync(new { jsonrpc = "2.0", id = id.HasValue ? JsonNode.Parse(id.Value.GetRawText()) : null, result });

    private Task WriteErrorAsync(JsonElement? id, int code, string message) =>
        WriteAsync(new { jsonrpc = "2.0", id = id.HasValue ? JsonNode.Parse(id.Value.GetRawText()) : null, error = new { code, message } });

    private Task WriteNotificationAsync(string method, object parameters) =>
        WriteAsync(new { jsonrpc = "2.0", method, @params = parameters });

    private async Task WriteAsync(object message)
    {
        await output.WriteLineAsync(JsonSerializer.Serialize(message));
        await output.FlushAsync();
    }
}
