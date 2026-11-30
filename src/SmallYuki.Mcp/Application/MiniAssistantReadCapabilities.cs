namespace SmallYuki.Mcp;

/// <summary>Exact server/tool pair reviewed by the host as read-only; unrelated to an MCP server's self-reported hints.</summary>
public sealed record MiniAssistantReadCapability(string ServerId, string ToolName);

/// <summary>
/// Immutable, host-created read-only capabilities. Empty by default; arbitrary allowed MCP tool names do not
/// become read-only automatically. Never populate this registry from model output or caller task text.
/// </summary>
public sealed class MiniAssistantReadCapabilities
{
    private readonly HashSet<(string ServerId, string ToolName)> _capabilities = [];

    /// <summary>Copies and validates a trusted host registry; no wildcard or implicit first-party entry is accepted.</summary>
    public MiniAssistantReadCapabilities(IEnumerable<MiniAssistantReadCapability>? capabilities = null)
    {
        foreach (var capability in capabilities ?? [])
        {
            ArgumentNullException.ThrowIfNull(capability);
            if (!ValidIdentifier(capability.ServerId) || !ValidIdentifier(capability.ToolName))
            {
                throw new ArgumentException("Read-only capabilities require exact server and tool identifiers.", nameof(capabilities));
            }
            _capabilities.Add((capability.ServerId, capability.ToolName));
        }
    }

    /// <summary>Checks an exact, case-sensitive pair without starting a process or consulting the model.</summary>
    public bool Contains(string serverId, string toolName) => _capabilities.Contains((serverId, toolName));

    /// <summary>Bounds identifiers and rejects wildcard or control characters before any dispatch.</summary>
    internal static bool ValidIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 || value.Contains('*') || value.Contains('?'))
        {
            return false;
        }
        foreach (var character in value)
        {
            if (char.IsControl(character))
            {
                return false;
            }
        }
        return true;
    }
}
