using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>One operator-reviewed capability pinned to the complete approved target configuration.</summary>
public sealed record MiniAssistantReadGrant(string ServerId, string ToolName, string TargetFingerprint);

/// <summary>
/// Read-only operator file. No public API writes grants; an unset or absent path grants nothing.
/// Invalid, oversized, duplicate, or symlinked files fail closed. This is configuration trust, not binary attestation.
/// </summary>
public sealed class MiniAssistantReadGrantStore
{
    public const string SchemaVersion = "small-yuki/mini-read-capabilities-v1";
    private const int MaximumFileBytes = 65_536;
    private readonly string? _path;

    /// <summary>Uses only the explicit operator setting; no installed service or BCS target is enabled by default.</summary>
    public MiniAssistantReadGrantStore(string? path = null)
    {
        _path = path ?? Environment.GetEnvironmentVariable("SMALL_YUKI_MINI_READ_CAPABILITIES_PATH");
    }

    /// <summary>Reads at most 64 KiB and returns at most 64 exact grants, without executing any MCP server.</summary>
    public async Task<IReadOnlyList<MiniAssistantReadGrant>> ReadAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_path)) return [];
        if (!Path.IsPathFullyQualified(_path)) throw new InvalidDataException("Invalid mini capability file.");
        var info = new FileInfo(_path);
        if (info.LinkTarget is not null) throw new InvalidDataException("Invalid mini capability file.");
        if (!info.Exists) return [];
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(_path);
            if ((mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
                throw new InvalidDataException("Mini capability file must not be writable by other users.");
        }
        await using var stream = File.OpenRead(_path);
        var bytes = new byte[MaximumFileBytes + 1];
        var count = 0;
        while (count < bytes.Length)
        {
            var read = await stream.ReadAsync(bytes.AsMemory(count), cancellationToken);
            if (read == 0) break;
            count += read;
        }
        if (count > MaximumFileBytes) throw new InvalidDataException("Mini capability file is too large.");
        using var document = JsonDocument.Parse(bytes.AsMemory(0, count), new JsonDocumentOptions { MaxDepth = 5 });
        return Parse(document.RootElement);
    }

    /// <summary>Validates an exact closed envelope and copies its grant values into immutable records.</summary>
    private static IReadOnlyList<MiniAssistantReadGrant> Parse(JsonElement root)
    {
        if (!HasKeys(root, "schemaVersion", "grants") ||
            root.GetProperty("schemaVersion").ValueKind != JsonValueKind.String || root.GetProperty("schemaVersion").GetString() != SchemaVersion)
            throw new InvalidDataException("Invalid mini capability schema.");
        var grants = root.GetProperty("grants");
        if (grants.ValueKind != JsonValueKind.Array || grants.GetArrayLength() > 64)
            throw new InvalidDataException("Invalid mini capability grants.");
        var result = new List<MiniAssistantReadGrant>();
        var pairs = new HashSet<(string, string)>();
        foreach (var grant in grants.EnumerateArray())
        {
            if (!HasKeys(grant, "serverId", "toolName", "targetFingerprint"))
                throw new InvalidDataException("Invalid mini capability grant.");
            var serverId = String(grant, "serverId");
            var toolName = String(grant, "toolName");
            var fingerprint = String(grant, "targetFingerprint");
            if (!MiniAssistantReadCapabilities.ValidIdentifier(serverId) || !MiniAssistantReadCapabilities.ValidIdentifier(toolName) ||
                !ValidFingerprint(fingerprint) || !pairs.Add((serverId, toolName)))
                throw new InvalidDataException("Invalid mini capability identity.");
            result.Add(new MiniAssistantReadGrant(serverId, toolName, fingerprint));
        }
        return result.AsReadOnly();
    }

    /// <summary>Rejects missing, duplicate and unknown keys instead of silently ignoring operator mistakes.</summary>
    private static bool HasKeys(JsonElement value, params string[] keys)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!keys.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name)) return false;
        }
        return seen.Count == keys.Length;
    }

    /// <summary>Requires a string without coercing numbers or nested JSON into an identifier.</summary>
    private static string String(JsonElement value, string name)
    {
        var field = value.GetProperty(name);
        if (field.ValueKind != JsonValueKind.String) throw new InvalidDataException("Invalid mini capability value.");
        return field.GetString()!;
    }

    /// <summary>Accepts only the lowercase SHA-256 format emitted by MiniAssistantTargetFingerprint.</summary>
    private static bool ValidFingerprint(string value)
    {
        if (value.Length != 64) return false;
        foreach (var character in value)
        {
            if (character is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        }
        return true;
    }
}
