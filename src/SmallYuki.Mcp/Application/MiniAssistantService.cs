namespace SmallYuki.Mcp;

/// <summary>Shared public policy/grant wrapper. It never adds history, transcript, tools, permissions or an implicit target.</summary>
public sealed class MiniAssistantService(
    ILocalModelCompleter model, LocalPolicyStore policyStore, MiniAssistantReadGrantStore grants,
    ApprovedMcpClientManager manager, MiniAssistantOptions options)
{
    /// <summary>Runs the one-shot profile within one total deadline, including policy/grant IO; returns only safe local error codes.</summary>
    public async Task<MiniAssistantResult> ExecuteAsync(MiniAssistantRequest request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(options.TotalTimeout);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            var policy = await policyStore.GetAsync(deadline.Token);
            var capability = request?.Kind is "extract" or MiniAssistantSourceSelection.Kind ? YukiCapability.Extract : YukiCapability.Summarize;
            if (!policy.IsEnabled(capability) || (request?.Kind == "approved_read" && !policy.IsEnabled(YukiCapability.McpClient)))
                return Rejected("policy_disabled");
            var registry = new MiniAssistantReadCapabilities();
            IMiniAssistantReadExecutor? reader = null;
            if (request?.Kind == "approved_read" && request.ApprovedRead is { Approved: true } read &&
                request.Input is { Length: > 0 } && request.Input.Length <= options.MaximumInputCharacters)
            {
                var grant = (await grants.ReadAsync(deadline.Token)).SingleOrDefault(item =>
                    item.ServerId == read.ServerId && item.ToolName == read.ToolName);
                if (grant is not null)
                {
                    registry = new MiniAssistantReadCapabilities([new(grant.ServerId, grant.ToolName)]);
                    reader = new MiniAssistantApprovedReadExecutor(manager.CallApprovedToolPinnedAsync, grant.TargetFingerprint);
                }
            }
            var executor = new MiniAssistantExecutor(model, registry, reader, options);
            var result = await executor.ExecuteAsync(request!, deadline.Token);
            if (result.Status == "cancelled" && !cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
                return result with { Status = "timed_out", Provenance = result.Provenance with { Error = "deadline_exceeded" } };
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Rejected("caller_cancelled") with { Status = "cancelled" };
        }
        catch (OperationCanceledException)
        {
            return Rejected("deadline_exceeded") with { Status = "timed_out" };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return Rejected("capabilities_or_policy_unavailable");
        }
    }

    /// <summary>
    /// Lists only currently enabled, granted, allowlisted and fingerprint-matching pairs. Configuration reads
    /// never start a child or call a model; stale grants are omitted and actual dispatch rechecks the pin.
    /// </summary>
    public async Task<MiniAssistantCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken)
    {
        var policy = new MiniAssistantPolicy(false, false, false);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(options.TotalTimeout);
        try
        {
            var current = await policyStore.GetAsync(deadline.Token);
            policy = new(current.SummarizeEnabled, current.ExtractEnabled, current.McpClientEnabled);
            if (!policy.SummarizeEnabled || !policy.McpClientEnabled) return Capabilities(policy, []);
            var reviewed = await grants.ReadAsync(deadline.Token);
            if (reviewed.Count == 0) return Capabilities(policy, []);
            var configuration = await manager.GetConfigurationAsync(deadline.Token);
            var servers = (configuration.Servers ?? []).ToDictionary(server => server.Id, StringComparer.Ordinal);
            var eligible = new List<MiniAssistantEligibleRead>();
            foreach (var grant in reviewed)
            {
                if (!servers.TryGetValue(grant.ServerId, out var server) ||
                    !server.SafeAllowedTools.Contains(grant.ToolName, StringComparer.Ordinal)) continue;
                try
                {
                    if (MiniAssistantTargetFingerprint.Compute(server) == grant.TargetFingerprint)
                        eligible.Add(new(grant.ServerId, grant.ToolName));
                }
                catch (ArgumentException) { /* Implicit/invalid target identity cannot become eligible. */ }
            }
            return Capabilities(policy, eligible.AsReadOnly());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return Capabilities(policy, [], "deadline_exceeded"); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return Capabilities(policy, [], "capabilities_or_policy_unavailable");
        }
    }

    /// <summary>Builds a bounded safe discovery result without serializing any operator grant or launch configuration.</summary>
    private MiniAssistantCapabilities Capabilities(MiniAssistantPolicy policy, IReadOnlyList<MiniAssistantEligibleRead> eligible, string? error = null)
    {
        var budgets = new MiniAssistantBudgets(options.MaximumInputCharacters, options.MaximumArgumentCharacters,
            options.MaximumToolResultCharacters, options.MaximumOutputCharacters, options.MaximumOutputTokens,
            (long)options.TotalTimeout.TotalMilliseconds);
        return new("small-yuki/mini-assistant-capabilities-v1", budgets, policy, eligible, error);
    }

    /// <summary>Pre-dispatch denial: no model/adapter call or tool identity is asserted.</summary>
    private static MiniAssistantResult Rejected(string error) =>
        new("rejected", null, [], 0, new(false, false, 0, null, null, error, false));
}
