using SmallYuki.Control;
using SmallYuki.Control.Features.WorkspaceProjects;
using SmallYuki.Control.Features.MiniAssistant;
using SmallYuki.Control.Features.Observability;
using SmallYuki.Observability;
using SmallYuki.Mcp;
using SmallYuki.Control.Features.Apps;
using SmallYuki.Control.Features.Chats;
using SmallYuki.Control.Features.Connections;
using SmallYuki.Control.Features.Extensions;
using SmallYuki.Control.Features.Projects;
using SmallYuki.Control.Features.Runtime;
using SmallYuki.Control.Features.ModelSetup;
using SmallYuki.Control.Features.Settings;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
    WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot")
});
// Desktop shutdown shares the native six-second drain budget.
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(6));
var options = YukiOptions.FromEnvironment();
var extensionCatalog = new ExtensionCatalog(options);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<InProcessModelAdmission>();
builder.Services.AddSingleton<PrivateModelMetrics>();
builder.Services.AddSingleton<OperationJournal>(_ => OperationJournal.CreateHost("control"));
builder.Services.AddSingleton<YukiOperationTelemetry>();
builder.Services.AddSingleton<LocalPolicyStore>();
builder.Services.AddSingleton<GlobalBehaviorRulesStore>();
builder.Services.AddSingleton<IconStyleProfileStore>();
builder.Services.AddSingleton<ApprovedMcpClientManager>();
builder.Services.AddSingleton(MiniAssistantModelBudget.Create(options));
builder.Services.AddSingleton<MiniAssistantReadGrantStore>();
builder.Services.AddSingleton<MiniAssistantService>();
builder.Services.AddSingleton<McpWorkflowService>();
builder.Services.AddSingleton(new McpWorkflowRouting(
    AtlasProject: Environment.GetEnvironmentVariable("SMALL_YUKI_ATLAS_PROJECT_ID"),
    TasksSpace: Environment.GetEnvironmentVariable("SMALL_YUKI_TASKS_SPACE_ID")));
builder.Services.AddSingleton<LocalYukiConfigurationReader>();
builder.Services.AddSingleton<InteractionHistoryStore>();
builder.Services.AddSingleton<ChatSessionStore>();
builder.Services.AddSingleton<ChatContextBudgetEstimator>();
builder.Services.AddSingleton<ChatConversationContextBuilder>();
builder.Services.AddSingleton<LaboratoryConversationGraph>();
builder.Services.AddSingleton<ChatRequestSequencer>();
builder.Services.AddSingleton<LocalFileReader>();
builder.Services.AddSingleton<WorkspaceAttachmentService>();
builder.Services.AddSingleton<WorkspaceFileWriter>();
builder.Services.AddSingleton<SimpleAppBuilder>();
builder.Services.AddSingleton<ModelAssistedAppDesigner>();
builder.Services.AddSingleton<ProjectWorkspaceService>();
builder.Services.AddSingleton<WorkspaceProjectCatalog>();
builder.Services.AddSingleton<WorkspaceProjectContextBuilder>();
builder.Services.AddSingleton<WorkspaceProjectAppPlans>();
builder.Services.AddSingleton<WorkspaceProjectChatService>();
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
    services.GetRequiredService<YukiOperationTelemetry>(),
    services.GetRequiredService<ModelRuntimeService>()));
builder.Services.AddSingleton<ModelRuntimeService>(services => new ModelRuntimeService(
    services.GetRequiredService<IHttpClientFactory>().CreateClient("llama-server"), options));
builder.Services.AddSingleton<ContextAnswerService>();
builder.Services.AddSingleton<ILocalModelCompleter>(services => services.GetRequiredService<LlamaServerClient>());
builder.Services.AddSingleton<IAppDesignModelCompleter, AppDesignModelCompleter>();
builder.Services.AddSingleton(extensionCatalog);
builder.Services.AddSingleton<TaskScenarioCatalog>(services => new TaskScenarioCatalog(options, services.GetRequiredService<ExtensionCatalog>()));
builder.Services.AddSingleton<ExtensionToolRegistry>();
builder.Services.AddSingleton<TaskScenarioRunner>();
builder.Services.AddSingleton<TaskScenarioChatService>();
builder.Services.AddSingleton<WellbeingConversationService>();
builder.Services.AddSingleton<IconGenerationService>();
builder.Services.AddSingleton<IconSlideCompositionService>();
builder.Services.AddSingleton<MermaidDiagramService>();
builder.Services.AddHttpClient("model-download", client =>
{
    client.Timeout = TimeSpan.FromHours(6);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("SmallYuki-Control/0.2");
});
builder.Services.AddSingleton<LocalLlamaProcessManager>();
builder.Services.AddSingleton<ModelSetupService>();
builder.Services.AddHostedService<ModelSetupHostedService>();
builder.Services.AddSingleton<SelfLearningSkillStore>();
builder.Services.AddSingleton<SkillUsageStore>();
builder.Services.AddSingleton<SelfLearningSkillSelector>();
builder.Services.AddSingleton<SelfLearningSkillPlanner>();
builder.Services.AddSingleton<SelfLearningSkillExecutor>();
builder.Services.AddSingleton<SelfLearningSkillService>();

var app = builder.Build();
app.Urls.Add($"http://127.0.0.1:{ControlListenerOptions.PortFromEnvironment()}");
app.Use(ControlHttpBoundary.InvokeAsync);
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
            string.Equals(path, "/assets/app.js", StringComparison.Ordinal) ||
            string.Equals(path, "/assets/model-selection.js", StringComparison.Ordinal) ||
            string.Equals(path, "/assets/mini-assistant.js", StringComparison.Ordinal) ||
            string.Equals(path, "/assets/workspace-projects.js", StringComparison.Ordinal) ||
            string.Equals(path, "/assets/chat-drafts.js", StringComparison.Ordinal) ||
            string.Equals(path, "/assets/vendor/mermaid.min.js", StringComparison.Ordinal) ||
            path?.StartsWith("/assets/styles/", StringComparison.Ordinal) == true)
        {
            context.Context.Response.Headers.CacheControl = "no-store";
        }
    }
});

app.MapSettingsEndpoints();
app.MapModelSetupEndpoints();
app.MapChatEndpoints();
app.MapMiniAssistantEndpoints();
app.MapConnectionEndpoints();
app.MapExtensionEndpoints();
app.MapSimpleAppEndpoints();
app.MapRuntimeEndpoints();
app.MapObservabilityEndpoints();
app.MapProjectEndpoints();
app.MapWorkspaceProjectEndpoints();

app.MapFallbackToFile("index.html");
await app.RunAsync();
