using Apache.Arrow;
using Apache.Arrow.Types;

namespace SmallYuki.Mcp;

/// <summary>Single source of truth for the on-disk LanceDB memory schema.</summary>
internal static class MemoryStorageSchema
{
    public static Schema Create() => new Schema.Builder()
        .Field(new Field("id", StringType.Default, false))
        .Field(new Field("project_id", StringType.Default, false))
        .Field(new Field("kind", StringType.Default, false))
        .Field(new Field("title", StringType.Default, false))
        .Field(new Field("content", StringType.Default, false))
        .Field(new Field("tags_json", StringType.Default, false))
        .Field(new Field("source", StringType.Default, true))
        .Field(new Field("content_hash", StringType.Default, false))
        .Field(new Field("source_date", StringType.Default, true))
        .Field(new Field("created_at", StringType.Default, false))
        .Build();
}
