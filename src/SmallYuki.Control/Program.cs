using SmallYuki.Mcp;
using SmallYuki.Control.Features.Apps;
using SmallYuki.Control.Features.Chats;
using SmallYuki.Control.Features.Connections;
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
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<InProcessModelAdmission>();
builder.Services.AddSingleton<PrivateModelMetrics>();
builder.Services.AddSingleton<YukiOperationTelemetry>();
builder.Services.AddSingleton<LocalPolicyStore>();
builder.Services.AddSingleton<GlobalBehaviorRulesStore>();
builder.Services.AddSingleton<ApprovedMcpClientManager>();
builder.Services.AddSingleton<BcsSearchService>();
builder.Services.AddSingleton<LocalYukiConfigurationReader>();
builder.Services.AddSingleton<InteractionHistoryStore>();
builder.Services.AddSingleton<ChatSessionStore>();
builder.Services.AddSingleton<ChatContextBudgetEstimator>();
builder.Services.AddSingleton<LocalFileReader>();
builder.Services.AddSingleton<WorkspaceAttachmentService>();
builder.Services.AddSingleton<WorkspaceFileWriter>();
builder.Services.AddSingleton<SimpleAppBuilder>();
builder.Services.AddSingleton<ModelAssistedAppDesigner>();
builder.Services.AddSingleton<ProjectWorkspaceService>();
builder.Services.AddSingleton<WorkspaceScout>();
builder.Services.AddSingleton<TaskOrchestrationService>();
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

var app = builder.Build();
app.Urls.Add("http://127.0.0.1:8090");
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapSettingsEndpoints();
app.MapChatEndpoints();
app.MapConnectionEndpoints();
app.MapSimpleAppEndpoints();
app.MapRuntimeEndpoints();
app.MapProjectEndpoints();

app.MapFallbackToFile("index.html");
await app.RunAsync();
