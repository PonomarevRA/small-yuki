namespace SmallYuki.Mcp;

/// <summary>Feature-specific MCP facade for model-assisted static app planning.</summary>
public sealed class YukiAppDesignToolService(ModelAssistedAppDesigner designer, LocalPolicyStore policy)
{
    /// <summary>Runs the read-only model design pipeline only when local model use is allowed by policy.</summary>
    public async Task<ModelAppDesign> DesignAsync(ModelAppDesignRequest request, CancellationToken cancellationToken)
    {
        await policy.EnsureEnabledAsync(YukiCapability.Summarize, cancellationToken);
        return await designer.DesignAsync(request, cancellationToken);
    }
}
