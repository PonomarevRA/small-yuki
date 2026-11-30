using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Minimal local-model boundary used by bounded services and their contract tests.</summary>
public interface ILocalModelCompleter
{
    /// <summary>Runs exactly one bounded generation through the configured local model endpoint.</summary>
    Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken);
}

/// <summary>
/// Optional native assistant-prefill capability for assembling one answer across length-limited calls.
/// </summary>
public interface ILocalAnswerContinuation
{
    /// <summary>
    /// Returns only text generated after the exact assistant tail, preserving whitespace at the join.
    /// </summary>
    /// <param name="instruction">Original host-owned instruction.</param>
    /// <param name="data">Bounded original task and context as data.</param>
    /// <param name="prefix">Exact generated answer tail.</param>
    /// <param name="maxTokens">Output budget for this segment.</param>
    /// <param name="token">Cancellation covering admission and generation.</param>
    /// <returns>New text and the runtime finish receipt.</returns>
    Task<LlamaResult> ContinueAsync(string instruction, string data, string prefix, int maxTokens, CancellationToken token);
}

/// <summary>
/// Optional adapter for the closed legacy review shape. It intentionally does not extend
/// <see cref="ILocalModelCompleter"/> so scripted callers and other micro-skills keep their stable one-call seam.
/// </summary>
internal interface IReviewConstrainedCompleter
{
    Task<LlamaResult> CompleteReviewJsonAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken);
    Task<LlamaResult> CompleteReviewCandidateJsonAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken);
}

/// <summary>
/// Sends local generations through a host-shared admission gate. Ordinary profiles include bounded global
/// preferences; explicit caller-context and source-selection profiles isolate their model inputs.
/// Preferences cannot grant capabilities or change the request payload.
/// </summary>
public sealed class LlamaServerClient : ILocalModelCompleter, ILocalAnswerContinuation, IReviewConstrainedCompleter, IMcpJsonCompleter, ISourceSelectionCompleter
{
    private readonly HttpClient _httpClient;
    private readonly YukiOptions _options;
    private readonly GlobalBehaviorRulesStore _behaviorRules;
    private readonly InProcessModelAdmission _admission;
    private readonly PrivateModelMetrics _metrics;
    private readonly YukiOperationTelemetry _operationTelemetry;
    private readonly ModelRuntimeService? _runtime;

    /// <summary>Creates an isolated client for command-line hosts and focused tests.</summary>
    public LlamaServerClient(HttpClient httpClient, YukiOptions options, GlobalBehaviorRulesStore behaviorRules)
        : this(httpClient, options, behaviorRules, new InProcessModelAdmission(options), new PrivateModelMetrics(options), new YukiOperationTelemetry(options))
    {
    }

    /// <summary>Creates a client using the host-shared admission and metrics services.</summary>
    public LlamaServerClient(
        HttpClient httpClient,
        YukiOptions options,
        GlobalBehaviorRulesStore behaviorRules,
        InProcessModelAdmission admission,
        PrivateModelMetrics metrics,
        YukiOperationTelemetry? operationTelemetry = null,
        ModelRuntimeService? runtime = null)
    {
        _httpClient = httpClient;
        _options = options;
        _runtime = runtime;
        _behaviorRules = behaviorRules;
        _admission = admission;
        _metrics = metrics;
        _operationTelemetry = operationTelemetry ?? new YukiOperationTelemetry(options);
    }

    /// <summary>Live status of the admission gate for this host only, never a cross-process queue.</summary>
    public ModelQueueStatus QueueStatus => _admission.Status;

    /// <summary>Reserves this host only when all model work is idle, for explicit model switching.</summary>
    public IDisposable? TryBeginMaintenance() => _admission.TryBeginMaintenance();

    /// <summary>Safe opt-in metrics snapshot containing no model request or response content.</summary>
    public PrivateModelMetricsSnapshot Metrics => _metrics.Snapshot;

    /// <summary>Safe aggregate of opt-in, process-local model and orchestration timings.</summary>
    public YukiOperationTelemetryHealth OperationTelemetry => _operationTelemetry.GetHealth();

