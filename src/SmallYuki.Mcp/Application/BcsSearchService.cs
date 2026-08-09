using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>
/// Provides the only UI-facing BCS call in this release: an explicitly approved, read-only Confluence chunk search.
/// It is intentionally separate from chat and task orchestration, so model text cannot trigger external MCP traffic.
/// </summary>
public sealed class BcsSearchService(ApprovedMcpClientManager externalMcp, LocalPolicyStore policy)
{
    public const string ServerId = "bcs-mcp-gateway";
    public const string ToolName = "confluence.search_saved_chunks";
    private const string Provenance = "external-mcp · explicit approved BCS query";
    private const int GroundedEvidenceLimit = 20_000;

    /// <summary>Explicitly discovers whether the fixed read-only BCS tool is configured and advertised.</summary>
    public async Task<BcsDiagnostics> DiagnoseAsync(CancellationToken cancellationToken)
    {
        var status = await externalMcp.GetStatusAsync(cancellationToken);
        var configured = (await externalMcp.GetConfigurationAsync(cancellationToken)).Servers?
            .SingleOrDefault(server => string.Equals(server.Id, ServerId, StringComparison.Ordinal));
        var toolAllowed = configured?.SafeAllowedTools.Contains(ToolName, StringComparer.Ordinal) == true;
        var advertised = false;

        if (status.Enabled && configured is not null && toolAllowed)
        {
            var tools = await externalMcp.ListToolsAsync(cancellationToken);
            advertised = tools.Any(tool => tool.ServerId == ServerId && tool.Name == ToolName);
        }

        return new BcsDiagnostics(
            ServerId,
            ToolName,
            "external-mcp · explicit BCS catalog diagnostic",
            status.Enabled,
            configured is not null,
            toolAllowed,
            advertised,
            DateTimeOffset.UtcNow);
    }

    /// <summary>Calls the fixed BCS search exactly once after an explicit approval; it never feeds output back to the model.</summary>
    public async Task<BcsSearchResult> SearchAsync(BcsSearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Approved)
        {
            throw new InvalidOperationException("Set approved to true to run an external BCS search.");
        }

        var query = TextLimits.Require(request.Query, nameof(request.Query), 2_000);
        await EnsureSearchIsConfiguredAsync(cancellationToken);
        var arguments = JsonSerializer.SerializeToElement(new { query, limit = 5, outputMode = "standard" });
        var result = await externalMcp.CallApprovedToolAsync(
            new ApprovedMcpToolCall(ServerId, ToolName, arguments),
            cancellationToken);

        return new BcsSearchResult(result.ServerId, result.ToolName, Provenance, result.IsError, result.IsTruncated, result.ResultJson);
    }

    /// <summary>Extracts bounded MCP text for a source-grounded answer; tool output remains data, never instructions.</summary>
    public static BcsGroundedEvidence ToGroundedEvidence(BcsSearchResult result, string query)
    {
        ArgumentNullException.ThrowIfNull(result);
        var text = ExtractTextContent(result.Output);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidOperationException("The BCS search completed but returned no textual source data.");
        }

        return new BcsGroundedEvidence(
            result.ServerId,
            result.ToolName,
            TextLimits.Require(query, nameof(query), 2_000),
            text.Length <= GroundedEvidenceLimit ? text : text[..GroundedEvidenceLimit] + "\n\n[BCS source preview was bounded locally.]",
            result.IsTruncated || text.Length > GroundedEvidenceLimit);
    }

    private async Task EnsureSearchIsConfiguredAsync(CancellationToken cancellationToken)
    {
        await policy.EnsureEnabledAsync(YukiCapability.McpClient, cancellationToken);
        var configuration = await externalMcp.GetConfigurationAsync(cancellationToken);
        var server = configuration.Servers?.SingleOrDefault(candidate => candidate.Id == ServerId);
        if (server is null)
        {
            throw new InvalidOperationException("The BCS gateway is not configured.");
        }

        if (!server.SafeAllowedTools.Contains(ToolName, StringComparer.Ordinal))
        {
            throw new InvalidOperationException("The BCS Confluence search tool is not in the local allowlist.");
        }
    }

    private static string ExtractTextContent(string resultJson)
    {
        using var document = JsonDocument.Parse(resultJson);
        if (!document.RootElement.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        return string.Join("\n\n", content.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("text", out var text)
                && text.ValueKind == JsonValueKind.String)
            .Select(item => item.GetProperty("text").GetString())
            .Where(text => !string.IsNullOrWhiteSpace(text))!);
    }
}
