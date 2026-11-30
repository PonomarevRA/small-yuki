using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace SmallYuki.Mcp.Tests;

/// <summary>Checks active-window discovery and exact MCP generation admission without loading real weights.</summary>
public sealed class ModelContextTests
{
    [Fact]
    public async Task Discovery_tracks_replaced_model_and_window_without_restart_or_model_name_table()
    {
        using var f = new Fixture();
        var first = await f.Runtime.GetAsync(default);
        f.Handler.Window = 4096; f.Handler.Name = "replacement.gguf";
        var next = await f.Runtime.GetAsync(default);
        Assert.Equal(8192, first.ContextWindowTokens);
        Assert.Equal(4096, next.ContextWindowTokens);
        Assert.Equal("replacement.gguf", next.Name);
        Assert.NotEqual(first.Identity, next.Identity);
        Assert.DoesNotContain("model_path", JsonSerializer.Serialize(next));
        Assert.DoesNotContain("Identity", JsonSerializer.Serialize(next));
    }

    [Fact]
    public async Task Unavailable_runtime_never_claims_configured_window_as_observed()
    {
        using var f = new Fixture();f.Handler.Unavailable = true;
        var value = await f.Runtime.GetAsync(default);
        Assert.Equal("unavailable", value.Status);
        Assert.Null(value.ContextWindowTokens);
        Assert.Equal(8192,value.ConfiguredContextWindowTokens);
        var result = await f.Service.ExecuteAsync(new("question", "context"), default);
        Assert.Equal("runtime_unavailable", result.Error);
        Assert.Equal(0, f.Handler.Generations);
    }

    [Fact]
    public async Task Large_context_is_sent_once_without_thinking_and_reports_real_usage()
    {
        using var f = new Fixture();
        var result = await f.Service.ExecuteAsync(new("Which fact answers the question?", new string('x', 6000), 128), default);
        Assert.Equal("completed", result.Status);
        Assert.Equal(1, f.Handler.Generations);
        Assert.Equal(8192,result.Runtime.ContextWindowTokens);
        Assert.Equal(200,result.Usage!.PromptTokens);
        Assert.Equal(128,f.Handler.Wire.GetProperty("max_tokens").GetInt32());
        Assert.False(f.Handler.Wire.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        Assert.Contains(new string('x',6000),f.Handler.Wire.GetProperty("messages")[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Token_overflow_rejects_before_generation_without_clipping_the_packet()
    {
        using var f = new Fixture(); f.Handler.TokenCount=8100;
        var result=await f.Service.ExecuteAsync(new("question",new string('x',6000),128),default);
        Assert.Equal("context_exceeded",result.Error);
        Assert.Null(result.Content);
        Assert.Equal(0,f.Handler.Generations);
    }

    [Fact]
    public async Task Changed_runtime_during_preflight_rejects_without_generation()
    {
        using var f = new Fixture();f.Handler.ChangeOnTokenize=true;
        var result=await f.Service.ExecuteAsync(new("question","context",128),default);
        Assert.Equal("runtime_changed",result.Error);
        Assert.Equal(0,f.Handler.Generations);
    }

    [Fact]
    public async Task Context_profile_excludes_persisted_preferences_but_still_enforces_capability_policy()
    {
        using var f = new Fixture();
        var snapshot = await f.Rules.GetAsync(default);
        await f.Rules.SaveAsync(snapshot.Revision, ["PERSISTED_PREFERENCE_MARKER"], default);
        var result = await f.Service.ExecuteAsync(new("question", "supplied evidence", 128), default);
        Assert.Equal("completed", result.Status);
        var wire = f.Handler.Wire.GetRawText();
        Assert.DoesNotContain("PERSISTED_PREFERENCE_MARKER", wire);
        Assert.DoesNotContain("Global behaviour preferences", wire);
        Assert.Contains("supplied evidence", wire);
        await f.Policy.SaveAsync(LocalPolicy.Default with { SummarizeEnabled = false }, default);
        var denied = await f.Service.ExecuteAsync(new("question", "context", 128), default);
        Assert.Equal("policy_disabled", denied.Error);
        Assert.Equal(1, f.Handler.Generations);
    }

    /// <summary>Isolates local policy/rules and uses the same production client/preflight as public MCP.</summary>
    private sealed class Fixture : IDisposable
    {
        private readonly string root=Path.Combine(Path.GetTempPath(),"yuki-context-"+Guid.NewGuid().ToString("N"));
        private readonly HttpClient http;
        internal Handler Handler {get;}=new();
        internal ModelRuntimeService Runtime {get;}
        internal ContextAnswerService Service {get;}
        internal GlobalBehaviorRulesStore Rules {get;}
        internal LocalPolicyStore Policy {get;}
        public Fixture()
        {
            Directory.CreateDirectory(root);
            var options=new YukiOptions("http://localhost:8081/v1/","alias",root,"test",30,root,16, SupportsThinking: true, EnableThinking: true);
            http=new(Handler){BaseAddress=new Uri(options.LlamaBaseUrl)};
            Runtime=new(http,options);
            Rules=new(options); Policy=new(options);
            var model=new LlamaServerClient(http,options,Rules,
                new InProcessModelAdmission(options),new PrivateModelMetrics(options),runtime:Runtime);
            Service=new(model,Runtime,Policy,options);
        }
        public void Dispose(){http.Dispose();Directory.Delete(root,true);}
    }

    /// <summary>Produces real-shaped runtime/tokenizer responses and counts physical completion dispatches.</summary>
    private sealed class Handler : HttpMessageHandler
    {
        internal int Window=8192,TokenCount=200,Generations;
        internal string Name="model.gguf";
        internal bool Unavailable,ChangeOnTokenize;
        internal JsonElement Wire;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var path=request.RequestUri!.AbsolutePath;
            if(Unavailable)return new(HttpStatusCode.ServiceUnavailable);
            object body;
            if(path=="/props")body=new {model_alias="alias",model_path="/weights/"+Name,default_generation_settings=new {n_ctx=Window}};
            else if(path=="/apply-template")body=new {prompt="template"};
            else if(path=="/tokenize")
            {
                if(ChangeOnTokenize)Window=4096;
                body=new {tokens=Enumerable.Range(0,TokenCount).ToArray()};
            }
            else
            {
                Assert.Equal("/v1/chat/completions",path);
                Wire=await request.Content!.ReadFromJsonAsync<JsonElement>(token);Generations++;
                body=new {choices=new[]{new {message=new {content="answer"},finish_reason="stop"}},
                    usage=new {prompt_tokens=200,completion_tokens=5,total_tokens=205}};
            }
            return new(HttpStatusCode.OK){Content=JsonContent.Create(body)};
        }
    }
}
