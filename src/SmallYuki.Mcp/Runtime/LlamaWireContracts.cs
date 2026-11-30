using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmallYuki.Mcp;

/// <summary>Private OpenAI-compatible request shape used only for the loopback llama-server call.</summary>
internal sealed record LlamaCompletionRequest(
    string Model,
    double Temperature,
    [property: JsonPropertyName("max_tokens")]
    int MaxTokens,
    [property: JsonPropertyName("chat_template_kwargs")]
    object ChatTemplateKwargs,
    object[] Messages,
    [property: JsonPropertyName("response_format")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    object? ResponseFormat = null,
    [property: JsonPropertyName("thinking_budget_tokens")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? ThinkingBudgetTokens = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? Seed = null)
{
    /// <summary>
    /// Builds a local generation request with separate answer and, for capable models, bounded thinking reserves.
    /// </summary>
    /// <param name="model">Configured runtime model alias.</param>
    /// <param name="systemInstruction">Host-owned instructions.</param>
    /// <param name="userData">Untrusted caller data, enclosed in the data boundary.</param>
    /// <param name="maxTokens">Answer-token reserve; thinking adds at most 512 separate tokens.</param>
    /// <param name="constraint">Optional host-selected structured-output constraint.</param>
    /// <param name="enableThinking">True only when the configured model declares support and it has not been disabled.</param>
    /// <param name="assistantPrefix">Optional completed answer tail for native assistant prefill; null starts a new answer.</param>
    /// <returns>The wire payload; runtime thinking-budget support must be qualified per backend.</returns>
    public static LlamaCompletionRequest Create(string model, string systemInstruction, string userData, int maxTokens, LlamaJsonConstraint? constraint = null, bool enableThinking = false, string? assistantPrefix = null) => new(
        model,
        Temperature: 0.2,
        enableThinking ? maxTokens + Math.Min(512, maxTokens / 2) : maxTokens,
        new { enable_thinking = enableThinking },
        CreateMessages(systemInstruction, userData, assistantPrefix),
        constraint?.ResponseFormat, enableThinking ? Math.Min(512, maxTokens / 2) : null);

    /// <summary>Matches the isolated selector profile with a single packet, no thinking and deterministic sampling.</summary>
    internal static LlamaCompletionRequest CreateSourceSelection(string model, string input, int maxTokens, LlamaJsonConstraint constraint) =>
        new(model, 0, maxTokens, new { enable_thinking = false }, [new { role = "user", content = input }],
            constraint.ResponseFormat, Seed: 42);

    /// <summary>Builds messages with an optional open assistant message so the runtime continues its exact prefix.</summary>
    /// <param name="instruction">Host instruction for this generation.</param>
    /// <param name="data">Original task and bounded source data.</param>
    /// <param name="prefix">Previously generated answer tail, or null for a new turn.</param>
    /// <returns>The native chat-template input; the final assistant message is prefilled by llama.cpp.</returns>
    private static object[] CreateMessages(string instruction, string data, string? prefix)
    {
        var messages = new List<object>
        {
            new { role = "system", content = instruction },
            new { role = "user", content = $"<DATA>\n{data}\n</DATA>" }
        };
        if (prefix is not null) messages.Add(new { role = "assistant", content = prefix });
        return messages.ToArray();
    }

}

/// <summary>
/// Host-selected OpenAI-compatible JSON-schema constraint. It is never discovered or retried: callers either set
/// the explicit host option or continue with the ordinary one-call review contract.
/// </summary>
internal sealed record LlamaJsonConstraint(object ResponseFormat)
{
    private static readonly JsonElement ReviewResultSchema = JsonDocument.Parse("""
        {
          "oneOf": [
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["status", "findings"],
              "properties": {
                "status": { "const": "completed" },
                "findings": {
                  "type": "array", "maxItems": 6,
                  "items": {
                    "type": "object", "additionalProperties": false,
                    "required": ["severity", "file", "lineStart", "lineEnd", "title", "mechanism", "reproduction", "evidence", "confidence"],
                    "properties": {
                      "severity": { "enum": ["blocker", "critical", "major", "minor"] },
                      "file": { "type": "string" }, "lineStart": { "type": "integer", "minimum": 1 }, "lineEnd": { "type": "integer", "minimum": 1 },
                      "title": { "type": "string" }, "mechanism": { "type": "string" },
                      "reproduction": { "type": "array", "minItems": 3, "maxItems": 3, "items": { "type": "string" } },
                      "evidence": { "type": "array", "minItems": 1, "maxItems": 8, "items": { "type": "string" } },
                      "confidence": { "type": "number", "minimum": 0, "maximum": 1 }
                    }
                  }
                }
              }
            },
            {
              "type": "object", "additionalProperties": false,
              "required": ["status", "missingContext"],
              "properties": {
                "status": { "const": "insufficient_context" },
                "missingContext": { "type": "array", "minItems": 1, "maxItems": 8, "items": { "type": "string" } }
              }
            }
          ]
        }
        """).RootElement.Clone();

    /// <summary>Wire grammar for the existing static file proposal contract. The host still validates paths and content.</summary>
    public static readonly LlamaJsonConstraint StaticAppFiles = new(new
    {
        type = "json_schema",
        json_schema = new
        {
            name = "yuki_static_app",
            strict = true,
            schema = new
            {
                type = "object",
                additionalProperties = false,
                required = new[] { "files" },
                properties = new
                {
                    files = new
                    {
                        type = "array",
                        minItems = 3,
                        maxItems = 3,
                        items = new
                        {
                            type = "object",
                            additionalProperties = false,
                            required = new[] { "path", "content" },
                            properties = new
                            {
                                path = new { type = "string", @enum = new[] { "index.html", "styles.css", "app.js" } },
                                content = new { type = "string" }
                            }
                        }
                    }
                }
            }
        }
    });

    public static readonly LlamaJsonConstraint ReviewResultV2 = new(new
    {
        type = "json_schema",
        json_schema = new { name = "review_result_v2", strict = true, schema = ReviewResultSchema }
    });

    public static readonly LlamaJsonConstraint ReviewCandidatesV1 = new(new
    {
        type = "json_schema",
        json_schema = new
        {
            name = "review_candidates_v1",
            strict = true,
            schema = JsonDocument.Parse("""
                {
                  "type":"object", "additionalProperties":false, "required":["candidates"],
                  "properties": {
                    "candidates": {
                      "type":"array", "maxItems":12,
                      "items": {
                        "type":"object", "additionalProperties":false,
                        "required":["chunkId","file","lineStart","lineEnd","title","mechanism","relatedChunkIds","evidence"],
                        "properties": {
                          "chunkId":{"type":"string"}, "file":{"type":"string"}, "lineStart":{"type":"integer","minimum":1}, "lineEnd":{"type":"integer","minimum":1},
                          "title":{"type":"string"}, "mechanism":{"type":"string"}, "relatedChunkIds":{"type":"array","maxItems":12,"items":{"type":"string"}},
                          "evidence":{"type":"array","minItems":1,"maxItems":8,"items":{"type":"string"}}
                        }
                      }
                    }
                  }
                }
                """).RootElement.Clone()
        }
    });
}

internal static class LlamaCompletionResponse
{
    /// <summary>Parses final content and runtime finish metadata without exposing reasoning text.</summary>
    /// <param name="response">Successful local runtime response.</param>
    /// <param name="cancellationToken">Cancellation while reading and parsing.</param>
    /// <param name="preserveWhitespace">True for native continuation, where leading characters belong to the existing answer.</param>
    /// <returns>Final answer text, usage and truncation state.</returns>
    public static async Task<LlamaResult> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken, bool preserveWhitespace = false)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var choice = ReadFirstChoice(root);
        var content = ReadContent(choice, preserveWhitespace);
        var finishReason = choice.TryGetProperty("finish_reason", out var finishReasonElement)
            ? finishReasonElement.GetString()
            : null;
        var usage = root.TryGetProperty("usage", out var usageElement)
            ? Usage.From(usageElement)
            : new Usage(null, null, null);

        return new LlamaResult(
            content,
            usage,
            string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase),
            finishReason);
    }

    private static JsonElement ReadFirstChoice(JsonElement root)
    {
        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("llama-server returned an unexpected completion response.");
        }

        return choices[0];
    }

    /// <summary>Reads final content while preserving native continuation boundaries and excluding reasoning fields.</summary>
    /// <param name="choice">The first runtime completion choice.</param>
    /// <param name="preserveWhitespace">Whether leading and trailing characters are part of an open answer.</param>
    /// <returns>Nonempty final content.</returns>
    /// <exception cref="InvalidOperationException">The final message is absent or empty.</exception>
    private static string ReadContent(JsonElement choice, bool preserveWhitespace)
    {
        if (!choice.TryGetProperty("message", out var message) ||
            !message.TryGetProperty("content", out var content))
        {
            throw new InvalidOperationException("llama-server returned an unexpected completion response.");
        }

        var text = content.GetString();
        if (!preserveWhitespace) text = text?.Trim();
        return string.IsNullOrWhiteSpace(text)
            ? throw new InvalidOperationException("llama-server returned an empty response.")
            : text;
    }
}
