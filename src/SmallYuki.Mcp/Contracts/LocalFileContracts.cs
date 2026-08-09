namespace SmallYuki.Mcp;

/// <summary>Validated UTF-8 content read from the configured workspace.</summary>
public sealed record LocalFileContent(string Path, string Content, int Bytes);
