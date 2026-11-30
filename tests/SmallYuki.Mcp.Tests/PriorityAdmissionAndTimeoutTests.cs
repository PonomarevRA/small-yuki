using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class PriorityAdmissionAndTimeoutTests
{
    [Fact]
    public async Task Pending_short_work_runs_before_pending_orchestration_after_active_work_finishes()
    {
        var admission = new InProcessModelAdmission(Options());
        var activeStarted = Signal();
        var releaseActive = Signal();
        var order = new List<string>();

        var active = admission.ExecuteAsync(async _ =>
        {
            lock (order) order.Add("active");
            activeStarted.SetResult();
            await releaseActive.Task;
            return 0;
        }, CancellationToken.None, ModelAdmissionPriority.Orchestration);
        await activeStarted.Task;
        var orchestration = admission.ExecuteAsync(_ => RecordAsync(order, "orchestration"), CancellationToken.None, ModelAdmissionPriority.Orchestration);
        var shortWork = admission.ExecuteAsync(_ => RecordAsync(order, "short"), CancellationToken.None, ModelAdmissionPriority.Short);

        await WaitForAsync(() => admission.Status.Waiting == 2);
        releaseActive.SetResult();
        await Task.WhenAll(active, orchestration, shortWork);

        Assert.Equal(["active", "short", "orchestration"], order);
    }

    [Fact]
    public async Task Pending_orchestration_runs_after_at_most_four_short_admissions()
    {
        var admission = new InProcessModelAdmission(Options());
        var activeStarted = Signal();
        var releaseActive = Signal();
        var order = new List<string>();
        var active = admission.ExecuteAsync(async _ =>
        {
            lock (order) order.Add("active");
            activeStarted.SetResult();
            await releaseActive.Task;
            return 0;
        }, CancellationToken.None, ModelAdmissionPriority.Orchestration);
        await activeStarted.Task;

        var orchestration = admission.ExecuteAsync(_ => RecordAsync(order, "orchestration"), CancellationToken.None, ModelAdmissionPriority.Orchestration);
        var shortTasks = Enumerable.Range(1, 5)
            .Select(index => admission.ExecuteAsync(_ => RecordAsync(order, $"short-{index}"), CancellationToken.None, ModelAdmissionPriority.Short))
            .ToArray();

        await WaitForAsync(() => admission.Status.Waiting == 6);
        releaseActive.SetResult();
        await Task.WhenAll(shortTasks.Append(orchestration).Append(active));

        Assert.Equal(5, order.IndexOf("orchestration"));
        Assert.Equal(["active", "short-1", "short-2", "short-3", "short-4", "orchestration", "short-5"], order);
    }

    [Fact]
    public async Task Pending_short_work_does_not_preempt_an_active_generation()
    {
        var admission = new InProcessModelAdmission(Options());
        var activeStarted = Signal();
        var releaseActive = Signal();
        var shortRan = false;
        var active = admission.ExecuteAsync(async _ =>
        {
            activeStarted.SetResult();
            await releaseActive.Task;
            return 0;
        }, CancellationToken.None, ModelAdmissionPriority.Orchestration);
        await activeStarted.Task;

        var shortWork = admission.ExecuteAsync(_ =>
        {
            shortRan = true;
            return Task.FromResult(0);
        }, CancellationToken.None, ModelAdmissionPriority.Short);

        await WaitForAsync(() => admission.Status.Waiting == 1);
        Assert.False(shortRan);
        Assert.False(shortWork.IsCompleted);
        releaseActive.SetResult();
        await Task.WhenAll(active, shortWork);
        Assert.True(shortRan);
    }

    [Fact]
    public async Task Cancelled_pending_work_is_removed_without_calling_its_generation()
    {
        var admission = new InProcessModelAdmission(Options());
        var activeStarted = Signal();
        var releaseActive = Signal();
        var cancelledWasCalled = false;
        var active = admission.ExecuteAsync(async _ =>
        {
            activeStarted.SetResult();
            await releaseActive.Task;
            return 0;
        }, CancellationToken.None);
        await activeStarted.Task;
        using var cancellation = new CancellationTokenSource();
        var pending = admission.ExecuteAsync(_ =>
        {
            cancelledWasCalled = true;
            return Task.FromResult(0);
        }, cancellation.Token, ModelAdmissionPriority.Short);

        await WaitForAsync(() => admission.Status.Waiting == 1);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await WaitForAsync(() => admission.Status.Waiting == 0);
        Assert.False(cancelledWasCalled);
        releaseActive.SetResult();
        await active;
    }

    [Fact]
    public async Task Admission_rejects_work_beyond_its_waiting_limit()
    {
        var admission = new InProcessModelAdmission(Options(queueLimit: 1));
        var activeStarted = Signal();
        var releaseActive = Signal();
        var active = admission.ExecuteAsync(async _ =>
        {
            activeStarted.SetResult();
            await releaseActive.Task;
            return 0;
        }, CancellationToken.None);
        await activeStarted.Task;
        var waiting = admission.ExecuteAsync(_ => Task.FromResult(0), CancellationToken.None);
        await WaitForAsync(() => admission.Status.Waiting == 1);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            admission.ExecuteAsync(_ => Task.FromResult(0), CancellationToken.None));
        Assert.StartsWith("The local in-process model queue is full", exception.Message, StringComparison.Ordinal);

        releaseActive.SetResult();
        await Task.WhenAll(active, waiting);
    }

    [Fact]
    public async Task Queued_task_failure_exposes_a_fixed_safe_error()
    {
        var queue = new LocalModelTaskQueue(Options());
        await queue.StartAsync(CancellationToken.None);
        try
        {
            var task = queue.EnqueueSummary(_ => throw new InvalidOperationException("secret prompt /private/path"));
            await WaitForAsync(() => queue.Get(task.Id).Status == "failed");

            var result = queue.Get(task.Id);
            Assert.Equal("The queued task did not complete.", result.Error);
            Assert.DoesNotContain("secret", result.Error, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("path", result.Error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
            queue.Dispose();
        }
    }

    [Fact]
    public async Task First_stage_timeout_returns_explicit_incomplete_result_and_stops()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            using var http = Client((_, cancellationToken) => NeverCompletes(cancellationToken));
            var service = CreateService(root, http, timeoutSeconds: 1);

            var result = await service.RunAsync("Составь короткое письмо клиенту", CancellationToken.None);

            Assert.True(result.IsTruncated);
            Assert.Equal("stage-timeout", result.FinishReason);
            Assert.Equal("The local task is incomplete because a model stage timed out. No later stages were run.", result.FinalAnswer);
            Assert.Equal(["Scope", "Worker (simple)"], result.Subchats.Select(phase => phase.Role));
            Assert.All(result.Subchats.SkipLast(1), phase => Assert.NotEqual("stage-timeout", phase.FinishReason));
            Assert.Equal("stage-timeout", result.Subchats.Last().FinishReason);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Later_stage_timeout_keeps_completed_phases_and_stops_role_pipeline()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(Path.Combine(root, "Service.cs"), "public sealed class Service { }");
            var calls = 0;
            using var http = Client((_, cancellationToken) => ++calls <= 6 ? Task.FromResult(Response("completed")) : NeverCompletes(cancellationToken));
            var service = CreateService(root, http, timeoutSeconds: 1);

            var result = await service.RunAsync("Исправь bug в коде Service", CancellationToken.None);

            Assert.Equal(7, calls);
            Assert.True(result.IsTruncated);
            Assert.Equal("stage-timeout", result.FinishReason);
            Assert.Equal("Scout: file map", result.Subchats.Last().Role);
            Assert.DoesNotContain(result.Subchats, phase => phase.Role is "Scout: methods" or "Architect / key specialist" or "Developer" or "QA" or "Critic");
            Assert.Equal("stage-timeout", result.Subchats.Last().FinishReason);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Continuation_timeout_preserves_completed_phase_and_projects_safely_for_compact_and_full()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var calls = 0;
            using var http = Client((_, cancellationToken) => ++calls == 1 ? Task.FromResult(Response("completed-first-part", "length")) : NeverCompletes(cancellationToken));
            var service = CreateService(root, http, timeoutSeconds: 1);

            var compact = await service.RunForDisplayAsync("Составь короткое письмо клиенту", OrchestrationDetailLevel.Compact, CancellationToken.None);

            Assert.Equal(OrchestrationDetailLevel.Compact, compact.DetailLevel);
            Assert.NotNull(compact.Compact);
            Assert.Null(compact.Full);
            Assert.True(compact.Compact.IsTruncated);
            Assert.Equal("stage-timeout", compact.Compact.FinishReason);
            Assert.Equal("completed-first-part", compact.Compact.FinalAnswer);
            Assert.Equal(["Scope", "Worker (simple)", "Worker (simple): continuation 1"], compact.Compact.PhaseSummaries.Select(phase => phase.Role));

            calls = 0;
            using var fullHttp = Client((_, cancellationToken) => ++calls == 1 ? Task.FromResult(Response("completed-first-part", "length")) : NeverCompletes(cancellationToken));
            var fullService = CreateService(root, fullHttp, timeoutSeconds: 1);
            var full = await fullService.RunForDisplayAsync("Составь короткое письмо клиенту", OrchestrationDetailLevel.Full, CancellationToken.None);

            Assert.Equal(OrchestrationDetailLevel.Full, full.DetailLevel);
            Assert.Null(full.Compact);
            Assert.NotNull(full.Full);
            Assert.True(full.Full.IsTruncated);
            Assert.Equal("stage-timeout", full.Full.FinishReason);
            Assert.Contains(full.Full.Subchats, phase => phase.Output == "completed-first-part");
            Assert.Equal("Worker (simple): continuation 1", full.Full.Subchats.Last().Role);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<int> RecordAsync(ICollection<string> order, string value)
    {
        lock (order) order.Add(value);
        await Task.CompletedTask;
        return 0;
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        Assert.True(await Task.Run(() => SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(2))), "Timed out waiting for test condition.");
    }

    private static async Task<HttpResponseMessage> NeverCompletes(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new InvalidOperationException("Unreachable after cancellation.");
    }

    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) =>
        new(new StubHandler(handler)) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };

    /// <summary>Completed answer parts survive a later continuation timeout and retain interrupted metadata.</summary>
    [Fact]
    public async Task Continuation_timeout_preserves_already_generated_answer()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var calls = 0;
            using var http = Client((_, token) => ++calls == 1
                ? Task.FromResult(Response("Saved answer section", "length")) : NeverCompletes(token));
            var result = await CreateService(root, http, 1).RunAsync("Составь короткое письмо клиенту", CancellationToken.None);
            Assert.Equal("Saved answer section", result.FinalAnswer);
            Assert.True(result.IsTruncated);
            Assert.Equal(CompletionStatus.Interrupted, result.CompletionStatus);
            Assert.Equal("interrupted", CompletionMetadata.From(result).Status);
            Assert.Equal(2, calls);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>A long answer continues past the old three-continuation ceiling and returns the complete assembly.</summary>
    [Fact]
    public async Task Long_answer_is_assembled_until_the_model_finishes()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var calls = 0;
            using var http = Client((_, _) =>
            {
                calls++;
                return Task.FromResult(Response("Section " + calls, calls < 6 ? "length" : "stop"));
            });
            var result = await CreateService(root, http, 30).RunAsync("Составь короткое письмо клиенту", CancellationToken.None);
            Assert.False(result.IsTruncated);
            Assert.Equal(CompletionStatus.Complete, result.CompletionStatus);
            Assert.Equal(6, calls);
            for (var part = 1; part <= 6; part++) Assert.Contains("Section " + part, result.FinalAnswer);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static TaskOrchestrationService CreateService(string root, HttpClient http, int timeoutSeconds)
    {
        var options = Options(root, timeoutSeconds: timeoutSeconds);
        var policy = new LocalPolicyStore(options);
        var rules = new GlobalBehaviorRulesStore(options);
        var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
        return new TaskOrchestrationService(
            new LlamaServerClient(http, options, rules),
            new WorkspaceScout(options, new LocalFileReader(options, policy), policy),
            policy,
            new InteractionHistoryStore(options),
            new LocalYukiConfigurationReader(options, policy, externalMcp, rules));
    }

    private static YukiOptions Options(string? workspaceRoot = null, int queueLimit = 16, int timeoutSeconds = 30)
    {
        var root = workspaceRoot ?? Directory.GetCurrentDirectory();
        return new YukiOptions("http://127.0.0.1:8081/v1/", "test", Path.Combine(root, "data"), "test", timeoutSeconds, root, queueLimit);
    }

    private static string CreateTemporaryDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-priority-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static HttpResponseMessage Response(string content, string? finishReason = null)
    {
        var reason = finishReason is null ? string.Empty : $",\"finish_reason\":\"{finishReason}\"";
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"{{\"choices\":[{{\"message\":{{\"content\":\"{content}\"}}{reason}}}],\"usage\":{{}}}}", Encoding.UTF8, "application/json")
        };
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handle(request, cancellationToken);
    }
}
