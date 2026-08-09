namespace SmallYuki.Mcp;

/// <summary>Discoverable capability offered to a larger agent through the local MCP transport.</summary>
public sealed record A2aDelegationCapability(
    string Id,
    string McpTool,
    IReadOnlyList<string> TaskKinds,
    string InputBoundary,
    string ResultContract);

/// <summary>
/// A compact A2A-shaped capability card transported over MCP stdio. It describes only declared local tools and
/// boundaries; it is not a network A2A server and cannot grant Yuki additional authority.
/// </summary>
public sealed record A2aDelegationCapabilityCard(
    string Protocol,
    string Transport,
    IReadOnlyList<A2aDelegationCapability> Capabilities);
