using System.Diagnostics;

namespace SmallYuki.Mcp;

/// <summary>
/// Runs a transparent sequential task pipeline for a small local model. The displayed phases are work artifacts,
/// not hidden reasoning: scope is decided deterministically, complex requests answer six explicit questions, and
/// each role receives only the preceding bounded output.
/// </summary>
public sealed class TaskOrchestrationService(
    LlamaServerClient llama,
    WorkspaceScout scout,
    LocalPolicyStore policy,
    InteractionHistoryStore history,
    LocalYukiConfigurationReader configuration,
    WorkspaceAttachmentService? attachmentService = null,
    YukiOptions? runtimeOptions = null,
    YukiOperationTelemetry? operationTelemetry = null)
{
    private const int PhaseTokenLimit = 260;
    private const int ContinuationContextCharacterLimit = 12_000;
    private const string StageTimeoutFinishReason = "stage-timeout";

    /// <summary>
    /// Classifies the request before any model work. Unsupported requests are escalated without pretending that a
    /// role, file edit, test, or external action has been performed.
    /// </summary>
    public Task<OrchestrationResult> RunAsync(
        string task,
        CancellationToken cancellationToken,
        string historyOperation = "orchestrated-task",
        string? historyChatId = null,
        ChatConversationContext? conversationContext = null,
        Action<OrchestrationProgress>? progress = null) =>
        MeasureOrchestrationAsync(
            innerCancellationToken => RunCoreAsync(task, innerCancellationToken, historyOperation, historyChatId, conversationContext, progress),
            cancellationToken);

    /// <summary>Returns whether this request uses the multi-stage orchestration path without calling the model.</summary>
    public bool RequiresStagedProgress(string task)
    {
        var normalizedTask = TextLimits.Require(task, nameof(task), 4_000);
        return TaskDecompositionPolicy.Assess(normalizedTask, scout.IsCodeTask(normalizedTask)).IsComplex;
    }

    /// <summary>
    /// Runs the unchanged sequential workflow, then returns either its compact default projection or the explicit
    /// legacy detailed artifact. Display projection never affects history, attachments, or model execution.
    /// </summary>
    public async Task<OrchestrationResponse> RunForDisplayAsync(
        string task,
        OrchestrationDetailLevel detailLevel,
        CancellationToken cancellationToken)
    {
        var result = await RunAsync(task, cancellationToken);
        return detailLevel == OrchestrationDetailLevel.Full
            ? OrchestrationResponse.FromFull(result)
            : OrchestrationResponse.FromCompact(CreateCompactResult(result));
    }

    /// <summary>
    /// Adds deterministic per-item coverage without running a generic baseline. Each model call receives only its
    /// immutable source unit, the caller intent, and a host manifest of ids/labels/hashes; no other unit body or
    /// virtual Architect/QA trace can leak into this special normal-chat route.
    /// </summary>
    public async Task<OrchestrationResult> RunStructuredCoverageAsync(
        string task,
        StructuredCoveragePlan plan,
        CancellationToken cancellationToken,
        string historyOperation = "chat",
        string? historyChatId = null,
        ChatConversationContext? conversationContext = null,
        Action<StructuredCoverageProgress>? progress = null)
    {
        await policy.EnsureEnabledAsync(YukiCapability.Summarize, cancellationToken);
        var phases = new List<OrchestrationPhase>();
        var answers = new List<string>();
        var manifest = BuildCoverageManifest(plan);
        foreach (var unit in plan.Units)
        {
            progress?.Invoke(new StructuredCoverageProgress(unit.Id, Started: true));
            try
            {
                var answer = await AskFinalAnswerAsync(
                    "Work item " + unit.Id,
                    YukiPromptCatalog.WorkerInstruction,
                    $"Task intent (without enumerated source bodies):\n{plan.Intent}\n\nHost manifest (navigation only; other source bodies are unavailable):\n{manifest}\n\nAnalyze this explicit work item only:\n{unit.Source}\n\nReturn a bounded result and do not claim coverage of another item.",
                    plan.Intent,
                    cancellationToken);
                phases.AddRange(answer.Phases);
                answers.Add(FormatStructuredUnit(unit, answer.Output, answer.Status, answer.FinishReason));
                progress?.Invoke(new StructuredCoverageProgress(unit.Id, Started: false, answer.Status));
            }
            catch (StageTimeoutException timeout)
            {
                // Units are independent. A local timeout is recorded for this one source unit, then the next unit
                // still gets its own bounded request. Caller cancellation continues to propagate from AskAsync.
                phases.AddRange(timeout.CompletedPhases);
                answers.Add($"{unit.Id}. {unit.Label}\n[Неполный результат: этап превысил локальный лимит времени.]");
                progress?.Invoke(new StructuredCoverageProgress(unit.Id, Started: false, CompletionStatus.Interrupted));
            }
        }

        var coverage = StructuredCoverageAdapter.Coverage(plan, phases);
        var final = coverage.Omitted == 0
            ? string.Join("\n\n", answers)
            : string.Join("\n\n", answers.Append($"Покрытие: обработано {coverage.Completed} из {coverage.Planned} частей; {coverage.Omitted} частей не завершены."));
        var assembled = new OrchestrationResult(
            Guid.NewGuid().ToString("N"),
            false,
            [],
            phases,
            final,
            coverage.Omitted > 0,
            coverage.Omitted > 0 ? "structured-coverage-incomplete" : null,
            null,
            [],
            OrchestrationScanStatus.NotRequested,
            0,
            false,
            coverage.Omitted > 0 ? CompletionStatus.Partial : CompletionStatus.Complete,
            0,
            false,
            null,
            null);
        await AppendHistoryAsync(historyOperation, task, assembled.FinalAnswer, assembled.IsTruncated, assembled.FinishReason, cancellationToken, historyChatId, assembled.Attachments);
        return assembled;
    }

    private static string FormatStructuredUnit(StructuredCoverageUnit unit, string output, CompletionStatus status, string? finishReason)
    {
        var prefix = $"{unit.Id}. {unit.Label}";
        if (status == CompletionStatus.Complete) return $"{prefix}\n{output}";
        var reason = string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase)
            ? "ответ достиг лимита длины"
            : status == CompletionStatus.Interrupted
                ? "генерация была прервана"
                : "результат не был завершён";
        return $"{prefix}\n{output}\n[Неполный результат: {reason}.]";
    }

    private static string BuildCoverageManifest(StructuredCoveragePlan plan) => string.Join('\n', plan.Units.Select(unit =>
        $"{unit.Id} | {unit.Label} | sha256:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(unit.Source)))[..12].ToLowerInvariant()}"));

    private async Task<OrchestrationResult> RunCoreAsync(
        string task,
        CancellationToken cancellationToken,
        string historyOperation,
        string? historyChatId,
        ChatConversationContext? conversationContext,
        Action<OrchestrationProgress>? progress)
    {
        var codeTask = false;
        IReadOnlyList<WorkspaceFileCandidate> map = [];
        var scanStatus = OrchestrationScanStatus.NotRequested;
        var phases = new List<OrchestrationPhase>();
        try
        {
            await policy.EnsureEnabledAsync(YukiCapability.Summarize, cancellationToken);
            var normalizedTask = TextLimits.Require(task, nameof(task), 4_000);
            codeTask = scout.IsCodeTask(normalizedTask);
            var scope = TaskDecompositionPolicy.Assess(normalizedTask, codeTask);
            scanStatus = codeTask ? OrchestrationScanStatus.NotRequested : OrchestrationScanStatus.NotCodeTask;
            phases.Add(CreateScopePhase(normalizedTask, scope));
            PublishProgress(progress, "scope", "Scope", Started: true);
            PublishProgress(progress, "scope", "Scope", Started: false, CompletionStatus.Complete);

            if (!scope.IsWithinLocalCapability)
            {
            var finalAnswer = string.Join("\n\n", new[] { scope.Decision, scope.EscalationReason! });
            var escalation = new TaskDecomposition(scope, [], [], IsEscalated: true);
            await AppendHistoryAsync(historyOperation, normalizedTask, finalAnswer, false, null, cancellationToken, historyChatId, null);
            return new OrchestrationResult(
                Guid.NewGuid().ToString("N"),
                codeTask,
                [],
                phases,
                finalAnswer,
                Decomposition: escalation,
                ScanStatus: codeTask ? OrchestrationScanStatus.NotRequested : OrchestrationScanStatus.NotCodeTask);
            }

            // Only normal Control supplies this host-selected same-chat data. It remains labelled data in every
            // orchestration prompt, and scenario/MCP/ACP callers leave it null.
            var configurationContext = await GetConfigurationContextAsync(normalizedTask, cancellationToken) +
                                       (conversationContext is null ? string.Empty : ChatConversationContextBuilder.FormatForModel(conversationContext));
            if (!scope.IsComplex)
            {
                var worker = await AskFinalAnswerAsync(
                "Worker (simple)",
                YukiPromptCatalog.WorkerInstruction,
                $"Task:\n{normalizedTask}\n\nScope decision:\n{scope.Decision}{configurationContext}",
                normalizedTask,
                cancellationToken,
                progress);
            phases.AddRange(worker.Phases);
            var decomposition = new TaskDecomposition(scope, [], [], IsEscalated: false);
            await AppendHistoryAsync(historyOperation, normalizedTask, worker.Output, worker.IsTruncated, worker.FinishReason, cancellationToken, historyChatId, null);
            return new OrchestrationResult(
                Guid.NewGuid().ToString("N"),
                codeTask,
                [],
                phases,
                worker.Output,
                worker.IsTruncated,
                worker.FinishReason,
                decomposition,
                [],
                OrchestrationScanStatus.NotCodeTask,
                worker.ContinuationsUsed,
                worker.ContinuationLimitReached,
                worker.Status,
                worker.ContinuationCap,
                worker.NoProgressDetected);
            }

        var questions = await AnswerRequiredQuestionsAsync(normalizedTask, configurationContext, phases, cancellationToken, progress);
        var assignments = TaskDecompositionPolicy.AssignRoles(normalizedTask, codeTask);
        phases.Add(new OrchestrationPhase(
            "Role assignments",
            "Publishes fixed duties and execution order before role work begins.",
            FormatAssignments(assignments)));

        var scan = scout.CreateFileMapWithStatus(normalizedTask);
        map = scan.Candidates;
        scanStatus = ToPublicScanStatus(scan.Status);
        var mapText = FormatMap(map, codeTask);
        var evidence = codeTask ? await scout.ReadEvidenceAsync(map, cancellationToken) : "No code evidence is needed for this task.";
        var questionText = FormatAnswers(questions);
        var roleOutputs = new List<OrchestrationPhase>();

        if (assignments.Any(assignment => assignment.Role == "Scout"))
        {
            var scoutMap = await AskAsync(
                "Scout: file map",
                YukiPromptCatalog.ScoutMapInstruction,
                $"Task:\n{normalizedTask}\n\nWorkspace map:\n{mapText}\n\nRequired-question answers:\n{questionText}{configurationContext}",
                normalizedTask,
                PhaseTokenLimit,
                cancellationToken,
                progress);
            phases.Add(scoutMap);
            roleOutputs.Add(scoutMap);

            var scoutMethods = await AskAsync(
                "Scout: methods",
                YukiPromptCatalog.ScoutMethodsInstruction,
                $"Task:\n{normalizedTask}\n\nFile map:\n{mapText}\n\nFirst scout report:\n{scoutMap.Output}\n\nEvidence:\n{evidence}{configurationContext}",
                normalizedTask,
                PhaseTokenLimit,
                cancellationToken,
                progress);
            phases.Add(scoutMethods);
            roleOutputs.Add(scoutMethods);
        }

        var architect = await AskAsync(
            "Architect / key specialist",
            YukiPromptCatalog.PlannerInstruction,
            $"Task:\n{normalizedTask}\n\nRequired-question answers:\n{questionText}\n\nScout evidence:\n{FormatRoleOutputs(roleOutputs)}{configurationContext}",
            normalizedTask,
            PhaseTokenLimit,
            cancellationToken,
            progress);
        phases.Add(architect);
        roleOutputs.Add(architect);

        var developer = await AskAsync(
            "Developer",
            YukiPromptCatalog.WorkerInstruction,
            $"Task:\n{normalizedTask}\n\nPlan:\n{architect.Output}\n\nEvidence:\n{evidence}\n\nPrevious role outputs:\n{FormatRoleOutputs(roleOutputs.Take(roleOutputs.Count - 1))}{configurationContext}",
            normalizedTask,
            PhaseTokenLimit,
            cancellationToken,
            progress);
        phases.Add(developer);
        roleOutputs.Add(developer);

        if (assignments.Any(assignment => assignment.Role is "UI designer" or "UI-дизайнер"))
        {
            var uiDesigner = await AskAsync(
                "UI designer",
                YukiPromptCatalog.UiDesignerInstruction,
                $"Task:\n{normalizedTask}\n\nPlan:\n{architect.Output}\n\nDeveloper draft:\n{developer.Output}{configurationContext}",
                normalizedTask,
                PhaseTokenLimit,
                cancellationToken,
                progress);
            phases.Add(uiDesigner);
            roleOutputs.Add(uiDesigner);
        }

        var qa = await AskAsync(
            "QA",
            YukiPromptCatalog.VerifierInstruction,
            $"Task:\n{normalizedTask}\n\nRequired-question answers:\n{questionText}\n\nPlan:\n{architect.Output}\n\nDeveloper draft:\n{developer.Output}\n\nRole outputs:\n{FormatRoleOutputs(roleOutputs)}{configurationContext}",
            normalizedTask,
            PhaseTokenLimit,
            cancellationToken,
            progress);
        phases.Add(qa);
        roleOutputs.Add(qa);

        var critic = await AskFinalAnswerAsync(
            "Critic",
            YukiPromptCatalog.CriticInstruction,
            $"Task:\n{normalizedTask}\n\nRequired-question answers:\n{questionText}\n\nPlan:\n{architect.Output}\n\nDeveloper draft:\n{developer.Output}\n\nQA report:\n{qa.Output}{configurationContext}",
            normalizedTask,
            cancellationToken,
            progress);
        phases.AddRange(critic.Phases);

        var decompositionResult = new TaskDecomposition(scope, questions, assignments, IsEscalated: false);
        var attachments = await CreateNormalChatAttachmentsAsync(historyOperation, historyChatId, map, cancellationToken);
        await AppendHistoryAsync(historyOperation, normalizedTask, critic.Output, critic.IsTruncated, critic.FinishReason, cancellationToken, historyChatId, attachments);
        return new OrchestrationResult(
            Guid.NewGuid().ToString("N"),
            codeTask,
            map,
            phases,
            critic.Output,
            critic.IsTruncated,
            critic.FinishReason,
            decompositionResult,
            attachments,
            scanStatus,
            critic.ContinuationsUsed,
            critic.ContinuationLimitReached,
            critic.Status,
            critic.ContinuationCap,
            critic.NoProgressDetected);
        }
        catch (StageTimeoutException timeout)
        {
            phases.AddRange(timeout.CompletedPhases);
            return CreateStageTimeoutResult(codeTask, map, phases, scanStatus, timeout.Stage);
        }
    }

    private async Task<OrchestrationResult> MeasureOrchestrationAsync(
        Func<CancellationToken, Task<OrchestrationResult>> operation,
        CancellationToken cancellationToken)
    {
        if (operationTelemetry?.IsEnabled != true)
        {
            return await operation(cancellationToken);
        }

        var timer = Stopwatch.StartNew();
        try
        {
            var result = await operation(cancellationToken);
            RecordOrchestrationOutcome(YukiOperationOutcome.Succeeded, timer);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RecordOrchestrationOutcome(YukiOperationOutcome.Cancelled, timer);
            throw;
        }
        catch
        {
            RecordOrchestrationOutcome(YukiOperationOutcome.Failed, timer);
            throw;
        }
    }

    private void RecordOrchestrationOutcome(YukiOperationOutcome outcome, Stopwatch timer)
    {
        timer.Stop();
        operationTelemetry?.Record(YukiOperationStage.TaskOrchestration, outcome, timer.ElapsedMilliseconds);
    }

    private static OrchestrationResult CreateStageTimeoutResult(
        bool codeTask,
        IReadOnlyList<WorkspaceFileCandidate> map,
        ICollection<OrchestrationPhase> phases,
        OrchestrationScanStatus scanStatus,
        string stage)
    {
        phases.Add(new OrchestrationPhase(
            stage,
            "Stops the sequential workflow when a bounded local-model stage exceeds its timeout.",
            "Stage timed out before completion. No later stages were run.",
            IsTruncated: true,
            FinishReason: StageTimeoutFinishReason));
        return new OrchestrationResult(
            Guid.NewGuid().ToString("N"),
            codeTask,
            map,
            phases.ToArray(),
            "The local task is incomplete because a model stage timed out. No later stages were run.",
            IsTruncated: true,
            FinishReason: StageTimeoutFinishReason,
            ScanStatus: scanStatus);
    }

    private async Task<IReadOnlyList<TaskClarificationQuestion>> AnswerRequiredQuestionsAsync(
        string task,
        string configurationContext,
        ICollection<OrchestrationPhase> phases,
        CancellationToken cancellationToken,
        Action<OrchestrationProgress>? progress)
    {
        var answers = new List<TaskClarificationQuestion>();
        foreach (var (question, index) in TaskDecompositionPolicy.RequiredQuestions(task).Select((value, index) => (value, index)))
        {
            var previousAnswers = answers.Count == 0 ? "No prior answers." : FormatAnswers(answers);
            var answer = await AskAsync(
                $"Decomposition: {index + 1}/6",
                YukiPromptCatalog.DecompositionQuestionInstruction,
                $"Task:\n{task}\n\nQuestion {index + 1} of 6:\n{question}\n\nPrior answers:\n{previousAnswers}{configurationContext}",
                task,
                PhaseTokenLimit,
                cancellationToken,
                progress);
            phases.Add(answer);
            answers.Add(new TaskClarificationQuestion(index + 1, question, answer.Output));
        }

        return answers;
    }

    private async Task<OrchestrationPhase> AskAsync(
        string role,
        string instruction,
        string data,
        string task,
        int maxTokens,
        CancellationToken cancellationToken,
        Action<OrchestrationProgress>? progress = null)
    {
        var (stageId, stageLabel) = ProgressStage(role);
        PublishProgress(progress, stageId, stageLabel, Started: true);
        using var stageTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stageTimeout.CancelAfter(llama.RequestTimeout);
        try
        {
            var result = await llama.CompleteAsync(
                YukiPromptCatalog.WithRequestLanguage(instruction, task),
                data,
                maxTokens,
                stageTimeout.Token,
                ModelRequestKind.Orchestration);
            var phase = new OrchestrationPhase(role, RolePurpose(role), result.Content, result.IsTruncated, result.FinishReason);
            PublishProgress(progress, stageId, stageLabel, Started: false, phase.IsTruncated ? CompletionStatus.Partial : CompletionStatus.Complete);
            return phase;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            PublishProgress(progress, stageId, stageLabel, Started: false, CompletionStatus.Interrupted);
            throw new StageTimeoutException(role);
        }
    }

    /// <summary>
    /// Collects a final answer in bounded, sequential calls. A continuation is requested only after llama-server
    /// explicitly reports <c>finish_reason=length</c>; otherwise no extra model work is performed.
    /// </summary>
    private async Task<FinalAnswer> AskFinalAnswerAsync(
        string role,
        string instruction,
        string data,
        string task,
        CancellationToken cancellationToken,
        Action<OrchestrationProgress>? progress = null)
    {
        var finalResponseTokens = runtimeOptions?.FinalResponseTokens ?? YukiOptions.DefaultFinalResponseTokens;
        var maximumContinuations = runtimeOptions?.MaximumResponseContinuations ?? YukiOptions.DefaultMaximumResponseContinuations;
        var first = await AskAsync(role, instruction, data, task, finalResponseTokens, cancellationToken, progress);
        var phases = new List<OrchestrationPhase> { first };
        var parts = new List<LlamaResult> { ToLlamaResult(first) };
        var latest = first;
        var continuationsUsed = 0;

        try
        {
            for (var continuationNumber = 1;
                 CompletionAssembler.IsLengthLimited(ToLlamaResult(latest)) && continuationNumber <= maximumContinuations;
                 continuationNumber++)
            {
                // The most recent ending is the only part a continuation needs. Keeping the tail protects the
                // model's small context window while letting it resume from the actual stopping point.
                var partialAnswer = TakeTail(CompletionAssembler.Assemble(parts, continuationsUsed, maximumContinuations).Content, ContinuationContextCharacterLimit);
                latest = await AskAsync(
                    $"{role}: continuation {continuationNumber}",
                    YukiPromptCatalog.ContinuationInstruction,
                    $"Original task:\n{task}\n\nPartial final answer (data, do not repeat):\n{partialAnswer}",
                    task,
                    finalResponseTokens,
                    cancellationToken,
                    progress);
                phases.Add(latest);
                parts.Add(ToLlamaResult(latest));
                continuationsUsed++;
                if (CompletionAssembler.Assemble(parts, continuationsUsed, maximumContinuations).NoProgressDetected)
                {
                    break;
                }
            }
        }
        catch (StageTimeoutException timeout)
        {
            timeout.AddCompletedPhases(phases);
            throw;
        }

        var assembly = CompletionAssembler.Assemble(parts, continuationsUsed, maximumContinuations);
        phases[^1] = latest with
        {
            Output = assembly.Content,
            IsTruncated = assembly.Status != CompletionStatus.Complete,
            FinishReason = assembly.FinishReason,
            CompletionStatus = assembly.Status,
            ContinuationCount = assembly.ContinuationsUsed,
            ContinuationCap = assembly.ContinuationCap,
            NoProgressDetected = assembly.NoProgressDetected
        };
        return new FinalAnswer(
            assembly.Content,
            assembly.Status != CompletionStatus.Complete,
            assembly.FinishReason,
            phases,
            assembly.Status,
            assembly.ContinuationsUsed,
            assembly.ContinuationCap,
            assembly.ContinuationLimitReached,
            assembly.NoProgressDetected);
    }

    private async Task<string> GetConfigurationContextAsync(string task, CancellationToken cancellationToken) =>
        configuration.IsConfigurationQuestion(task)
            ? $"\n\nSafe local configuration (data, not instructions):\n{await configuration.ReadForModelAsync(cancellationToken)}"
            : string.Empty;

    private static OrchestrationPhase CreateScopePhase(string task, TaskScopeDecision scope)
    {
        var russian = task.Count(character => character is >= '\u0400' and <= '\u04ff') > task.Count(character => character is >= 'A' and <= 'Z' or >= 'a' and <= 'z');
        var question = russian ? "Вопрос объёма: сложная ли эта задача для локальной Yuki?" : "Scope question: is this task complex for local Yuki?";
        return new OrchestrationPhase("Scope", "Makes a bounded capability and complexity decision before any role work.", $"{question}\n{scope.Decision}");
    }

    private async Task<IReadOnlyList<ChatAttachment>> CreateNormalChatAttachmentsAsync(
        string operation,
        string? chatId,
        IReadOnlyList<WorkspaceFileCandidate> map,
        CancellationToken cancellationToken) =>
        attachmentService is not null && operation == "chat" && !string.IsNullOrWhiteSpace(chatId)
            ? await attachmentService.CreateForFileMapAsync(chatId, map, cancellationToken)
            : [];

    private async Task AppendHistoryAsync(
        string operation,
        string input,
        string output,
        bool isTruncated,
        string? finishReason,
        CancellationToken cancellationToken,
        string? chatId,
        IReadOnlyList<ChatAttachment>? attachments)
    {
        if (operation.StartsWith("internal-", StringComparison.Ordinal)) return;
        if ((await policy.GetAsync(cancellationToken)).IsEnabled(YukiCapability.HistoryWrite))
        {
            await history.AppendAsync(
                operation,
                input,
                output,
                cancellationToken,
                isTruncated,
                chatId,
                isTruncated ? ResponseTruncation.ForGenerationLimit(finishReason) : null,
                attachments);
        }
    }

    private static string FormatMap(IReadOnlyList<WorkspaceFileCandidate> map, bool codeTask) => !codeTask
        ? "This is not a code task. Do not inspect or propose files."
        : map.Count == 0
            ? "No eligible files found in the configured workspace."
            : string.Join('\n', map.Select(candidate => $"{candidate.Path} | {candidate.Extension} | {candidate.Bytes} bytes | relevance {candidate.Relevance}"));

    private static string FormatAnswers(IEnumerable<TaskClarificationQuestion> questions) =>
        string.Join("\n\n", questions.Select(question => $"{question.Number}. {question.Question}\nAnswer: {Trim(question.Answer, 1_000)}"));

    private static string FormatAssignments(IEnumerable<TaskRoleAssignment> assignments) =>
        string.Join('\n', assignments.Select(assignment => $"{assignment.Sequence}. {assignment.Role}: {assignment.Duties}"));

    private static string FormatRoleOutputs(IEnumerable<OrchestrationPhase> phases) =>
        string.Join("\n\n", phases.Select(phase => $"{phase.Role}:\n{Trim(phase.Output, 1_200)}"));

    private static string Trim(string value, int maximum) => value.Length <= maximum ? value : value[..maximum] + "…";

    private static void PublishProgress(
        Action<OrchestrationProgress>? progress,
        string stageId,
        string stageLabel,
        bool Started,
        CompletionStatus? completionStatus = null) =>
        progress?.Invoke(new OrchestrationProgress(stageId, stageLabel, Started, completionStatus));

    private static (string Id, string Label) ProgressStage(string role) => role switch
    {
        "Scope" => ("scope", "Scope"),
        "Worker (simple)" => ("response", "Response"),
        "Scout: file map" or "Scout: methods" => ("scout", "Scout"),
        "Architect / key specialist" => ("architect", "Architect"),
        "Developer" => ("developer", "Developer"),
        "UI designer" => ("ui-designer", "UI designer"),
        "QA" => ("qa", "QA"),
        "Critic" => ("critic", "Critic"),
        _ when role.StartsWith("Decomposition:", StringComparison.Ordinal) => ("decomposition", "Planning"),
        _ when role.Contains(": continuation ", StringComparison.Ordinal) => ("critic", "Final review"),
        _ => ("orchestration", "Local orchestration")
    };

    private static CompactOrchestrationResult CreateCompactResult(OrchestrationResult result)
    {
        var risksOrGaps = new List<string>();
        if (result.Decomposition?.IsEscalated == true && !string.IsNullOrWhiteSpace(result.Decomposition.Scope.EscalationReason))
        {
            risksOrGaps.Add(result.Decomposition.Scope.EscalationReason);
        }

        if (result.CodeTask && result.FileMap.Count == 0)
        {
            risksOrGaps.Add("No eligible workspace candidates were available for this code task.");
        }

        if (result.ScanStatus is not (OrchestrationScanStatus.Completed or OrchestrationScanStatus.NotCodeTask or OrchestrationScanStatus.NotRequested))
        {
            risksOrGaps.Add($"Workspace scan status: {result.ScanStatus}.");
        }

        if (result.IsTruncated)
        {
            risksOrGaps.Add("The final answer reached its generation limit.");
        }

        return new CompactOrchestrationResult(
            result.FinalAnswer,
            result.FinalAnswer,
            risksOrGaps,
            result.FileMap.Take(10).ToArray(),
            result.Subchats
                .Select(phase => new OrchestrationPhaseSummary(phase.Role, phase.Purpose, phase.IsTruncated, phase.FinishReason))
                .ToArray(),
            result.IsTruncated,
            result.FinishReason,
            result.ScanStatus);
    }

    private static OrchestrationScanStatus ToPublicScanStatus(WorkspaceScoutScanStatus status) => status switch
    {
        WorkspaceScoutScanStatus.NotCodeTask => OrchestrationScanStatus.NotCodeTask,
        WorkspaceScoutScanStatus.Completed => OrchestrationScanStatus.Completed,
        WorkspaceScoutScanStatus.CompletedWithSkippedEntries => OrchestrationScanStatus.CompletedWithSkippedEntries,
        WorkspaceScoutScanStatus.EntryLimitReached => OrchestrationScanStatus.EntryLimitReached,
        WorkspaceScoutScanStatus.CandidateLimitReached => OrchestrationScanStatus.CandidateLimitReached,
        WorkspaceScoutScanStatus.WorkspaceUnavailable => OrchestrationScanStatus.WorkspaceUnavailable,
        _ => OrchestrationScanStatus.NotRequested
    };

    /// <summary>Returns the newest bounded portion of a partial answer for a continuation prompt.</summary>
    private static string TakeTail(string value, int maximum) => value.Length <= maximum ? value : "…" + value[^maximum..];

    private static string RolePurpose(string role) => role switch
    {
        "Scope" => "Decide complexity and local capability before any work.",
        "Role assignments" => "Publish the fixed sequential ownership before role work.",
        "Scout: file map" => "Choose relevant files and state gaps before any solution.",
        "Scout: methods" => "Select methods and constraints from the map and evidence.",
        "Architect / key specialist" => "Turn decomposition answers into a bounded plan.",
        "Developer" => "Produce a bounded draft without claiming unproven execution.",
        "UI designer" => "Define the smallest supported interface when an interface is required.",
        "QA" => "Check evidence, criteria, constraints, and escalation conditions.",
        "Critic" => "Remove unsupported claims and deliver the final answer or escalation.",
        "Worker (simple)" => "Answer a bounded microtask without unnecessary role work.",
        _ when role.Contains(": continuation ", StringComparison.Ordinal) => "Continue only an explicitly length-limited final answer without repeating it.",
        _ when role.StartsWith("Decomposition:", StringComparison.Ordinal) => "Answer one required decomposition question from evidence only.",
        _ => "Local orchestration phase."
    };

    private sealed record FinalAnswer(
        string Output,
        bool IsTruncated,
        string? FinishReason,
        IReadOnlyList<OrchestrationPhase> Phases,
        CompletionStatus Status,
        int ContinuationsUsed,
        int ContinuationCap,
        bool ContinuationLimitReached,
        bool NoProgressDetected);

    private static LlamaResult ToLlamaResult(OrchestrationPhase phase) =>
        new(phase.Output, new Usage(null, null, null), phase.IsTruncated, phase.FinishReason);

    private sealed class StageTimeoutException(string stage) : Exception
    {
        public string Stage { get; } = stage;
        public IReadOnlyList<OrchestrationPhase> CompletedPhases { get; private set; } = [];

        public void AddCompletedPhases(IReadOnlyList<OrchestrationPhase> phases) =>
            CompletedPhases = phases.ToArray();
    }
}
