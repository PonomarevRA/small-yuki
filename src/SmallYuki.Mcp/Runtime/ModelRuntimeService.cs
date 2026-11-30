using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmallYuki.Mcp;

/// <summary>Current loaded runtime capacity, distinct from configured defaults and a model's training maximum.</summary>
public sealed record ModelRuntimeInfo(string Status, string? Model, string? Name, int? ContextWindowTokens,
    int ConfiguredContextWindowTokens, string Source, DateTimeOffset ObservedAt)
{
    [JsonIgnore] public string? Identity { get; init; }
}

/// <summary>Reads the configured runtime on demand; no model-name table, stale cache or access to weights.</summary>
public sealed class ModelRuntimeService(HttpClient http, YukiOptions options)
{
    /// <summary>Reports unknown on an unavailable or unsupported endpoint; never treats configuration as observed capacity.</summary>
    public async Task<ModelRuntimeInfo> GetAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var response = await http.GetAsync("/props", deadline.Token);
            response.EnsureSuccessStatusCode();
            using var document = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: deadline.Token);
            if (document is null) return Unknown();
            var root = document.RootElement;
            if (!root.TryGetProperty("default_generation_settings", out var settings) ||
                !settings.TryGetProperty("n_ctx", out var size) || !size.TryGetInt32(out var window) || window < 1_024)
                return Unknown();
            var alias = root.TryGetProperty("model_alias", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
            var path = root.TryGetProperty("model_path", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            if (string.IsNullOrWhiteSpace(alias) || string.IsNullOrWhiteSpace(path)) return Unknown();
            var name = Path.GetFileName(path.Replace('\\', '/'));
            var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(alias + "\0" + path + "\0" + window)));
            return new("ready", alias, name, window, options.ContextWindowTokens, "runtime", DateTimeOffset.UtcNow) { Identity = identity };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            return Unknown();
        }
    }

    /// <summary>Retains configured capacity as labelled metadata only, never a generation permission.</summary>
    private ModelRuntimeInfo Unknown() => new("unavailable", null, null, null,
        options.ContextWindowTokens, "unknown", DateTimeOffset.UtcNow);
}
