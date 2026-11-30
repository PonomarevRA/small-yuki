using SmallYuki.Observability;

namespace SmallYuki.Control.Features.Observability;

/// <summary>Maps producer-neutral read contracts; neither journal nor application knows any collector origin.</summary>
public static class ObservabilityEndpointMapping
{
    /// <summary>Registers generic local read APIs, with no model health call, prompt access or polling side effects.</summary>
    public static WebApplication MapObservabilityEndpoints(this WebApplication app)
    {
        AgentActivityHttpEndpoint.Map(app);
        TechnicalLogEndpoint.Map(app);
        var journal = app.Services.GetRequiredService<OperationJournal>();
        var diagnostics = new LocalServiceDiagnostics(journal.Options.Directory, () => journal.ErrorCode);
        app.MapGet(DiagnosticsEndpoint.Route, (HttpContext context, IHostEnvironment environment) => DiagnosticsEndpoint.Handle(context, environment, diagnostics));
        return app;
    }
}