    /// <summary>Host-configured upper bound used by orchestration for one model stage.</summary>
    internal TimeSpan RequestTimeout => TimeSpan.FromSeconds(_options.RequestTimeoutSeconds);

    /// <inheritdoc />
    public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken) =>
        CompleteAsync(systemInstruction, userData, maxTokens, cancellationToken, ModelRequestKind.General);

    /// <summary>
    /// Uses llama-server's JSON-schema request field only when the host explicitly enabled it. There is no endpoint
    /// capability probe and no fallback generation: a server rejecting the configured constraint fails the call.
    /// </summary>
    Task<LlamaResult> IReviewConstrainedCompleter.CompleteReviewJsonAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken) =>
        CompleteCoreAsync(
            systemInstruction,
            userData,
            maxTokens,
            cancellationToken,
            ModelRequestKind.General,
            _options.ReviewJsonSchemaConstraintEnabled ? LlamaJsonConstraint.ReviewResultV2 : null);

    Task<LlamaResult> IReviewConstrainedCompleter.CompleteReviewCandidateJsonAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken) =>
        CompleteCoreAsync(
            systemInstruction,
            userData,
            maxTokens,
            cancellationToken,
            ModelRequestKind.General,
            _options.ReviewJsonSchemaConstraintEnabled ? LlamaJsonConstraint.ReviewCandidatesV1 : null);

    /// <summary>Uses a bounded host-selected schema only when this endpoint's MCP JSON support was explicitly configured.</summary>
    Task<LlamaResult> IMcpJsonCompleter.CompleteJsonAsync(string instruction, string data, int maxTokens, JsonElement schema, CancellationToken token) =>
        CompleteCoreAsync(instruction, data, maxTokens, token, ModelRequestKind.General,
            _options.McpJsonSchemaConstraintEnabled ? new LlamaJsonConstraint(new
            {
                type = "json_schema",
                json_schema = new { name = "yuki_mcp_step", strict = true, schema }
            }) : null);

    /// <summary>Runs the isolated selector with exactly the caller packet and a host-built ID schema.</summary>
    Task<LlamaResult> ISourceSelectionCompleter.SelectSourceIdsAsync(string input, string[] candidates, int maxTokens,
        CancellationToken cancellationToken) =>
        CompleteCoreAsync(string.Empty, input, maxTokens, cancellationToken, ModelRequestKind.General,
            MiniAssistantSourceSelection.Constraint(candidates), sourceSelection: true);

    /// <summary>One caller-context answer with mandatory token admission and no thinking or hidden continuation.</summary>
    internal Task<LlamaResult> CompleteContextAsync(string question, string context, int maxTokens,
        ModelRuntimeInfo expected, CancellationToken token) => CompleteCoreAsync(
            "Answer the supplied question using the supplied context. Address every requested part. State missing or conflicting evidence explicitly; never invent sources.",
            "<QUESTION>\n" + question + "\n</QUESTION>\n<CONTEXT>\n" + context + "\n</CONTEXT>", maxTokens,
            token, ModelRequestKind.General, null, forceNoThinking: true, runtimeExpectation: expected);

    /// <summary>Applies the configured structured-output capability to static source generation.</summary>
    internal Task<LlamaResult> CompleteAppSourceAsync(string instruction, string data, int maxTokens, CancellationToken token) =>
        CompleteCoreAsync(instruction, data, maxTokens, token, ModelRequestKind.AppDesign,
            _options.McpJsonSchemaConstraintEnabled ? LlamaJsonConstraint.StaticAppFiles : null);

    /// <summary>Runs a bounded request and records only safe, opt-in measurement fields.</summary>
    public async Task<LlamaResult> CompleteAsync(
        string systemInstruction,
        string userData,
        int maxTokens,
        CancellationToken cancellationToken,
        ModelRequestKind requestKind)
        => await CompleteCoreAsync(systemInstruction, userData, maxTokens, cancellationToken, requestKind, null);

    /// <summary>Continues a previously generated answer using the runtime's native assistant prefill.</summary>
    /// <param name="instruction">Host instruction for the same answer.</param>
    /// <param name="data">Original task and bounded source context.</param>
    /// <param name="prefix">Exact previously generated tail, not a new instruction.</param>
    /// <param name="maxTokens">New answer-segment token budget.</param>
    /// <param name="token">Caller and stage cancellation.</param>
    /// <returns>Only the newly generated text and runtime finish metadata.</returns>
    public Task<LlamaResult> ContinueAsync(string instruction, string data, string prefix, int maxTokens, CancellationToken token) =>
        CompleteCoreAsync(instruction, data, maxTokens, token, ModelRequestKind.Orchestration, null, prefix);

    /// <summary>
    /// Runs one admitted local generation with the current model's thinking capability and fixed host instructions.
    /// </summary>
    /// <param name="systemInstruction">Code-owned generation instruction.</param>
    /// <param name="userData">Caller data within the selected operation's budget.</param>
    /// <param name="maxTokens">Answer reserve, with a separate bounded thinking reserve for capable models.</param>
    /// <param name="cancellationToken">Caller cancellation, also covering admission.</param>
    /// <param name="requestKind">Host priority and safe metrics category.</param>
    /// <param name="constraint">Optional host-selected response schema.</param>
    /// <param name="assistantPrefix">Optional answer tail for native continuation.</param>
    /// <param name="sourceSelection">Use the isolated no-thinking selection profile.</param>
    /// <param name="forceNoThinking">Disables thinking for the explicit caller-context profile.</param>
    /// <param name="runtimeExpectation">Pins that profile to the observed runtime and bypasses persisted behavior preferences.</param>
    /// <returns>Parsed final content, usage and the runtime finish receipt.</returns>
    private async Task<LlamaResult> CompleteCoreAsync(
        string systemInstruction,
        string userData,
        int maxTokens,
        CancellationToken cancellationToken,
        ModelRequestKind requestKind,
        LlamaJsonConstraint? constraint,
        string? assistantPrefix = null,
        bool sourceSelection = false,
        bool forceNoThinking = false,
        ModelRuntimeInfo? runtimeExpectation = null)
    {
        using var observation = _operationTelemetry.Begin(YukiOperationStage.ModelRequest);
        var admitted = false;
        int? measuredPromptTokens = null;
        var timer = _metrics.IsEnabled || _operationTelemetry.IsEnabled ? Stopwatch.StartNew() : null;
        try
        {
            var result = await _admission.ExecuteAsync(async admittedCancellationToken =>
            {
                admitted = true;
                var observed = _runtime is null ? null : await _runtime.GetAsync(admittedCancellationToken);
                if (runtimeExpectation is not null && (observed?.Status != "ready" || observed.Identity != runtimeExpectation.Identity))
                    throw new InvalidOperationException("runtime_changed");
                var alias = observed?.Model ?? _options.Model;
                var window = observed?.ContextWindowTokens ?? _options.ContextWindowTokens;
                LlamaCompletionRequest request;
                if (sourceSelection)
                {
                    request = LlamaCompletionRequest.CreateSourceSelection(alias, userData, maxTokens, constraint!);
                }
                else
                {
                    var instructionWithRules = systemInstruction;
                    // The explicit context profile must not import persisted preferences into caller evidence.
                    // Capability policy is checked independently by ContextAnswerService before admission.
                    if (runtimeExpectation is null)
                        instructionWithRules = YukiPromptCatalog.WithGlobalBehaviorRules(
                            systemInstruction, await _behaviorRules.GetModelContextAsync(admittedCancellationToken));
                    request = LlamaCompletionRequest.Create(alias, instructionWithRules, userData, maxTokens, constraint,
                        !forceNoThinking && assistantPrefix is null && _options.SupportsThinking && (_options.EnableThinking ?? true), assistantPrefix);
                }
                // Assistant prefills require the runtime's continuation-specific template semantics.
                var exact = (runtimeExpectation is not null || observed?.Status == "ready" || _options.ExactPromptBudgetEnabled) && assistantPrefix is null;
                using var requestDeadline = exact ? CancellationTokenSource.CreateLinkedTokenSource(admittedCancellationToken) : null;
                requestDeadline?.CancelAfter(RequestTimeout);
                var requestToken = requestDeadline?.Token ?? admittedCancellationToken;
                if (exact)
                    measuredPromptTokens = await LlamaPromptBudget.EnsureFitsAsync(_httpClient, request, window, requestToken);
                if (runtimeExpectation is not null)
                {
                    var admittedRuntime = await _runtime!.GetAsync(requestToken);
                    if (admittedRuntime.Identity != runtimeExpectation.Identity) throw new InvalidOperationException("runtime_changed");
                }
                using var response = await _httpClient.PostAsJsonAsync("chat/completions", request, requestToken);
                response.EnsureSuccessStatusCode();
                var completion = await LlamaCompletionResponse.ReadAsync(response, requestToken, preserveWhitespace: assistantPrefix is not null);
                if (runtimeExpectation is not null)
                {
                    var completedRuntime = await _runtime!.GetAsync(requestToken);
                    if (completedRuntime.Identity != runtimeExpectation.Identity) throw new InvalidOperationException("runtime_changed");
                }
                // Older llama.cpp builds echo the complete assistant prefill in message.content; newer builds return only the suffix.
                // Require a substantial exact prefix so a coincidental short repeated word is never discarded.
                if (assistantPrefix is { Length: >= 32 } && completion.Content.StartsWith(assistantPrefix, StringComparison.Ordinal))
                    completion = completion with { Content = completion.Content[assistantPrefix.Length..] };
                return completion;
            }, cancellationToken, requestKind == ModelRequestKind.Orchestration
                ? ModelAdmissionPriority.Orchestration
                : ModelAdmissionPriority.Short);

            observation?.Complete("succeeded");
            RecordMetric(requestKind, systemInstruction, userData, maxTokens, result.Content.Length, timer, ModelMetricPhase.Completed, null, result.Usage, measuredPromptTokens);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            observation?.Complete("cancelled");
            RecordMetric(
                requestKind,
                systemInstruction,
                userData,
                maxTokens,
                null,
                timer,
                admitted ? ModelMetricPhase.CancelledAfterAdmission : ModelMetricPhase.CancelledBeforeAdmission,
                admitted ? "cancelled" : "cancelled-before-admission");
            throw;
        }
        catch (InvalidOperationException exception) when (exception.Message.StartsWith("The local in-process model queue is full", StringComparison.Ordinal))
        {
            observation?.Complete("rejected");
            RecordMetric(requestKind, systemInstruction, userData, maxTokens, null, timer, ModelMetricPhase.RejectedByAdmission, "queue-full");
            throw;
        }
        catch
        {
            observation?.Complete("failed");
            RecordMetric(requestKind, systemInstruction, userData, maxTokens, null, timer, ModelMetricPhase.Failed, "model-request-failed");
            throw;
        }
    }

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync("models", cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private void RecordMetric(
        ModelRequestKind requestKind,
        string systemInstruction,
        string userData,
        int maxTokens,
        int? outputCharacters,
        Stopwatch? timer,
        ModelMetricPhase phase,
        string? escalation,
        Usage? usage = null,
        int? measuredPromptTokens = null)
    {
        if (timer is null)
        {
            return;
        }

        timer.Stop();
        var elapsedMilliseconds = timer.ElapsedMilliseconds;
        _metrics.Record(new PrivateModelMetric(
            requestKind,
            systemInstruction.Length,
            userData.Length,
            maxTokens,
            outputCharacters,
            elapsedMilliseconds,
            phase,
            escalation)
        {
            MeasuredPromptTokens = measuredPromptTokens,
            RuntimePromptTokens = usage?.PromptTokens,
            RuntimeCompletionTokens = usage?.CompletionTokens,
            CachedPromptTokens = usage?.CachedPromptTokens
        });
        _operationTelemetry.Record(
            YukiOperationStage.ModelRequest,
            phase switch
            {
                ModelMetricPhase.Completed => YukiOperationOutcome.Succeeded,
                ModelMetricPhase.RejectedByAdmission => YukiOperationOutcome.Rejected,
                ModelMetricPhase.CancelledBeforeAdmission or ModelMetricPhase.CancelledAfterAdmission => YukiOperationOutcome.Cancelled,
                _ => YukiOperationOutcome.Failed
            },
            elapsedMilliseconds);
    }
}
