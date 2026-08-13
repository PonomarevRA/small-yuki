using System.Threading.Channels;
using Microsoft.Extensions.Hosting;

namespace SmallYuki.Mcp;

/// <summary>
/// Executes explicitly requested MCP scenarios after returning a capability-protected admission. The queue is
/// process-local and bounded; it deliberately owns the request lifetime instead of retaining an MCP stdio call.
/// </summary>
public sealed class TaskScenarioExecutionExecutor : BackgroundService
{
    private readonly Channel<QueuedExecution> _queue;
    private readonly TaskScenarioExecutionRegistry _registry;
    private readonly TaskScenarioRunner _runner;
    private readonly TaskScenarioCatalog _catalog;

    public TaskScenarioExecutionExecutor(
        TaskScenarioExecutionRegistry registry,
        TaskScenarioRunner runner,
        TaskScenarioCatalog catalog,
        YukiOptions options)
    {
        _registry = registry;
        _runner = runner;
        _catalog = catalog;
        _queue = Channel.CreateBounded<QueuedExecution>(new BoundedChannelOptions(Math.Max(1, options.QueueLimit))
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
    }

    /// <summary>Validates the declared scenario, then atomically admits it to bounded in-process execution.</summary>
    public async Task<ScenarioExecutionAdmission> StartAsync(TaskScenarioRunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        _ = TextLimits.Require(request.Task, nameof(request.Task), 4_000);
        var scenario = await _catalog.GetAsync(request.ScenarioId, cancellationToken);
        var stages = scenario.Steps
            .Select((step, index) => new ScenarioExecutionStage($"stage-{index + 1}", ExecutionProgressLabels.ScenarioStage(step), "pending"))
            .ToArray();
        if (!_registry.TryStart(stages, out var admission))
        {
            throw new InvalidOperationException("The bounded local scenario execution registry is full.");
        }

        if (_queue.Writer.TryWrite(new QueuedExecution(admission.Execution.Id, request))) return admission;
        _registry.Fail(admission.Execution.Id);
        throw new InvalidOperationException("The bounded local scenario execution queue is full.");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var queued in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                await ExecuteOneAsync(queued, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // StopAsync changes any observable active execution to a truthful partial state.
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _registry.PartialNonTerminalExecutions();
        _queue.Writer.TryComplete();
        await base.StopAsync(cancellationToken);
    }

    private async Task ExecuteOneAsync(QueuedExecution queued, CancellationToken stoppingToken)
    {
        try
        {
            _registry.Running(queued.Id);
            var result = await _runner.RunAsync(queued.Request, stoppingToken, progress => PublishProgress(queued.Id, progress));
            _registry.Complete(queued.Id, result);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _registry.PartialNonTerminalExecutions();
        }
        catch
        {
            // Exceptions may include provider data. The polling contract reports only the code-owned failed state.
            _registry.Fail(queued.Id);
        }
    }

    private void PublishProgress(string executionId, TaskScenarioProgress progress)
    {
        if (progress.Started)
        {
            _registry.StageStarted(executionId, progress.StageId, progress.StageLabel);
            return;
        }

        _registry.StageCompleted(executionId, progress.StageId, progress.StageLabel, progress.CompletionStatus ?? CompletionStatus.Interrupted);
    }

    private sealed record QueuedExecution(string Id, TaskScenarioRunRequest Request);
}
