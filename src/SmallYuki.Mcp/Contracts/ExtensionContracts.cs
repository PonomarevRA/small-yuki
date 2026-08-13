namespace SmallYuki.Mcp;

/// <summary>
/// Strict, host-owned manifest read from a declarative TypeScript extension package. The host never evaluates
/// extension source: an extension may describe known capabilities, but it cannot add prompts, processes, network
/// access, or arbitrary MCP handlers.
/// </summary>
public sealed record YukiExtensionManifest(
    string? SchemaVersion,
    string? Id,
    string? Name,
    string? Version,
    string? Description,
    YukiExtensionIntegrityManifest? Integrity,
    IReadOnlyList<YukiExtensionScenarioManifest>? Scenarios = null,
    IReadOnlyList<YukiExtensionToolManifest>? McpTools = null);

/// <summary>Hashes of package payload files. The manifest source itself is identified separately by the host.</summary>
public sealed record YukiExtensionIntegrityManifest(
    string? Algorithm,
    IReadOnlyDictionary<string, string>? Files);

/// <summary>Declarative scenario mapped exclusively to code-owned bounded stage ids.</summary>
public sealed record YukiExtensionScenarioManifest(
    string? Id,
    string? Title,
    string? Description,
    IReadOnlyList<string>? Steps);

/// <summary>
/// Declares a capability already implemented by the host. <see cref="Kind"/> is an allow-listed dispatch kind;
/// the package supplies neither executable code nor a model prompt.
/// </summary>
public sealed record YukiExtensionToolManifest(
    string? Id,
    string? Title,
    string? Description,
    string? Kind,
    string? ScenarioId = null);

/// <summary>Visible local marketplace state for an installed package.</summary>
public sealed record YukiExtensionInfo(
    string Id,
    string Name,
    string Version,
    string Description,
    bool IsEnabled,
    bool IsFirstParty,
    string ManifestSha256,
    IReadOnlyList<string> Capabilities,
    string Status = "enabled",
    string? FailureReason = null,
    bool IsActive = false,
    bool RestartRequired = false);

/// <summary>Host-resolved extension tool. Its name is deterministic and cannot be supplied by extension code.</summary>
public sealed record YukiExtensionToolInfo(
    string ExtensionId,
    string Id,
    string Name,
    string Title,
    string Description,
    string Kind,
    string? ScenarioId);

/// <summary>State changes are restart-gated because MCP tools are bound once during process startup.</summary>
public sealed record YukiExtensionStateChange(string ExtensionId, bool DesiredEnabled, bool RestartRequired = true);
