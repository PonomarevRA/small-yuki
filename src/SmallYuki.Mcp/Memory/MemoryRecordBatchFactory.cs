using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Apache.Arrow;
using Apache.Arrow.Arrays;

namespace SmallYuki.Mcp;

/// <summary>Maps a memory domain object into the Arrow batch required by LanceDB.</summary>
internal static class MemoryRecordBatchFactory
{
    public static RecordBatch Create(Schema schema, MemoryItem item)
    {
        var values = schema.FieldsList
            .Select(field => CreateValue(field.Name, item))
            .ToArray();

        return new RecordBatch(schema, values, 1);
    }

    private static IArrowArray CreateValue(string name, MemoryItem item) => name switch
    {
        "id" => Value(item.Id),
        "project_id" => Value(item.ProjectId),
        "kind" => Value(item.Kind),
        "title" => Value(item.Title),
        "content" => Value(item.Content),
        "tags_json" => Value(JsonSerializer.Serialize(item.Tags)),
        "source" => Value(item.Source),
        "content_hash" => Value(item.Fingerprint ?? ContentFingerprint(item.Content)),
        "source_date" => Value(item.SourceDate?.ToString("yyyy-MM-dd")),
        "created_at" => Value(item.CreatedAt.ToString("O")),
        _ => throw new InvalidOperationException($"Unsupported memory storage column '{name}'.")
    };

    private static StringArray Value(string? value) => new StringArray.Builder().Append(value).Build();

    public static string ContentFingerprint(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}
