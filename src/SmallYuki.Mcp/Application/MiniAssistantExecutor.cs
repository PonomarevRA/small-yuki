using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>
/// Additive fast profile: one explicitly selected read at most, followed by one generation at most.
/// No planner, retry, repair, continuation, telemetry payload, policy write, or public tool registration is performed.
/// </summary>
public sealed class MiniAssistantExecutor
{
    private readonly ILocalModelCompleter _model;
    private readonly IMiniAssistantReadExecutor? _reader;
    private readonly MiniAssistantReadCapabilities _capabilities;
    private readonly MiniAssistantOptions _options;

    /// <summary>Receives host-owned dependencies and budgets; the default read-only registry grants no tools.</summary>
    public MiniAssistantExecutor(
        ILocalModelCompleter model,
        MiniAssistantReadCapabilities? capabilities = null,
        IMiniAssistantReadExecutor? reader = null,
        MiniAssistantOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        _reader = reader;
        _capabilities = capabilities ?? new MiniAssistantReadCapabilities();
        _options = options ?? new MiniAssistantOptions();
        _options.Validate();
    }

    /// <summary>
    /// Validates before dispatch and applies one total timeout, including tool and model waits.
    /// Cancellation suppresses synthesis and late results even when a dependency ignores its token;
    /// an uncooperative dependency may still be running, so cancellation is never proof of non-dispatch.
    /// </summary>
    public async Task<MiniAssistantResult> ExecuteAsync(MiniAssistantRequest request, CancellationToken cancellationToken)
    {
        var execution = new Execution();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_options.TotalTimeout);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            var validationError = Validate(request, out var approvedCall);
            if (validationError is not null)
            {
                return execution.Result("rejected", validationError);
            }

            string? toolText = null;
            if (approvedCall is not null)
            {
                var readFailure = await ReadAsync(approvedCall, execution, deadline.Token);
                if (readFailure.Result is not null)
                {
                    return readFailure.Result;
                }
                toolText = readFailure.Text;
            }

