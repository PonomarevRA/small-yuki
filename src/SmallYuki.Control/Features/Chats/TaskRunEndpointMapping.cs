using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Chats;

/// <summary>Maps observable, capability-protected asynchronous normal-chat task runs.</summary>
internal static class TaskRunEndpointMapping
{
    private const string CapabilityHeader = "X-Small-Yuki-Run-Key";

    internal static void MapTaskRunEndpoints(this WebApplication app)
    {
        // The key is a per-run, cryptographically random capability returned only when Control creates the run.
        // It is required in a header, never a URL, event, history record, or persistent artifact.
        app.MapGet("/api/task-runs/{taskRunId}", (string taskRunId, HttpRequest request, TaskRunRegistry taskRuns) =>
            taskRuns.TryGet(taskRunId, Capability(request), out var snapshot) ? Results.Ok(snapshot) : Results.NotFound());
        app.MapGet("/api/task-runs/{taskRunId}/events", (string taskRunId, long? after, HttpRequest request, TaskRunRegistry taskRuns) =>
            taskRuns.TryGetEvents(taskRunId, Capability(request), after.GetValueOrDefault(), out var events) ? Results.Ok(events) : Results.NotFound());
        app.MapGet("/api/task-runs/{taskRunId}/result", (string taskRunId, HttpRequest request, TaskRunRegistry taskRuns) =>
            taskRuns.TryGetResult(taskRunId, Capability(request), out var result) ? Results.Ok(result) : Results.NotFound());
    }

    private static string? Capability(HttpRequest request) => request.Headers[CapabilityHeader].FirstOrDefault();
}
