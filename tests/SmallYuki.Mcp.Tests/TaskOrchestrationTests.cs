using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class TaskOrchestrationTests
{
    [Fact]
    public async Task Bounded_general_task_runs_scope_then_one_worker_without_role_pipeline()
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

            var result = await service.RunAsync("Составь короткое письмо клиенту", CancellationToken.None);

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
                    : Response("Вторая часть", "stop");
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

    private static HttpResponseMessage Response(string content, string? finishReason = null)
    {
        var reasonField = finishReason is null ? string.Empty : $",\"finish_reason\":\"{finishReason}\"";
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"{{\"choices\":[{{\"message\":{{\"content\":\"{content}\"}}{reasonField}}}],\"usage\":{{}}}}", Encoding.UTF8, "application/json")
        };
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handle(request);
    }
}