            deadline.Token.ThrowIfCancellationRequested();
            MiniAssistantEvidenceCatalog? evidence = null;
            if (request.Kind == "extract")
            {
                evidence = MiniAssistantEvidenceCatalog.Create(request.Input);
                if (evidence is null) return execution.Result("rejected", "extract_candidate_limit");
            }
            var data = evidence is null
                ? JsonSerializer.Serialize(new { input = request.Input, toolText })
                : evidence.ToModelData();
            if (request.Kind == MiniAssistantSourceSelection.Kind)
            {
                if (_model is not ISourceSelectionCompleter selector)
                    return execution.Result("rejected", "source_selection_unavailable");

                execution.ModelCalls = 1;
                var selection = selector.SelectSourceIdsAsync(request.Input, request.CandidateIds!,
                    _options.MaximumOutputTokens, deadline.Token);
                var selected = await AwaitBoundedAsync(selection, deadline.Token);
                deadline.Token.ThrowIfCancellationRequested();
                return ValidateOutput(request, selected, execution, null);
            }
            execution.ModelCalls = 1;
            var generation = _model.CompleteAsync(
                MiniAssistantProtocol.Instruction(request.Kind), data, _options.MaximumOutputTokens, deadline.Token);
            var response = await AwaitBoundedAsync(generation, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            return ValidateOutput(request, response, execution, evidence);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return execution.Result("cancelled", "caller_cancelled");
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            return execution.Result("timed_out", "deadline_exceeded");
        }
        catch (OperationCanceledException)
        {
            return execution.Result("failed", "dependency_cancelled");
        }
        catch (Exception)
        {
            // Exception messages can include credentials, prompts or response bodies. Only a fixed local code leaves this seam.
            var error = execution.ModelCalls > 0 ? "model_failed" : "read_failed";
            return execution.Result("failed", error);
        }
    }

    /// <summary>Checks closed kinds, approval, immutable read capabilities, and argument budgets before any dependency runs.</summary>
    private string? Validate(MiniAssistantRequest? request, out ApprovedMcpToolCall? approvedCall)
    {
        approvedCall = null;
        if (request is null || request.Kind is not ("answer" or "summary" or "extract" or "approved_read" or MiniAssistantSourceSelection.Kind))
        {
            return "unsupported_kind";
        }
        if (string.IsNullOrWhiteSpace(request.Input) || request.Input.Length > _options.MaximumInputCharacters)
        {
            return "input_limit";
        }
        if (request.Kind == MiniAssistantSourceSelection.Kind &&
            !MiniAssistantSourceSelection.ValidCandidates(request.CandidateIds))
            return "invalid_candidate_ids";
        if (request.Kind != MiniAssistantSourceSelection.Kind && request.CandidateIds is not null)
            return "unexpected_candidate_ids";
        if (request.Kind != "approved_read")
        {
            return request.ApprovedRead is null ? null : "unexpected_read";
        }
        var read = request.ApprovedRead;
        if (read is null || !read.Approved)
        {
            return "approval_required";
        }
        if (!MiniAssistantReadCapabilities.ValidIdentifier(read.ServerId) || !MiniAssistantReadCapabilities.ValidIdentifier(read.ToolName))
        {
            return "invalid_read_identifier";
        }
        if (!_capabilities.Contains(read.ServerId, read.ToolName))
        {
            return "read_capability_denied";
        }
        if (_reader is null)
        {
            return "read_adapter_unavailable";
        }
        try
        {
            if (read.Arguments.ValueKind != JsonValueKind.Object)
            {
                return "invalid_arguments";
            }
            var argumentsJson = read.Arguments.GetRawText();
            if (argumentsJson.Length > _options.MaximumArgumentCharacters)
            {
                return "argument_limit";
            }
            using var document = JsonDocument.Parse(argumentsJson, new JsonDocumentOptions { MaxDepth = 16 });
            approvedCall = new ApprovedMcpToolCall(read.ServerId, read.ToolName, document.RootElement.Clone());
            return null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ObjectDisposedException)
        {
            return "invalid_arguments";
        }
    }

    /// <summary>Attempts one read and trusts only the adapter receipt for dispatch confirmation; failures never trigger synthesis.</summary>
    private async Task<(MiniAssistantResult? Result, string? Text)> ReadAsync(
        ApprovedMcpToolCall call, Execution execution, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        execution.ToolAttempted = true;
        execution.ServerId = call.ServerId;
        execution.ToolName = call.ToolName;
        execution.ActualCall = null;
        var read = _reader!.ExecuteAsync(call, cancellationToken);
        var outcome = await AwaitBoundedAsync(read, cancellationToken);
        execution.ActualCall = outcome.Dispatch switch
        {
            MiniAssistantDispatch.Confirmed => true,
            MiniAssistantDispatch.NotDispatched => false,
            _ => null
        };
        cancellationToken.ThrowIfCancellationRequested();
        execution.Truncated = outcome.IsTruncated;
        if (outcome.Dispatch != MiniAssistantDispatch.Confirmed || outcome.IsError)
        {
            return (execution.Result("tool_failed", "read_not_completed"), null);
        }
        if (outcome.IsTruncated)
        {
            return (execution.Result("tool_failed", "read_truncated"), null);
        }
        if (!MiniAssistantProtocol.TryReadToolText(outcome.Content, _options.MaximumToolResultCharacters, out var text, out var truncated))
        {
            execution.Truncated = truncated;
            return (execution.Result("tool_failed", truncated ? "read_result_limit" : "invalid_read_result"), null);
        }
        return (null, text);
    }

    /// <summary>
    /// Validates one generation and resolves extraction IDs into host-owned text without repair or another model call.
    /// </summary>
    /// <param name="request">The validated caller operation and source text.</param>
    /// <param name="response">Model output and the runtime truncation receipt.</param>
    /// <param name="execution">Host-owned dispatch and generation counters.</param>
    /// <param name="evidence">The request-local source mapping for extraction; null for other operations.</param>
    /// <returns>An accepted bounded result or a fixed-code rejection with no usable content.</returns>
    private MiniAssistantResult ValidateOutput(MiniAssistantRequest request, LlamaResult response, Execution execution, MiniAssistantEvidenceCatalog? evidence)
    {
        execution.Truncated = response.IsTruncated || response.Content?.Length > _options.MaximumOutputCharacters;
        if (execution.Truncated)
        {
            return execution.Result("invalid_output", "output_limit");
        }
        if (string.IsNullOrWhiteSpace(response.Content))
        {
            return execution.Result("invalid_output", "empty_output");
        }
        IReadOnlyList<MiniAssistantExtractItem> items = [];
        var content = response.Content;
        if (request.Kind == MiniAssistantSourceSelection.Kind &&
            (response.FinishReason != "stop" || !MiniAssistantSourceSelection.ValidOutput(content, request.CandidateIds!)))
            return execution.Result("invalid_output", "invalid_source_ids");
        if (request.Kind == "extract")
        {
            if (evidence is null || !evidence.TryResolve(response.Content, out items))
                return execution.Result("invalid_output", "invalid_extract");
            content = JsonSerializer.Serialize(items, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            // Resolving short IDs may expand the result; enforce the public output budget again.
            if (content.Length > _options.MaximumOutputCharacters)
            {
                execution.Truncated = true;
                return execution.Result("invalid_output", "output_limit");
            }
        }
        return execution.Result("completed", null, content, items);
    }

    /// <summary>Bounds waiting even for a noncooperative dependency and observes a later fault without launching more work.</summary>
    private static async Task<T> AwaitBoundedAsync<T>(Task<T> task, CancellationToken cancellationToken)
    {
        try
        {
            return await task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _ = task.ContinueWith(
                completed => { _ = completed.Exception; },
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    /// <summary>Per-request host state; it is never populated from generated content or shared across executions.</summary>
    private sealed class Execution
    {
        public int ModelCalls { get; set; }
        public bool ToolAttempted { get; set; }
        public bool? ActualCall { get; set; } = false;
        public string? ServerId { get; set; }
        public string? ToolName { get; set; }
        public bool Truncated { get; set; }

        /// <summary>Builds an immutable host receipt; generated text cannot overwrite counters, identity, errors or dispatch state.</summary>
        public MiniAssistantResult Result(
            string status, string? error, string? content = null, IReadOnlyList<MiniAssistantExtractItem>? items = null)
        {
            var provenance = new MiniAssistantProvenance(
                ToolAttempted, ActualCall, ActualCall == true ? 1 : 0, ServerId, ToolName, error, Truncated);
            return new MiniAssistantResult(status, content, items ?? [], ModelCalls, provenance);
        }
    }
}
