using SmallYuki.Mcp;
using SmallYuki.Control.Features.Apps;
using SmallYuki.Control.Features.Chats;
using SmallYuki.Control.Features.Connections;
using SmallYuki.Control.Features.Extensions;
using SmallYuki.Control.Features.Projects;
using SmallYuki.Control.Features.Runtime;
using SmallYuki.Control.Features.Settings;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
    WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot")
});
var options = YukiOptions.FromEnvironment();
var extensionCatalog = new ExtensionCatalog(options);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<InProcessModelAdmission>();
builder.Services.AddSingleton<PrivateModelMetrics>();
builder.Services.AddSingleton<YukiOperationTelemetry>();
builder.Services.AddSingleton<LocalPolicyStore>();
builder.Services.AddSingleton<GlobalBehaviorRulesStore>();
builder.Services.AddSingleton<ApprovedMcpClientManager>();
builder.Services.AddSingleton<LocalYukiConfigurationReader>();
builder.Services.AddSingleton<InteractionHistoryStore>();
builder.Services.AddSingleton<ChatSessionStore>();
builder.Services.AddSingleton<ChatContextBudgetEstimator>();
builder.Services.AddSingleton<ChatConversationContextBuilder>();
builder.Services.AddSingleton<ChatRequestSequencer>();
builder.Services.AddSingleton<LocalFileReader>();
builder.Services.AddSingleton<WorkspaceAttachmentService>();
builder.Services.AddSingleton<WorkspaceFileWriter>();
builder.Services.AddSingleton<SimpleAppBuilder>();
builder.Services.AddSingleton<ModelAssistedAppDesigner>();
builder.Services.AddSingleton<ProjectWorkspaceService>();
builder.Services.AddSingleton<WorkspaceScout>();
builder.Services.AddSingleton<TaskOrchestrationService>();
builder.Services.AddSingleton<TaskRunRegistry>();
builder.Services.AddSingleton<StructuredCoverageTaskRunExecutor>();
builder.Services.AddHostedService(services => services.GetRequiredService<StructuredCoverageTaskRunExecutor>());
builder.Services.AddSingleton<NormalOrchestrationTaskRunExecutor>();
builder.Services.AddHostedService(services => services.GetRequiredService<NormalOrchestrationTaskRunExecutor>());
builder.Services.AddHttpClient("llama-server", client =>
{
    client.BaseAddress = new Uri(options.LlamaBaseUrl);
    client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
});
builder.Services.AddSingleton<LlamaServerClient>(services => new LlamaServerClient(
    services.GetRequiredService<IHttpClientFactory>().CreateClient("llama-server"),
    options,
    services.GetRequiredService<GlobalBehaviorRulesStore>(),
    services.GetRequiredService<InProcessModelAdmission>(),
    services.GetRequiredService<PrivateModelMetrics>(),
    services.GetRequiredService<YukiOperationTelemetry>()));
builder.Services.AddSingleton<ILocalModelCompleter>(services => services.GetRequiredService<LlamaServerClient>());
builder.Services.AddSingleton<IAppDesignModelCompleter, AppDesignModelCompleter>();
builder.Services.AddSingleton(extensionCatalog);
builder.Services.AddSingleton<TaskScenarioCatalog>(services => new TaskScenarioCatalog(options, services.GetRequiredService<ExtensionCatalog>()));
builder.Services.AddSingleton<ExtensionToolRegistry>();
builder.Services.AddSingleton<TaskScenarioRunner>();
builder.Services.AddSingleton<TaskScenarioChatService>();

var app = builder.Build();
app.Urls.Add("http://127.0.0.1:8090");
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        // The Control bundle is replaced in place on macOS. Keep the HTML
        // shell and its chat script fresh so an old browser tab cannot retain
        // an incompatible session UI after an app update.
        var path = context.Context.Request.Path.Value;
        if (string.Equals(path, "/index.html", StringComparison.Ordinal) ||
            string.Equals(path, "/assets/app.js", StringComparison.Ordinal))
        {
            context.Context.Response.Headers.CacheControl = "no-store";
        }
    }
});

app.MapSettingsEndpoints();
app.MapChatEndpoints();
app.MapConnectionEndpoints();
app.MapExtensionEndpoints();
app.MapSimpleAppEndpoints();
app.MapRuntimeEndpoints();
app.MapProjectEndpoints();

app.MapFallbackToFile("index.html");
await app.RunAsync();
