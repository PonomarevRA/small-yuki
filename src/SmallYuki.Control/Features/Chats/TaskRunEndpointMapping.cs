using SmallYuki.Mcp;
using System.Text.Json;

namespace SmallYuki.Control.Features.Chats;

/// <summary>Maps observable, capability-protected asynchronous normal-chat task runs.</summary>
internal static class TaskRunEndpointMapping
{
    private const string CapabilityHeader = "X-Small-Yuki-Run-Key";

    internal static void MapTaskRunEndpoints(this WebApplication app)
    {
        // The key is a per-run, cryptographically random capability returned only when Control creates the run.
        // It is required in a header, never a URL, event, history record, or persistent artifact.
        // Keep the original snapshot/events routes stable for an already-open Control tab while the versioned
        // progress routes below are adopted. They are both capability-protected, but only the new projection is
        // suitable for a live UI because it converts enum state and removes request-derived titles.
        app.MapGet("/api/task-runs/{taskRunId}", (string taskRunId, HttpRequest request, TaskRunRegistry taskRuns) =>
            taskRuns.TryGet(taskRunId, Capability(request), out var snapshot) ? Results.Ok(snapshot) : Results.NotFound());
        app.MapGet("/api/task-runs/{taskRunId}/events", (string taskRunId, long? after, HttpRequest request, TaskRunRegistry taskRuns) =>
            taskRuns.TryGetEvents(taskRunId, Capability(request), Math.Max(0, after.GetValueOrDefault()), out var events) ? Results.Ok(events) : Results.NotFound());
        app.MapGet("/api/task-runs/{taskRunId}/progress", (string taskRunId, HttpRequest request, TaskRunRegistry taskRuns) =>
            taskRuns.TryGet(taskRunId, Capability(request), out var snapshot)
                ? Results.Ok(TaskRunProgressProjection.Snapshot(snapshot))
                : Results.NotFound());
        app.MapGet("/api/task-runs/{taskRunId}/progress/events", (string taskRunId, long? after, HttpRequest request, TaskRunRegistry taskRuns) =>
        {
            if (!taskRuns.TryGet(taskRunId, Capability(request), out var snapshot) ||
                !taskRuns.TryGetEvents(taskRunId, Capability(request), Math.Max(0, after.GetValueOrDefault()), out var events))
            {
                return Results.NotFound();
            }

            return Results.Ok(events.Select(taskEvent => TaskRunProgressProjection.Update(snapshot, taskEvent)));
        });
        app.MapGet("/api/task-runs/{taskRunId}/stream", StreamAsync);
        app.MapGet("/api/task-runs/{taskRunId}/result", (string taskRunId, HttpRequest request, TaskRunRegistry taskRuns) =>
            taskRuns.TryGetResult(taskRunId, Capability(request), out var result) ? Results.Ok(result) : Results.NotFound());
    }

    private static string? Capability(HttpRequest request) => request.Headers[CapabilityHeader].FirstOrDefault();

    /// <summary>
    /// One-way Server-Sent Events transport for a capability-admitted task. It uses fetch streaming on the browser
    /// because the native EventSource API cannot attach the capability header without putting it in the URL.
    /// </summary>
    private static async Task StreamAsync(
        string taskRunId,
        long? after,
        HttpContext context,
        TaskRunRegistry taskRuns)
    {
        var capability = Capability(context.Request);
        var cursor = Math.Max(0, after.GetValueOrDefault());
        if (!taskRuns.TryGet(taskRunId, capability, out var initial))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var response = context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache, no-transform";
        response.Headers.Append("X-Accel-Buffering", "no");
        await response.StartAsync(context.RequestAborted);

        // A new subscriber gets an atomic base state. Reconnected subscribers replay only the sequence they missed.
        if (cursor == 0)
        {
            await WriteEventAsync(response, "snapshot", initial.Events.Count == 0 ? 0 : initial.Events[^1].Sequence,
                TaskRunProgressProjection.Snapshot(initial), context.RequestAborted);
        }

        while (!context.RequestAborted.IsCancellationRequested)
        {
            if (!taskRuns.TryGet(taskRunId, capability, out var snapshot) ||
                !taskRuns.TryGetEvents(taskRunId, capability, cursor, out var events))
            {
                return;
            }

            foreach (var taskEvent in events)
            {
                cursor = Math.Max(cursor, taskEvent.Sequence);
                await WriteEventAsync(response, "task-run", taskEvent.Sequence,
                    TaskRunProgressProjection.Update(snapshot, taskEvent), context.RequestAborted);
            }

            if (snapshot.Status is TaskRunStatus.Complete or TaskRunStatus.Partial or TaskRunStatus.Failed) return;

            using var wait = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            wait.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                if (!await taskRuns.WaitForEventsAsync(taskRunId, capability, cursor, wait.Token)) return;
            }
            catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
            {
                // A heartbeat keeps proxies and browser fetch streams alive while a model call is in progress.
                await response.WriteAsync(": keep-alive\n\n", context.RequestAborted);
                await response.Body.FlushAsync(context.RequestAborted);
            }
        }
    }

    private static async Task WriteEventAsync(HttpResponse response, string eventName, long sequence, object data, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(data, JsonOptions);
        await response.WriteAsync($"event: {eventName}\nid: {sequence}\ndata: {json}\n\n", cancellationToken);
        await response.Body.FlushAsync(cancellationToken);
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
