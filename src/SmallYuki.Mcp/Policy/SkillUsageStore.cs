using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Durable local usage index for skill selection and settings.</summary>
public sealed class SkillUsageStore(YukiOptions options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path = Path.Combine(SkillPaths.ApplicationRoot(options), "self-learning", "skill-usage.json");
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<SkillUsageSnapshot> GetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await ReadUnsafeAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SkillUsageSnapshot> RecordUseAsync(string skillId, CancellationToken cancellationToken)
    {
        var normalized = SelfLearningSkillStore.RequiredId(skillId);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = await ReadUnsafeAsync(cancellationToken);
            var now = DateTimeOffset.UtcNow.ToString("O");
            if (!current.BySkillId.TryGetValue(normalized, out var existing))
            {
                existing = new(normalized, 0, null, now);
            }

            var updated = new Dictionary<string, SkillUsageStats>(current.BySkillId, StringComparer.Ordinal)
            {
                [normalized] = existing with
                {
                    UseCount = existing.UseCount + 1,
                    LastUsedAtUtc = now,
                    FirstUsedAtUtc = existing.FirstUsedAtUtc ?? now
                }
            };
            return await WriteUnsafeAsync(updated, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SkillUsageSnapshot> RemoveAsync(string skillId, CancellationToken cancellationToken)
    {
        var normalized = SelfLearningSkillStore.RequiredId(skillId);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = await ReadUnsafeAsync(cancellationToken);
            if (!current.BySkillId.ContainsKey(normalized))
            {
                return current;
            }

            var updated = new Dictionary<string, SkillUsageStats>(current.BySkillId, StringComparer.Ordinal);
            updated.Remove(normalized);
            return await WriteUnsafeAsync(updated, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SkillUsageSnapshot> ReadUnsafeAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        if (!File.Exists(_path))
        {
            return CreateSnapshot(new Dictionary<string, SkillUsageStats>(StringComparer.Ordinal));
        }

        await using var stream = File.OpenRead(_path);
        var persisted = await JsonSerializer.DeserializeAsync<Persisted>(stream, Json, cancellationToken);
        var items = persisted?.Skills?
            .Where(item => !string.IsNullOrWhiteSpace(item.SkillId))
            .Select(item => new SkillUsageStats(
                item.SkillId.Trim().ToLowerInvariant(),
                Math.Max(0, item.UseCount),
                item.LastUsedAtUtc,
                item.FirstUsedAtUtc))
            .ToDictionary(item => item.SkillId, StringComparer.Ordinal) ?? [];
        return CreateSnapshot(items);
    }

    private async Task<SkillUsageSnapshot> WriteUnsafeAsync(
        IReadOnlyDictionary<string, SkillUsageStats> items,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var ordered = items.Values.OrderBy(item => item.SkillId, StringComparer.Ordinal).ToArray();
        var temp = _path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(new Persisted(ordered), Json), cancellationToken);
        File.Move(temp, _path, true);
        return CreateSnapshot(items);
    }

    private static SkillUsageSnapshot CreateSnapshot(IReadOnlyDictionary<string, SkillUsageStats> items)
    {
        var ordered = items.Values.OrderBy(item => item.SkillId, StringComparer.Ordinal).ToArray();
        var revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(ordered, Json))))[..16].ToLowerInvariant();
        return new(revision, items);
    }

    private sealed record Persisted(IReadOnlyList<SkillUsageStats> Skills);
}
