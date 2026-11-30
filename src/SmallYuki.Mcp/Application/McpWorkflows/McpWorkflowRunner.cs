using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Runs a small fixed workflow over an addressed read-granted MCP session; model choices never become permissions.</summary>
public sealed class McpWorkflowRunner(ILocalModelCompleter model,
    Func<string, string, CancellationToken, Task<OrchestrationResult>> answer,
    Func<SimpleAppProposalRequest, IReadOnlyList<GeneratedStaticAppFile>, SimpleAppProposal>? preview = null,
    int evidenceCharacters = 4_000)
{
    /// <summary>Runs a schema-bound recipe within six dispatches (eight for callers) and a total 90-second deadline.</summary>
    /// <param name="request">Explicit server, project/query and question. No path or URL is fetched implicitly.</param>
    /// <param name="session">Host-created session retaining read grants, policy and target pin checks.</param>
    /// <param name="cancellationToken">Caller cancellation for every discovery, model and tool wait.</param>
    /// <returns>Answer and host receipts; unavailable evidence is never replaced with a model-only answer.</returns>
    public async Task<McpWorkflowResult> RunAsync(McpWorkflowRequest request, IMcpWorkflowReadSession session, CancellationToken cancellationToken)
    {
        if (!Valid(request)) return new("rejected", "Укажите поддерживаемый сценарий, MCP-сервер и короткий вопрос.", [], [], "invalid_request");
        if (request.Kind is "atlas" or "api" && string.IsNullOrWhiteSpace(request.Query))
            return new("needs_context", "Для ответа по коду нужны проект Atlas и имя метода или формулы для поиска.", [], [], "atlas_project_or_query_required");
        if (request.Kind is "atlas-project" or "atlas-callers" && string.IsNullOrWhiteSpace(request.ProjectName) && string.IsNullOrWhiteSpace(request.ProjectId))
            return new("needs_context", "Укажите название или идентификатор проекта для поиска через MCP.", [], [], "atlas_project_required");
        if (request.Kind == "atlas-callers" && string.IsNullOrWhiteSpace(request.Query))
            return new("needs_context", "Укажите имя вызываемого метода, клиента или калькулятора.", [], [], "atlas_project_or_query_required");
        var run = new McpWorkflowRun(session, request.ServerId);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            await run.InitializeAsync(deadline.Token);
            run.Bind(request.Kind);
            if (request.Kind == "atlas-callers") return await AtlasCallersWorkflow.RunAsync(request, run, deadline.Token);
            var picker = new McpWorkflowModel(model);
            var limit = Math.Clamp(evidenceCharacters, 1_000, 6_000);
            string evidence;
            if (request.Kind == "atlas-project")
                evidence = await AtlasProjectReadWorkflow.ReadAsync(request, run, deadline.Token);
            else if (request.Kind is "atlas" or "api")
            {
                if (string.IsNullOrWhiteSpace(request.ProjectId))
                {
                    var project = await AtlasProjectResolver.ResolveAsync(request, run, deadline.Token);
                    request = request with { ProjectId = project.GetProperty("id").GetString(), ProjectName = project.GetProperty("name").GetString() };
                }
                evidence = await AtlasReadWorkflow.ReadAsync(request, run, picker, limit, deadline.Token);
            }
            else if (request.Kind == "tasks")
                evidence = await TaskReadWorkflow.ReadAsync(request, run, picker, limit, deadline.Token);
            else if (request.Kind == "design")
            {
                if (preview is null) throw new InvalidOperationException("site_preview_unavailable");
                var prepared = await McpSitePreview.PrepareAsync(request, run, model, deadline.Token);
                deadline.Token.ThrowIfCancellationRequested();
                var proposal = preview(new(request.Question, request.ProjectName, "landing"), prepared.Files);
                return new("completed", "Подготовлен предпросмотр простого сайта с рекомендациями ag-design. " +
                    "Файлы можно сохранить через существующее применение предпросмотра. Проверка дизайна в браузере ещё не подтверждена.",
                    run.Sources.ToArray(), run.Calls.ToArray(), Proposal: proposal, Pattern: run.Pattern);
            }
            else
            {
                var tools = run.Tools.Where(tool => request.Query is null || tool.Name.Contains(request.Query, StringComparison.OrdinalIgnoreCase)).Take(8).ToArray();
                if (tools.Length == 0) throw new InvalidOperationException("mcp_no_matching_tool");
                var selected = await picker.SelectAsync(request.Question,
                    tools.Select(tool => tool.Name + " | " + McpEvidenceProjection.Bounded(tool.Description ?? "", 180)).ToArray(), 1, deadline.Token);
                if (selected.Count == 0) throw new InvalidOperationException("mcp_no_matching_tool");
                var tool = tools[selected[0]];
                var args = await picker.ArgumentsAsync(request.Question, tool, deadline.Token);
                var text = await run.ReadAsync(tool.Name, args, deadline.Token);
                var source = run.Source(tool.Name);
                evidence = $"[{source.Id}] " + McpEvidenceProjection.Bounded(text, limit);
            }
            evidence = McpEvidenceProjection.Bounded(evidence, limit);
            var question = request.Kind == "api" ? "Опиши назначение, входы, ветвления, результат и неизвестные части API-метода. " + request.Question : request.Question;
            var result = await McpWorkflowAwait.ResultAsync(answer(McpEvidenceProjection.Bounded(question, 2_000), evidence, deadline.Token), deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            var sourceList = string.Join('\n', run.Sources.Select(source => $"[{source.Id}] {source.File ?? source.ToolName}" + (source.Line is null ? "" : $":{source.Line}")));
            var sourceExpressions = request.Kind is "atlas" or "api" ? "\n\nВыражения из кода:\n```text\n" +
                evidence.Replace("```", "ˋˋˋ", StringComparison.Ordinal) + "\n```" : "";
            return new(result.IsTruncated ? "partial" : "completed", result.FinalAnswer + sourceExpressions + "\n\n" + sourceList,
                run.Sources.ToArray(), run.Calls.ToArray(), Scope: run.Scope, Pattern: run.Pattern);
        }
        catch (OperationCanceledException)
        {
            return Failed(cancellationToken.IsCancellationRequested ? "caller_cancelled" : "workflow_deadline");
        }
        catch (Exception exception)
        {
            // Exception text can contain model output, credentials and paths. Only fixed local codes leave the run.
            var code = exception is JsonException ? "mcp_invalid_model_or_tool_json" : SafeCode(exception.Message);
            return Failed(code);
        }

        McpWorkflowResult Failed(string code) => new(run.Calls.Count == 0 ? "rejected" : "partial",
            run.PartialAnswer is null ? FailureMessage(code) : run.PartialAnswer + "\n\n" + FailureMessage(code),
            run.Sources.ToArray(), run.Calls.ToArray(), code, Scope: run.Scope, Pattern: run.Pattern);
    }

    /// <summary>Checks caller bounds before discovery or model work.</summary>
    private static bool Valid(McpWorkflowRequest? request) => request is not null &&
        request.Kind is "atlas" or "api" or "atlas-project" or "atlas-callers" or "tasks" or "design" or "read" &&
        MiniAssistantReadCapabilities.ValidIdentifier(request.ServerId) && !string.IsNullOrWhiteSpace(request.Question) &&
        request.Question.Length <= 2_000 && (request.Query?.Length ?? 0) <= 100 &&
        (request.ProjectId?.Length ?? 0) <= 100 && (request.SpaceId?.Length ?? 0) <= 100 && (request.ProjectName?.Length ?? 0) <= 80;

    /// <summary>Preserves only known local failure labels; remote exception text is never returned.</summary>
    private static string SafeCode(string message) => message switch
    {
        "mcp_no_read_grants" or "mcp_tool_not_read_granted" or "mcp_invalid_arguments" or "mcp_step_limit" or
        "mcp_read_not_completed" or "mcp_nontext_result" or "mcp_empty_result" or "mcp_no_matching_tool" or
        "mcp_schema_limit" or "mcp_schema_missing" or "mcp_invalid_selection" or "mcp_selection_truncated" or
        "mcp_arguments_truncated" or "design_brief_invalid" or "site_copy_invalid" or "site_copy_truncated" or "site_preview_unavailable" or
        "atlas_identity_mismatch" or "atlas_no_relevant_method" or "atlas_source_changed" or "atlas_description_requires_sections" or
        "atlas_project_ambiguous" or "atlas_project_not_found" or "atlas_project_catalog_incomplete" or "atlas_project_snapshot_missing" => message,
        _ => "mcp_workflow_failed"
    };

    /// <summary>Explains known setup/scope failures without exposing transport exception text.</summary>
    private static string FailureMessage(string code) => code switch
    {
        "mcp_no_read_grants" => "Подключение MCP не настроено для чтения: проверьте сервер и разрешённые инструменты в локальной конфигурации Yuki.",
        "mcp_tool_not_read_granted" => "Для этого запроса отсутствует нужный разрешённый инструмент MCP. Проверьте локальное подключение Yuki.",
        "atlas_project_not_found" => "В каталоге Atlas не найден проект с таким точным именем. Уточните название.",
        "atlas_project_ambiguous" => "Подходит несколько проектов. Укажите точный идентификатор проекта.",
        "atlas_project_catalog_incomplete" => "Каталог Atlas получен не полностью; отсутствие проекта не подтверждено.",
        "atlas_project_snapshot_missing" => "Проект найден, но доступного снимка кода пока нет.",
        _ => "Задача не завершена: подтверждённых данных пока недостаточно. Уже выполненные обращения сохранены в результате."
    };
}
