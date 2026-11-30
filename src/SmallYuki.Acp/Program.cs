using SmallYuki.Observability;
using SmallYuki.Mcp;
using SmallYuki.Acp;
using Microsoft.Extensions.Logging.Abstractions;

AcpLaunchOptions.Apply(args);
var options = YukiOptions.FromEnvironment();
await using var journal = OperationJournal.CreateHost("acp");
var telemetry = new YukiOperationTelemetry(options, journal);
var behaviorRules = new GlobalBehaviorRulesStore(options);
var llama = new LlamaServerClient(new HttpClient
{
    BaseAddress = new Uri(options.LlamaBaseUrl),
    Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds)
}, options, behaviorRules, new InProcessModelAdmission(options), new PrivateModelMetrics(options), telemetry);

await using var memory = new LanceMemoryStore(options);
await memory.InitializeAsync();

var policy = new LocalPolicyStore(options);
var fileReader = new LocalFileReader(options, policy);
var fileWriter = new WorkspaceFileWriter(options, policy);
var simpleApps = new SimpleAppBuilder(fileWriter, policy);
var history = new InteractionHistoryStore(options);
var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance, journal);
var configuration = new LocalYukiConfigurationReader(options, policy, externalMcp, behaviorRules);
var service = new YukiToolService(
    llama,
    memory,
    policy,
    fileReader,
    fileWriter,
    new LocalModelTaskQueue(options),
    history,
    new TaskOrchestrationService(llama, new WorkspaceScout(options, fileReader, policy), policy, history, configuration, operationTelemetry: telemetry),
    externalMcp,
    simpleApps);

await new AcpProtocolHost(service, Console.In, Console.Out).RunAsync(CancellationToken.None);
