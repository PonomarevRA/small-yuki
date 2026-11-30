using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Reuses the existing operator grants, policy and pinned transport; remote annotations cannot grant authority.</summary>
public sealed class McpWorkflowReadSession(ApprovedMcpClientManager manager, MiniAssistantReadGrantStore grants,
    string serverId) : IMcpWorkflowReadSession, IAsyncDisposable
{
    private string? _targetFingerprint;
    private PinnedWorkflowMcpConnection? _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    /// <summary>Discovers one granted target, excluding unrelated configured servers and ungranted tool schemas.</summary>
    /// <param name="token">Caller cancellation and discovery deadline.</param>
    /// <returns>Scoped catalog descriptors filtered by the current exact grants.</returns>
    public async Task<IReadOnlyList<ApprovedMcpTool>> ListAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var reviewed = await ReviewedAsync(token);
            if (reviewed.Count == 0) return [];
            var fingerprint = reviewed[0].TargetFingerprint;
            if (_connection is null)
            {
                _connection = await manager.OpenPinnedWorkflowAsync(serverId, fingerprint, token);
                _targetFingerprint = fingerprint;
            }
            else
            {
                if (_targetFingerprint != fingerprint)
                    throw new InvalidOperationException("mcp_target_changed_during_workflow");
                await manager.ValidatePinnedWorkflowAsync(serverId, fingerprint, token);
            }
            _connection.EnsureCatalogCurrent();
            var allowed = reviewed.Select(item => item.ToolName).ToHashSet(StringComparer.Ordinal);
            return _connection.Tools.Where(item => allowed.Contains(item.Name)).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Rechecks the exact grant and uses the same target pin at the transport boundary.</summary>
    /// <param name="toolName">Exact read-granted tool name.</param>
    /// <param name="arguments">Host-validated JSON object; model output cannot choose another target.</param>
    /// <param name="token">Whole-workflow cancellation.</param>
    /// <returns>The normalized transport receipt; no dispatch retry is performed.</returns>
    public async Task<ApprovedMcpToolResult> CallAsync(string toolName, JsonElement arguments, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var grant = (await ReviewedAsync(token)).SingleOrDefault(item => item.ToolName == toolName)
                ?? throw new InvalidOperationException("mcp_read_not_granted");
            if (_connection is null || _targetFingerprint is null || _targetFingerprint != grant.TargetFingerprint)
                throw new InvalidOperationException("mcp_target_changed_during_workflow");
            return await manager.CallWorkflowToolAsync(new(serverId, toolName, arguments), _targetFingerprint, _connection, token);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Closes the child when the workflow completes, fails, or is cancelled.</summary>
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            if (_connection is not null) await _connection.DisposeAsync();
        }
        finally
        {
            _gate.Release();
        }
    }


    /// <summary>Reads only this target's exact grants and rejects inconsistent pins before starting a child.</summary>
    private async Task<IReadOnlyList<MiniAssistantReadGrant>> ReviewedAsync(CancellationToken token)
    {
        var selected = (await grants.ReadAsync(token)).Where(item => item.ServerId == serverId).ToArray();
        if (selected.Select(item => item.TargetFingerprint).Distinct(StringComparer.Ordinal).Count() > 1)
            throw new InvalidOperationException("mcp_target_grants_inconsistent");
        return selected;
    }
}
