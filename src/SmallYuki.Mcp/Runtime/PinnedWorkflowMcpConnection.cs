using ModelContextProtocol.Client;

namespace SmallYuki.Mcp;

/// <summary>Owns one initialized client and catalog for one reviewed workflow.</summary>
internal sealed class PinnedWorkflowMcpConnection : IAsyncDisposable
{
    private readonly IAsyncDisposable _catalogSubscription;
    private int _catalogChanged;

    internal PinnedWorkflowMcpConnection(McpClient client)
    {
        Client = client;
        _catalogSubscription = client.RegisterNotificationHandler("notifications/tools/list_changed", (_, _) =>
        {
            Interlocked.Exchange(ref _catalogChanged, 1);
            return ValueTask.CompletedTask;
        });
    }

    internal McpClient Client { get; }
    internal IReadOnlyList<ApprovedMcpTool> Tools { get; set; } = [];

    /// <summary>Prevents a workflow from using a catalog after the server announces a change.</summary>
    internal void EnsureCatalogCurrent()
    {
        if (Volatile.Read(ref _catalogChanged) != 0)
            throw new InvalidOperationException("mcp_catalog_changed_during_workflow");
    }

    /// <summary>Releases the notification handler and its stdio child.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await _catalogSubscription.DisposeAsync();
        }
        finally
        {
            await Client.DisposeAsync();
        }
    }
}
