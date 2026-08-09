using SmallYuki.Mcp;
using SmallYuki.Acp;
using Microsoft.Extensions.Logging.Abstractions;

AcpLaunchOptions.Apply(args);
var options = YukiOptions.FromEnvironment();
var behaviorRules = new GlobalBehaviorRulesStore(options);
var llama = new LlamaServerClient(new HttpClient
{
    BaseAddress = new Uri(options.LlamaBaseUrl),
    Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds)
}, options, behaviorRules);

await using var memory = new LanceMemoryStore(options);
await memory.InitializeAsync();

var policy = new LocalPolicyStore(options);
var fileReader = new LocalFileReader(options, policy);
var fileWriter = new WorkspaceFileWriter(options, policy);
var simpleApps = new SimpleAppBuilder(fileWriter, policy);
var history = new InteractionHistoryStore(options);
var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
var configuration = new LocalYukiConfigurationReader(options, policy, externalMcp, behaviorRules);
var service = new YukiToolService(
    llama,
    memory,
    policy,
    fileReader,
    fileWriter,
    new LocalModelTaskQueue(options),
    history,
    new TaskOrchestrationService(llama, new WorkspaceScout(options, fileReader, policy), policy, history, configuration),
    externalMcp,
    simpleApps);

await new AcpProtocolHost(service, Console.In, Console.Out).RunAsync(CancellationToken.None);
