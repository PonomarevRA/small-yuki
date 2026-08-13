using System.Security.Cryptography;
using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>
/// Issues durable opaque tokens for a small, verified subset of a Scout file map. The token registry stores the
/// private workspace path locally; browser clients receive only a signed random token and a safe display name.
/// </summary>
public sealed class WorkspaceAttachmentService(YukiOptions options, LocalFileReader fileReader, LocalPolicyStore policy)
{
    private const int MaximumAttachments = 5;
    private const int PreviewCharacterLimit = 12_000;
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".html", ".htm", ".md", ".markdown", ".js", ".mjs", ".cjs"
    };
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _registryPath = Path.Combine(options.DataPath, "workspace-attachment-tokens.json");
    private readonly string _keyPath = Path.Combine(options.DataPath, "workspace-attachment-signing.key");
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Creates at most five attachments from a normal-chat Scout map after policy and UTF-8 validation.</summary>
    public async Task<IReadOnlyList<ChatAttachment>> CreateForFileMapAsync(
        string chatId,
        IReadOnlyList<WorkspaceFileCandidate> map,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(chatId) || map.Count == 0 || !(await policy.GetAsync(cancellationToken)).IsEnabled(YukiCapability.FileRead))
        {
            return [];
        }

        var selected = map
            .Where(candidate => IsAllowed(candidate.Path) && candidate.Bytes <= TextLimits.FileReadMaximumBytes)
            .GroupBy(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Take(MaximumAttachments)
            .ToArray();
        if (selected.Length == 0)
        {
            return [];
        }

        var verified = new List<LocalFileContent>(selected.Length);
        foreach (var candidate in selected)
        {
            try
            {
                // Reuse the policy-aware reader so attachment issuance has the same path, symlink, size, and UTF-8 checks.
                verified.Add(await fileReader.ReadAsync(candidate.Path, cancellationToken));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                // A changing workspace must not turn a failed candidate into a guessed attachment.
            }
        }

        if (verified.Count == 0)
        {
            return [];
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var registry = await ReadRegistryNoLockAsync(cancellationToken);
            var key = await ReadOrCreateKeyNoLockAsync(cancellationToken);
            var now = DateTimeOffset.UtcNow;
            var attachments = new List<ChatAttachment>(verified.Count);
            foreach (var file in verified)
            {
                var id = Guid.NewGuid().ToString("N");
                var token = Sign(id, key);
                var name = Path.GetFileName(file.Path);
                var kind = Path.GetExtension(file.Path).ToLowerInvariant();
                registry.Attachments.Add(new PersistedAttachment(id, chatId, file.Path, name, kind, file.Bytes, now));
                attachments.Add(ToPublicAttachment(token, name, kind, file.Bytes));
            }

            await SaveRegistryNoLockAsync(registry, cancellationToken);
            return attachments;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Resolves one signed token and rechecks the current file against FileRead policy before exposing text.</summary>
    public async Task<ChatAttachmentPreview> ReadPreviewAsync(string token, CancellationToken cancellationToken)
    {
        var resolved = await ResolveAsync(token, cancellationToken);
        var content = await fileReader.ReadAsync(resolved.RelativePath, cancellationToken);
        EnsureCurrentFileAllowed(content, resolved);
        var preview = content.Content.Length <= PreviewCharacterLimit ? content.Content : content.Content[..PreviewCharacterLimit] + "…";
        return new ChatAttachmentPreview(resolved.Name, resolved.Kind, preview, content.Content.Length, preview.Length != content.Content.Length);
    }

    /// <summary>Resolves one signed token and rechecks the current file before a download response is built.</summary>
    public async Task<(ChatAttachment Attachment, LocalFileContent Content)> ReadDownloadAsync(string token, CancellationToken cancellationToken)
    {
        var resolved = await ResolveAsync(token, cancellationToken);
        var content = await fileReader.ReadAsync(resolved.RelativePath, cancellationToken);
        EnsureCurrentFileAllowed(content, resolved);
        return (ToPublicAttachment(token, resolved.Name, resolved.Kind, content.Bytes), content);
    }

    /// <summary>Revokes server-side tokens for a deleted normal chat so stale browser links stop resolving.</summary>
    public async Task RevokeChatAsync(string chatId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(chatId))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var registry = await ReadRegistryNoLockAsync(cancellationToken);
            if (registry.Attachments.RemoveAll(attachment => string.Equals(attachment.ChatId, chatId, StringComparison.Ordinal)) > 0)
            {
                await SaveRegistryNoLockAsync(registry, cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<PersistedAttachment> ResolveAsync(string token, CancellationToken cancellationToken)
    {
        var id = ValidateToken(token);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var key = await ReadOrCreateKeyNoLockAsync(cancellationToken);
            if (!IsSignatureValid(token, id, key))
            {
                throw new FileNotFoundException("Attachment was not found.");
            }

            var attachment = (await ReadRegistryNoLockAsync(cancellationToken)).Attachments
                .SingleOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));
            return attachment ?? throw new FileNotFoundException("Attachment was not found.");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<AttachmentRegistry> ReadRegistryNoLockAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_registryPath))
        {
            return new AttachmentRegistry([]);
        }

        await using var stream = File.OpenRead(_registryPath);
        var persisted = await JsonSerializer.DeserializeAsync<AttachmentRegistry>(stream, SerializerOptions, cancellationToken);
        return new AttachmentRegistry((persisted?.Attachments ?? []).Where(IsValid).ToList());
    }

    private async Task SaveRegistryNoLockAsync(AttachmentRegistry registry, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_registryPath)!);
        var temporaryPath = _registryPath + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(registry, SerializerOptions), cancellationToken);
        File.Move(temporaryPath, _registryPath, overwrite: true);
    }

    private async Task<byte[]> ReadOrCreateKeyNoLockAsync(CancellationToken cancellationToken)
    {
        if (File.Exists(_keyPath))
        {
            var existing = await File.ReadAllBytesAsync(_keyPath, cancellationToken);
            if (existing.Length == 32)
            {
                return existing;
            }

            throw new InvalidOperationException("Local attachment signing key is invalid.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_keyPath)!);
        var key = RandomNumberGenerator.GetBytes(32);
        await File.WriteAllBytesAsync(_keyPath, key, cancellationToken);
        return key;
    }

    private static ChatAttachment ToPublicAttachment(string token, string name, string kind, int bytes) => new(
        token,
        name,
        kind,
        bytes,
        $"/api/chat-attachments/{Uri.EscapeDataString(token)}/preview",
        $"/api/chat-attachments/{Uri.EscapeDataString(token)}/download");

    private static bool IsAllowed(string path) => AllowedExtensions.Contains(Path.GetExtension(path));

    private static bool IsValid(PersistedAttachment attachment) =>
        attachment.Id.Length == 32 && attachment.Id.All(Uri.IsHexDigit) &&
        !string.IsNullOrWhiteSpace(attachment.ChatId) &&
        !string.IsNullOrWhiteSpace(attachment.RelativePath) &&
        !Path.IsPathRooted(attachment.RelativePath) &&
        IsAllowed(attachment.RelativePath);

    private static void EnsureCurrentFileAllowed(LocalFileContent content, PersistedAttachment attachment)
    {
        if (!IsAllowed(content.Path) || !string.Equals(Path.GetExtension(content.Path), attachment.Kind, StringComparison.OrdinalIgnoreCase))
        {
            throw new FileNotFoundException("Attachment was not found.");
        }
    }

    private static string Sign(string id, byte[] key) => $"{id}.{ToBase64Url(HMACSHA256.HashData(key, System.Text.Encoding.UTF8.GetBytes(id)))}";

    private static string ValidateToken(string? token)
    {
        var parts = token?.Split('.', StringSplitOptions.None);
        if (parts is not [var id, var signature] || id.Length != 32 || !id.All(Uri.IsHexDigit) || signature.Length != 43)
        {
            throw new FileNotFoundException("Attachment was not found.");
        }

        return id;
    }

    private static bool IsSignatureValid(string token, string id, byte[] key)
    {
        var signature = token[(id.Length + 1)..];
        try
        {
            var supplied = FromBase64Url(signature);
            var expected = HMACSHA256.HashData(key, System.Text.Encoding.UTF8.GetBytes(id));
            // Convert.FromBase64String accepts some non-canonical unused trailing bits. Reject those alternative
            // textual representations too, otherwise two different opaque URLs can validate to the same MAC.
            var canonical = ToBase64Url(supplied);
            var suppliedText = System.Text.Encoding.ASCII.GetBytes(signature);
            var canonicalText = System.Text.Encoding.ASCII.GetBytes(canonical);
            return CryptographicOperations.FixedTimeEquals(supplied, expected) &
                CryptographicOperations.FixedTimeEquals(suppliedText, canonicalText);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string ToBase64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(normalized + new string('=', (4 - normalized.Length % 4) % 4));
    }

    private sealed record PersistedAttachment(string Id, string ChatId, string RelativePath, string Name, string Kind, int Bytes, DateTimeOffset CreatedAt);
    private sealed record AttachmentRegistry(List<PersistedAttachment> Attachments);
}
