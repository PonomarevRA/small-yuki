using SmallYuki.Control.Features.ModelSetup;
using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Runtime;

/// <summary>Maps inexpensive local runtime health information for the control UI.</summary>
public static class RuntimeEndpointMapping
{
    /// <summary>Adds a health endpoint without generating model output or exposing request contents.</summary>
    public static WebApplication MapRuntimeEndpoints(this WebApplication app)
    {
        app.MapGet("/api/health", async (LlamaServerClient llama, CancellationToken cancellationToken) =>
            Results.Ok(new
            {
                controlVersion = typeof(RuntimeEndpointMapping).Assembly.GetName().Version?.ToString(),
                llamaServerReachable = await llama.IsHealthyAsync(cancellationToken),
                modelQueue = llama.QueueStatus,
                privateMetrics = llama.Metrics,
                operationTelemetry = llama.OperationTelemetry
            }));

        app.MapGet("/api/runtime-status", async (
            LlamaServerClient llama, ModelSetupService setup, ModelRuntimeService runtime, CancellationToken cancellationToken) =>
        {
            var reachable = await llama.IsHealthyAsync(cancellationToken);
            var model = setup.GetStatus(reachable);
            return Results.Ok(new
            {
                llamaServerReachable = reachable,
                modelQueue = llama.QueueStatus,
                modelSetup = new { model.CanChat, model.Phase, model.Message, model.FileName, model.PercentComplete },
                modelSelection = setup.GetSelection() with { Runtime = await runtime.GetAsync(cancellationToken) }
            });
        });

        return app;
    }
}
