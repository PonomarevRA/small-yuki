using SmallYuki.Observability;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SmallYuki.Mcp;
using ModelContextProtocol.Server;

McpLaunchOptions.Apply(args);
var builder = Host.CreateApplicationBuilder(args);
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Information);

var options = YukiOptions.FromEnvironment();
var extensionCatalog = new ExtensionCatalog(options);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<InProcessModelAdmission>();
builder.Services.AddSingleton<PrivateModelMetrics>();
builder.Services.AddSingleton<OperationJournal>(_ => OperationJournal.CreateHost("mcp"));
builder.Services.AddSingleton<YukiOperationTelemetry>();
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
builder.Services.AddSingleton<SchemaMicroSkillExecutor>();
builder.Services.AddSingleton(extensionCatalog);
builder.Services.AddSingleton<TaskScenarioCatalog>(services => new TaskScenarioCatalog(options, services.GetRequiredService<ExtensionCatalog>()));
builder.Services.AddSingleton<ExtensionToolRegistry>();
builder.Services.AddSingleton<TaskScenarioRunner>();
builder.Services.AddSingleton<TaskScenarioExecutionRegistry>();
builder.Services.AddSingleton<TaskScenarioExecutionExecutor>();
builder.Services.AddHostedService(services => services.GetRequiredService<TaskScenarioExecutionExecutor>());
builder.Services.AddSingleton<TaskScenarioChatService>();
builder.Services.AddSingleton<LanceMemoryStore>();
builder.Services.AddSingleton<LanceWellbeingArtifactStore>();
builder.Services.AddSingleton<WellbeingConversationService>();
builder.Services.AddSingleton<LocalPolicyStore>();
builder.Services.AddSingleton<GlobalBehaviorRulesStore>();
builder.Services.AddSingleton<LocalFileReader>();
builder.Services.AddSingleton<WorkspaceFileWriter>();
builder.Services.AddSingleton<SimpleAppBuilder>();
builder.Services.AddSingleton<ModelAssistedAppDesigner>();
builder.Services.AddSingleton<YukiAppDesignToolService>();
builder.Services.AddSingleton<InteractionHistoryStore>();
builder.Services.AddSingleton<WorkspaceScout>();
builder.Services.AddSingleton<TaskOrchestrationService>();
builder.Services.AddSingleton<LocalModelTaskQueue>();
builder.Services.AddHostedService(services => services.GetRequiredService<LocalModelTaskQueue>());
builder.Services.AddSingleton<ApprovedMcpClientManager>();
builder.Services.AddSingleton(MiniAssistantModelBudget.Create(options));
builder.Services.AddSingleton<MiniAssistantReadGrantStore>();
builder.Services.AddSingleton<MiniAssistantService>();
builder.Services.AddSingleton<McpWorkflowService>();
builder.Services.AddSingleton<LocalYukiConfigurationReader>();
builder.Services.AddSingleton<YukiToolService>();

var extensionTools = new ExtensionToolRegistry(extensionCatalog).CreateMcpTools();
builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly()
    .WithTools(extensionTools);

var app = builder.Build();
await app.Services.GetRequiredService<LanceMemoryStore>().InitializeAsync();
await app.Services.GetRequiredService<LanceWellbeingArtifactStore>().InitializeAsync();
await app.RunAsync();
