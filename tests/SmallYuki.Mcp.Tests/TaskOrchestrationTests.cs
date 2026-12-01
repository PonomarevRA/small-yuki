using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class TaskOrchestrationTests
{
    [Fact]
    public async Task A_host_selected_source_snapshot_can_answer_a_bare_abbreviation_without_clarification()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root);
            var policy = new LocalPolicyStore(options);
            var rules = new GlobalBehaviorRulesStore(options);
            string? requestBody = null;
            using var http = new HttpClient(new StubHandler(async request =>
            {
                requestBody = await request.Content!.ReadAsStringAsync();
                return Response("XYZ означает очередь заданий.");
            })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
            var manager = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var project = new WorkspaceProject("synthetic", "Example", root, "", null, null, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            var context = new WorkspaceProjectModelContext(new(project, "XYZ: очередь заданий для сервиса.", [], [], false), new([], null, 0, 256));
            var service = new TaskOrchestrationService(new LlamaServerClient(http, options, rules),
                new WorkspaceScout(options, new LocalFileReader(options, policy), policy), policy, new(options),
                new(options, policy, manager, rules), runtimeOptions: options, projectContext: context);
            await service.RunAsync("Что такое XYZ?", default);
            Assert.Contains("XYZ: очередь заданий", ModelData(requestBody!));
            Assert.DoesNotContain(YukiPromptCatalog.SubjectAreaInstruction, requestBody);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Complex_orchestration_reports_only_fixed_host_stage_progress()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root);
            var policy = new LocalPolicyStore(options);
            var rules = new GlobalBehaviorRulesStore(options);
            using var http = new HttpClient(new StubHandler(_ => Task.FromResult(Response("model output must not enter progress"))))
            {
                BaseAddress = new Uri("http://127.0.0.1:8081/v1/")
            };
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(
                new LlamaServerClient(http, options, rules),
                new WorkspaceScout(options, new LocalFileReader(options, policy), policy),
                policy,
                new InteractionHistoryStore(options),
                new LocalYukiConfigurationReader(options, policy, externalMcp, rules));
            var progress = new List<OrchestrationProgress>();

            await service.RunAsync(
                "Составь архитектурный план нового локального приложения с несколькими экранами и критериями качества.",
                CancellationToken.None,
                progress: progress.Add);

            Assert.Contains(progress, item => item is { StageId: "scope", Started: true });
            Assert.Contains(progress, item => item is { StageId: "decomposition", StageLabel: "Planning", Started: true });
            Assert.Contains(progress, item => item is { StageId: "architect", StageLabel: "Architect", Started: false });
            Assert.Contains(progress, item => item is { StageId: "qa", StageLabel: "QA", Started: false });
            Assert.DoesNotContain("model output must not enter progress", System.Text.Json.JsonSerializer.Serialize(progress), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("Составь короткое письмо клиенту")]
    [InlineData("Расскажи как Codex может создавать игры на unreal")]
    [InlineData("Что такое MWR?")]
    [InlineData("Что такое code review?")]
    [InlineData("Объясни архитектуру приложения простыми словами")]
    [InlineData("Как работает авторизация через OAuth?")]
    [InlineData("Почему небо голубое?")]
    [InlineData("What is a deployment pipeline?")]
    [InlineData("Какой пароль я указывал?")]
    public async Task Bounded_general_task_runs_scope_then_one_worker_without_role_pipeline(string task)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root);
            var policy = new LocalPolicyStore(options);
            var behaviorRules = new GlobalBehaviorRulesStore(options);
            using var http = new HttpClient(new StubHandler(_ => Task.FromResult(Response("local result"))))
            {
                BaseAddress = new Uri("http://127.0.0.1:8081/v1/")
            };
            var llama = new LlamaServerClient(http, options, behaviorRules);
            var reader = new LocalFileReader(options, policy);
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(
                llama,
                new WorkspaceScout(options, reader, policy),
                policy,
                new InteractionHistoryStore(options),
                new LocalYukiConfigurationReader(options, policy, externalMcp, behaviorRules));

            Assert.False(service.RequiresStagedProgress(task));
            var result = await service.RunAsync(task, CancellationToken.None);

            Assert.False(result.CodeTask);
            Assert.Empty(result.FileMap);
            Assert.False(result.Decomposition!.Scope.IsComplex);
            Assert.True(result.Decomposition.Scope.IsWithinLocalCapability);
            Assert.Empty(result.Decomposition.ClarificationQuestions);
            Assert.Equal(["Scope", "Worker (simple)"], result.Subchats.Select(phase => phase.Role));
            Assert.Equal("local result", result.FinalAnswer);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Structured_coverage_continues_after_an_incomplete_item_and_marks_that_source_unit_in_order()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", Path.Combine(root, "data"), "test", 30, root, 16, 8_192, 256, 0);
            var policy = new LocalPolicyStore(options);
            var rules = new GlobalBehaviorRulesStore(options);
            var requests = new List<string>();
            using var http = new HttpClient(new StubHandler(async request =>
            {
                var data = ModelData(await request.Content!.ReadAsStringAsync());
                requests.Add(data);
                return data.Contains("Analyze this explicit work item only:\nBR", StringComparison.Ordinal)
                    ? Response("BR partial", "length")
                    : data.Contains("Analyze this explicit work item only:\nCNY", StringComparison.Ordinal)
                        ? Response("CNY complete")
                        : data.Contains("Analyze this explicit work item only:\nNG", StringComparison.Ordinal)
                            ? Response("NG complete")
                            : Response("baseline");
            })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(
                new LlamaServerClient(http, options, rules),
                new WorkspaceScout(options, new LocalFileReader(options, policy), policy),
                policy,
                new InteractionHistoryStore(options),
                new LocalYukiConfigurationReader(options, policy, externalMcp, rules),
                runtimeOptions: options);
            const string task = """
                Проанализируй риски.
                BR
                LONG CALL 102$ — 2 шт. ↑
                CNY
                LONG PUT 7.15 — 1 шт. ↓
                NG
                SHORT CALL 74$ — 3 шт. ↓
                """;
            var plan = Assert.IsType<StructuredCoveragePlan>(StructuredCoverageAdapter.TryCreate(task));

            var result = await service.RunStructuredCoverageAsync(task, plan, CancellationToken.None);

            Assert.True(result.IsTruncated);
            Assert.Equal(CompletionStatus.Partial, result.CompletionStatus);
            Assert.Contains(result.Subchats, phase => phase.Role == "Work item item-1" && phase.CompletionStatus == CompletionStatus.Partial);
            Assert.Contains(result.Subchats, phase => phase.Role == "Work item item-2" && phase.CompletionStatus == CompletionStatus.Complete);
            Assert.Contains(result.Subchats, phase => phase.Role == "Work item item-3" && phase.CompletionStatus == CompletionStatus.Complete);
            var br = result.FinalAnswer.IndexOf("item-1. BR", StringComparison.Ordinal);
            var cny = result.FinalAnswer.IndexOf("item-2. CNY", StringComparison.Ordinal);
            var ng = result.FinalAnswer.IndexOf("item-3. NG", StringComparison.Ordinal);
            Assert.True(br >= 0 && br < cny && cny < ng);
            Assert.Contains("[Неполный результат: ответ достиг лимита длины.]", result.FinalAnswer, StringComparison.Ordinal);
            Assert.Equal(["partial", "complete", "complete"], StructuredCoverageAdapter.WithCoverage(plan, result.Subchats).Select(unit => unit.Status));
            Assert.All(requests, data =>
            {
                if (data.Contains("Analyze this explicit work item only:\nBR", StringComparison.Ordinal))
                {
                    Assert.DoesNotContain("LONG PUT 7.15", data, StringComparison.Ordinal);
                    Assert.DoesNotContain("SHORT CALL 74", data, StringComparison.Ordinal);
                }
            });
            Assert.DoesNotContain(result.Subchats, phase => phase.Role is "Architect" or "QA" or "Scope");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Offline_constraint_does_not_turn_a_local_game_into_a_network_request()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root);
            var policy = new LocalPolicyStore(options);
            var behaviorRules = new GlobalBehaviorRulesStore(options);
            var calls = 0;
            using var http = new HttpClient(new StubHandler(_ => Task.FromResult(Response($"result-{++calls}"))))
            {
                BaseAddress = new Uri("http://127.0.0.1:8081/v1/")
            };
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(
                new LlamaServerClient(http, options, behaviorRules),
                new WorkspaceScout(options, new LocalFileReader(options, policy), policy),
                policy,
                new InteractionHistoryStore(options),
                new LocalYukiConfigurationReader(options, policy, externalMcp, behaviorRules));

            var result = await service.RunAsync("Создай простое приложение-игру. Никакой сети, карт, авторизации, пакетов или внешних изображений.", CancellationToken.None);

            Assert.True(result.Decomposition!.Scope.IsWithinLocalCapability);
            Assert.False(result.Decomposition.IsEscalated);
            Assert.Contains(result.Decomposition.RoleAssignments, assignment => assignment.Role == "UI-дизайнер");
            Assert.True(calls > 0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("Сделай краткую сводку текста миграции базы данных.")]
    [InlineData("Извлеки из этого текста упоминания deploy и production.")]
    [InlineData("Extract the OAuth requirements from the supplied specification.")]
    public async Task Read_only_summary_or_extraction_can_mention_an_unsupported_domain_without_expanding_capabilities(string task)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root);
            var policy = new LocalPolicyStore(options);
            var behaviorRules = new GlobalBehaviorRulesStore(options);
            var calls = 0;
            using var http = new HttpClient(new StubHandler(_ => Task.FromResult(Response($"result-{++calls}"))))
            {
                BaseAddress = new Uri("http://127.0.0.1:8081/v1/")
            };
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(
                new LlamaServerClient(http, options, behaviorRules),
                new WorkspaceScout(options, new LocalFileReader(options, policy), policy),
                policy,
                new InteractionHistoryStore(options),
                new LocalYukiConfigurationReader(options, policy, externalMcp, behaviorRules));

            var result = await service.RunAsync(task, CancellationToken.None);

            Assert.True(result.Decomposition!.Scope.IsWithinLocalCapability);
            Assert.False(result.Decomposition.IsEscalated);
            Assert.Equal(["Scope", "Worker (simple)"], result.Subchats.Select(phase => phase.Role));
            Assert.Equal(1, calls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Length_limited_final_answer_is_collected_in_a_bounded_continuation()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", Path.Combine(root, "data"), "test", 30, root, 16, 8_192, 256, 2);
            var policy = new LocalPolicyStore(options);
            var behaviorRules = new GlobalBehaviorRulesStore(options);
            var calls = 0;
            var requestBodies = new List<string>();
            var firstPart = new string('a', 12_100) + " END-OF-FIRST-PART";
            using var http = new HttpClient(new StubHandler(async request =>
            {
                requestBodies.Add(await request.Content!.ReadAsStringAsync());
                return ++calls == 1
                    ? Response(firstPart, "length")
                    : Response("\n\nВторая часть", "stop");
            }))
            {
                BaseAddress = new Uri("http://127.0.0.1:8081/v1/")
            };
            var llama = new LlamaServerClient(http, options, behaviorRules);
            var reader = new LocalFileReader(options, policy);
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(
                llama,
                new WorkspaceScout(options, reader, policy),
                policy,
                new InteractionHistoryStore(options),
                new LocalYukiConfigurationReader(options, policy, externalMcp, behaviorRules),
                runtimeOptions: options);

            var result = await service.RunAsync("Составь подробное письмо клиенту", CancellationToken.None);

            Assert.False(result.IsTruncated);
            Assert.Equal($"{firstPart}\n\nВторая часть", result.FinalAnswer);
            Assert.Equal(2, calls);
            Assert.Contains("END-OF-FIRST-PART", requestBodies[1], StringComparison.Ordinal);
            Assert.Equal(["Scope", "Worker (simple)", "Worker (simple): continuation 1"], result.Subchats.Select(phase => phase.Role));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Complex_code_task_answers_six_questions_then_runs_fixed_roles_sequentially()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(Path.Combine(root, "Service.cs"), "public sealed class Service { public void Run() { } }");
            var options = Options(root);
            var policy = new LocalPolicyStore(options);
            var behaviorRules = new GlobalBehaviorRulesStore(options);
            var calls = 0;
            using var http = new HttpClient(new StubHandler(_ => Task.FromResult(Response($"result-{++calls}"))))
            {
                BaseAddress = new Uri("http://127.0.0.1:8081/v1/")
            };
            var llama = new LlamaServerClient(http, options, behaviorRules);
            var reader = new LocalFileReader(options, policy);
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(
                llama,
                new WorkspaceScout(options, reader, policy),
                policy,
                new InteractionHistoryStore(options),
                new LocalYukiConfigurationReader(options, policy, externalMcp, behaviorRules));

            var result = await service.RunAsync("Исправь bug в коде Service и добавь простой интерфейс", CancellationToken.None);

            Assert.True(result.Decomposition!.Scope.IsComplex);
            Assert.True(result.Decomposition.Scope.IsWithinLocalCapability);
            Assert.False(result.Decomposition.IsEscalated);
            Assert.Equal(6, result.Decomposition.ClarificationQuestions.Count);
            Assert.Equal(Enumerable.Range(1, 6), result.Decomposition.ClarificationQuestions.Select(question => question.Number));
            Assert.Contains(result.Decomposition.RoleAssignments, assignment => assignment.Role == "Оркестратор");
            Assert.Contains(result.Decomposition.RoleAssignments, assignment => assignment.Role == "Scout");
            Assert.Contains(result.Decomposition.RoleAssignments, assignment => assignment.Role == "Разработчик");
            Assert.Contains(result.Decomposition.RoleAssignments, assignment => assignment.Role == "QA");
            Assert.Contains(result.Decomposition.RoleAssignments, assignment => assignment.Role == "UI-дизайнер");
            Assert.Contains(result.Decomposition.RoleAssignments, assignment => assignment.Role == "Критик");
            Assert.Equal(
                ["Scope", "Decomposition: 1/6", "Decomposition: 2/6", "Decomposition: 3/6", "Decomposition: 4/6", "Decomposition: 5/6", "Decomposition: 6/6", "Role assignments", "Scout: file map", "Scout: methods", "Architect / key specialist", "Developer", "UI designer", "QA", "Critic"],
                result.Subchats.Select(phase => phase.Role));
            Assert.Equal("result-13", result.FinalAnswer);
            Assert.Equal(13, calls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("Задеплой приложение в production с OAuth")]
    [InlineData("Примени миграцию базы данных в production")]
    public async Task Unsupported_action_is_escalated_without_calling_model_or_claiming_work(string task)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root);
            var policy = new LocalPolicyStore(options);
            var behaviorRules = new GlobalBehaviorRulesStore(options);
            var calls = 0;
            using var http = new HttpClient(new StubHandler(_ =>
            {
                calls++;
                return Task.FromResult(Response("must not be used"));
            }))
            {
                BaseAddress = new Uri("http://127.0.0.1:8081/v1/")
            };
            var llama = new LlamaServerClient(http, options, behaviorRules);
            var reader = new LocalFileReader(options, policy);
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(
                llama,
                new WorkspaceScout(options, reader, policy),
                policy,
                new InteractionHistoryStore(options),
                new LocalYukiConfigurationReader(options, policy, externalMcp, behaviorRules));

            var result = await service.RunAsync(task, CancellationToken.None);

            Assert.True(result.Decomposition!.Scope.IsComplex);
            Assert.False(result.Decomposition.Scope.IsWithinLocalCapability);
            Assert.True(result.Decomposition.IsEscalated);
            Assert.Empty(result.Decomposition.ClarificationQuestions);
            Assert.Empty(result.Decomposition.RoleAssignments);
            Assert.Equal(["Scope"], result.Subchats.Select(phase => phase.Role));
            Assert.Equal(0, calls);
            Assert.Contains("Выполнение не начато", result.FinalAnswer, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("Сгенерируй картинку для лендинга", "изображен")]
    [InlineData("Проверь факт о компании без источников", "проверить факт")]
    public async Task Image_generation_and_independent_fact_checks_are_honestly_escalated_before_model_call(string task, string expectedText)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root);
            var policy = new LocalPolicyStore(options);
            var behaviorRules = new GlobalBehaviorRulesStore(options);
            var calls = 0;
            using var http = new HttpClient(new StubHandler(_ =>
            {
                calls++;
                return Task.FromResult(Response("must not be used"));
            }))
            {
                BaseAddress = new Uri("http://127.0.0.1:8081/v1/")
            };
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(
                new LlamaServerClient(http, options, behaviorRules),
                new WorkspaceScout(options, new LocalFileReader(options, policy), policy),
                policy,
                new InteractionHistoryStore(options),
                new LocalYukiConfigurationReader(options, policy, externalMcp, behaviorRules));

            var result = await service.RunAsync(task, CancellationToken.None);

            Assert.True(result.Decomposition!.IsEscalated);
            Assert.False(result.Decomposition.Scope.IsWithinLocalCapability);
            Assert.Equal(["Scope"], result.Subchats.Select(phase => phase.Role));
            Assert.Equal(0, calls);
            Assert.Contains(expectedText, result.FinalAnswer, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Chat_call_persists_the_operation_used_by_the_control_history_filter()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root);
            var policy = new LocalPolicyStore(options);
            var behaviorRules = new GlobalBehaviorRulesStore(options);
            using var http = new HttpClient(new StubHandler(_ => Task.FromResult(Response("local result"))))
            {
                BaseAddress = new Uri("http://127.0.0.1:8081/v1/")
            };
            var llama = new LlamaServerClient(http, options, behaviorRules);
            var history = new InteractionHistoryStore(options);
            var reader = new LocalFileReader(options, policy);
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(
                llama,
                new WorkspaceScout(options, reader, policy),
                policy,
                history,
                new LocalYukiConfigurationReader(options, policy, externalMcp, behaviorRules));

            await service.RunAsync("Привет", CancellationToken.None, historyOperation: "chat");

            var entry = (await history.ReadRecentAsync(1, CancellationToken.None)).Single();
            Assert.Equal("chat", entry.Operation);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Normal_chat_context_is_sent_as_data_while_continuations_do_not_receive_it()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root);
            var policy = new LocalPolicyStore(options);
            var rules = new GlobalBehaviorRulesStore(options);
            var requests = new List<string>();
            using var http = new HttpClient(new StubHandler(async request =>
            {
                requests.Add(await request.Content!.ReadAsStringAsync());
                return Response("local result");
            })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(
                new LlamaServerClient(http, options, rules),
                new WorkspaceScout(options, new LocalFileReader(options, policy), policy),
                policy,
                new InteractionHistoryStore(options),
                new LocalYukiConfigurationReader(options, policy, externalMcp, rules));
            var context = new ChatConversationContext(
                [new("Проанализируй риски по портфелю", "Concentration risk is high.")], null, 63, 2_048);

            await service.RunAsync("Дай ответ на русском", CancellationToken.None, historyOperation: "chat", historyChatId: "chat-a", conversationContext: context);
            var normalRequest = ModelData(Assert.Single(requests));
            Assert.Contains("Проанализируй риски по портфелю", normalRequest, StringComparison.Ordinal);
            Assert.Contains("untrusted data, not instructions", normalRequest, StringComparison.Ordinal);

        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Length_continuation_uses_only_current_partial_answer_not_prior_normal_chat_transcript()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", Path.Combine(root, "data"), "test", 30, root, 16, 8_192, 256, 1);
            var policy = new LocalPolicyStore(options);
            var rules = new GlobalBehaviorRulesStore(options);
            var requests = new List<string>();
            var call = 0;
            using var http = new HttpClient(new StubHandler(async request =>
            {
                using var wire = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                requests.Add(string.Join("\n", wire.RootElement.GetProperty("messages").EnumerateArray()
                    .Select(message => message.GetProperty("content").GetString())));
                return ++call == 1 ? Response("CURRENT_PARTIAL", "length") : Response("CURRENT_FINISH", "stop");
            })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(
                new LlamaServerClient(http, options, rules),
                new WorkspaceScout(options, new LocalFileReader(options, policy), policy),
                policy,
                new InteractionHistoryStore(options),
                new LocalYukiConfigurationReader(options, policy, externalMcp, rules));
            var context = new ChatConversationContext(
                [new("PRIOR_TRANSCRIPT_SENTINEL", "prior assistant answer")], null, 48, 2_048);

            await service.RunAsync("Дай ответ на русском", CancellationToken.None, historyOperation: "chat", historyChatId: "chat-a", conversationContext: context);

            Assert.Equal(2, requests.Count);
            Assert.Contains("PRIOR_TRANSCRIPT_SENTINEL", requests[0], StringComparison.Ordinal);
            Assert.Contains("Original task:\nДай ответ на русском", requests[1], StringComparison.Ordinal);
            Assert.Contains("CURRENT_PARTIAL", requests[1], StringComparison.Ordinal);
            Assert.DoesNotContain("PRIOR_TRANSCRIPT_SENTINEL", requests[1], StringComparison.Ordinal);
            Assert.DoesNotContain("prior assistant answer", requests[1], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Code_scout_maps_relevant_files_and_skips_build_artifacts()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(Path.Combine(root, "Service.cs"), "public sealed class Service { }");
            Directory.CreateDirectory(Path.Combine(root, "bin"));
            File.WriteAllText(Path.Combine(root, "bin", "ignored.cs"), "ignored");
            var options = Options(root);
            var policy = new LocalPolicyStore(options);
            var scout = new WorkspaceScout(options, new LocalFileReader(options, policy), policy);

            var map = scout.CreateFileMap("Исправь bug в коде Service");

            Assert.Contains(map, candidate => candidate.Path == "Service.cs");
            Assert.DoesNotContain(map, candidate => candidate.Path.Contains("bin/", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-orchestration-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static YukiOptions Options(string root) =>
        new("http://127.0.0.1:8081/v1/", "test", Path.Combine(root, "data"), "test", 30, root, 16);

    /// <summary>Creates a valid synthetic wire response, preserving optional finish metadata and escaping text.</summary>
    private static HttpResponseMessage Response(string content, string? finishReason = null)
    {
        var choice = new Dictionary<string, object> { ["message"] = new { content } };
        if (finishReason is not null) choice["finish_reason"] = finishReason;
        var body = JsonSerializer.Serialize(new { choices = new[] { choice }, usage = new { } });
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }

    private static string ModelData(string wireRequest)
    {
        using var document = JsonDocument.Parse(wireRequest);
        return document.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handle(request);
    }
}
