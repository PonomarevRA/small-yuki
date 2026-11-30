using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.ModelSetup;

public static class ModelSetupEndpointMapping
{
    public static WebApplication MapModelSetupEndpoints(this WebApplication app)
    {
        app.MapGet("/api/model-setup", async (ModelSetupService setup, CancellationToken cancellationToken) =>
            Results.Ok(await setup.GetStatusAsync(cancellationToken)));
        app.MapGet("/api/models", async (ModelSetupService setup, ModelRuntimeService runtime, CancellationToken token) =>
        {
            var selection = setup.GetSelection();
            return Results.Ok(selection with { Runtime = await runtime.GetAsync(token) });
        });
        app.MapGet("/api/model-context", async (ContextAnswerService service, CancellationToken token) =>
            Results.Ok(await service.GetCapabilitiesAsync(token)));
        app.MapPost("/api/models/select", async (SelectLocalModelRequest request, ModelSetupService setup, CancellationToken token) =>
        {
            if (string.IsNullOrWhiteSpace(request.ModelId) || request.ModelId.Length > 100)
                return Results.BadRequest(new { message = "Выберите модель из списка." });
            var result = await setup.SelectAsync(request.ModelId, token);
            return result.Accepted ? Results.Accepted("/api/models", result) : Results.Conflict(result);
        });
        return app;
    }
}
