using System.Text.Json.Serialization;

namespace SmallYuki.Mcp;

/// <summary>OpenAI-compatible skill document persisted as JSON on disk.</summary>
public sealed record OpenAiSkillDocument(
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("instructions")] string Instructions,
    [property: JsonPropertyName("metadata")] OpenAiSkillYukiMetadata Metadata);

public sealed record OpenAiSkillYukiMetadata(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("triggers")] IReadOnlyList<string> Triggers,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("created_at_utc")] string? CreatedAtUtc = null);

public static class OpenAiSkillSchema
{
    public const string Version = "openai-skill/v1";
    public const string SourceBuiltin = "builtin";
    public const string SourceSelfLearned = "self-learned";
}
