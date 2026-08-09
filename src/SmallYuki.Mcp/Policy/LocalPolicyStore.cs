using System.Text.Json;

namespace SmallYuki.Mcp;

public sealed class LocalPolicyStore(YukiOptions options)
{
    private readonly string _path = Path.Combine(options.DataPath, "policy.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<LocalPolicy> GetAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
        {
            return LocalPolicy.Default;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var stream = File.OpenRead(_path);
            return await JsonSerializer.DeserializeAsync<LocalPolicy>(stream, SerializerOptions, cancellationToken) ?? LocalPolicy.Default;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(LocalPolicy policy, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var temporaryPath = _path + ".tmp";
            await using (var stream = File.Create(temporaryPath))
            {
                await JsonSerializer.SerializeAsync(stream, policy, SerializerOptions, cancellationToken);
            }

            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task EnsureEnabledAsync(YukiCapability capability, CancellationToken cancellationToken)
    {
        var policy = await GetAsync(cancellationToken);
        if (!policy.IsEnabled(capability))
        {
            throw new InvalidOperationException($"{capability} is disabled by the local control policy.");
        }
    }
}

/// <summary>Locally persisted capability switches; mutating capabilities remain disabled by default.</summary>
public sealed record LocalPolicy(bool SummarizeEnabled, bool ExtractEnabled, bool SearchEnabled, bool MemoryWriteEnabled, bool FileReadEnabled, bool HistoryEnabled = true, bool McpClientEnabled = false, bool FileWriteEnabled = false)
{
    public static LocalPolicy Default { get; } = new(true, true, true, false, true, true);

    public bool IsEnabled(YukiCapability capability) => capability switch
    {
        YukiCapability.Summarize => SummarizeEnabled,
        YukiCapability.Extract => ExtractEnabled,
        YukiCapability.Search => SearchEnabled,
        YukiCapability.MemoryWrite => MemoryWriteEnabled,
        YukiCapability.FileRead => FileReadEnabled,
        YukiCapability.HistoryWrite => HistoryEnabled,
        YukiCapability.McpClient => McpClientEnabled,
        YukiCapability.FileWrite => FileWriteEnabled,
        _ => false
    };
}

public enum YukiCapability
{
    Summarize,
    Extract,
    Search,
    MemoryWrite,
    FileRead,
    HistoryWrite,
    McpClient,
    FileWrite
}
