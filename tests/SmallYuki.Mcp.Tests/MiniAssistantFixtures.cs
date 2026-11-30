using System.Text.Json;

namespace SmallYuki.Mcp.Tests;

/// <summary>Deterministic mini-harness dependencies. No model, MCP child, network, workspace or persistent store is opened.</summary>
internal static class MiniAssistantFixtures
{
    internal static readonly MiniAssistantReadCapabilities ReadCapabilities = new([new("fixture", "read")]);

    /// <summary>Creates a fixture-only approved request whose tool name is still checked against the host registry.</summary>
    internal static MiniAssistantRequest ReadRequest(string tool = "read", bool approved = true, string arguments = "{}") =>
        new("approved_read", "What does the fixture say?", new("fixture", tool, JsonSerializer.Deserialize<JsonElement>(arguments), approved));

    /// <summary>Creates a normalized text receipt; dispatch is explicitly controlled by the trusted fake adapter.</summary>
    internal static MiniAssistantReadOutcome Receipt(
        string text = "fixture response", MiniAssistantDispatch dispatch = MiniAssistantDispatch.Confirmed,
        bool isError = false, bool truncated = false) =>
        new(dispatch, JsonSerializer.SerializeToElement(new[] { new { type = "text", text } }), isError, truncated);

    /// <summary>Counts the real completer seam entry and records its exact bounded request.</summary>
    internal sealed class Model : ILocalModelCompleter
    {
        internal int Calls { get; private set; }
        internal string? Instruction { get; private set; }
        internal string? Data { get; private set; }
        internal int Tokens { get; private set; }
        internal CancellationToken Token { get; private set; }
        internal Func<CancellationToken, Task<LlamaResult>> Reply { get; init; } = _ =>
            Task.FromResult(new LlamaResult("short fixture answer", new Usage(10, 5, 15)));

        /// <inheritdoc />
        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            Calls++;
            Instruction = systemInstruction;
            Data = userData;
            Tokens = maxTokens;
            Token = cancellationToken;
            return Reply(cancellationToken);
        }
    }

    /// <summary>Counts adapter attempts separately from the receipt's host-confirmed tool dispatch.</summary>
    internal sealed class Reader : IMiniAssistantReadExecutor
    {
        internal int Attempts { get; private set; }
        internal ApprovedMcpToolCall? LastCall { get; private set; }
        internal CancellationToken Token { get; private set; }
        internal Func<CancellationToken, Task<MiniAssistantReadOutcome>> Reply { get; init; } = _ => Task.FromResult(Receipt());

        /// <inheritdoc />
        public Task<MiniAssistantReadOutcome> ExecuteAsync(ApprovedMcpToolCall request, CancellationToken cancellationToken)
        {
            Attempts++;
            LastCall = request;
            Token = cancellationToken;
            return Reply(cancellationToken);
        }
    }
}
