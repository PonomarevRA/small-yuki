using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SmallYuki.Control.Features.ModelSetup;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>Exercises owned-process lifecycle without a model, downloads or a working user profile.</summary>
public sealed class LocalLlamaProcessManagerTests
{
    /// <summary>Hosted shutdown and DI cleanup may dispose the same singleton more than once.</summary>
    [Fact]
    public async Task Repeated_disposal_is_safe()
    {
        var manager = new LocalLlamaProcessManager(NullLogger<LocalLlamaProcessManager>.Instance);
        await manager.DisposeAsync();
        await manager.DisposeAsync();
        Assert.False(manager.IsManagedProcessRunning);
    }

    /// <summary>Concurrent cleanup callers must serialize and complete without using a disposed gate.</summary>
    [Fact]
    public async Task Concurrent_disposal_callers_complete()
    {
        var manager = new LocalLlamaProcessManager(NullLogger<LocalLlamaProcessManager>.Instance);
        var callers = new List<Task>();
        for (var index = 0; index < 16; index++)
        {
            callers.Add(Task.Run(async () => await manager.DisposeAsync()));
        }
        await Task.WhenAll(callers).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(manager.IsManagedProcessRunning);
    }

    /// <summary>Existing executable/model paths cannot reopen process ownership after shutdown.</summary>
    [Fact]
    public async Task Start_after_disposal_is_rejected()
    {
        var model = Path.GetTempFileName();
        var manager = new LocalLlamaProcessManager(NullLogger<LocalLlamaProcessManager>.Instance);
        try
        {
            var executable = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "where.exe")
                : "/bin/echo";
            Assert.True(File.Exists(executable));
            await manager.DisposeAsync();
            Assert.False(await manager.TryStartAsync(executable, model, CancellationToken.None));
            Assert.False(manager.IsManagedProcessRunning);
        }
        finally { await manager.DisposeAsync(); File.Delete(model); }
    }

    /// <summary>The native app uses Application Support: spaces, quotes and non-ASCII paths must stay one argv value.</summary>
    [Fact]
    public async Task Model_path_reaches_the_owned_process_as_one_argument()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "yuki argv пробел " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var executable = Path.Combine(root, "capture arguments.sh");
        var model = Path.Combine(root, "model \"quoted\" weights.gguf");
        var captured = executable + ".arguments";
        await File.WriteAllTextAsync(executable, "#!/bin/sh\nprintf '%s\\n' \"$@\" > \"$0.arguments\"\n");
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await File.WriteAllTextAsync(model, "synthetic fixture, not a model");
        var manager = new LocalLlamaProcessManager(NullLogger<LocalLlamaProcessManager>.Instance, Path.Combine(root, "logs"));
        try
        {
            Assert.True(await manager.TryStartAsync(executable, model, CancellationToken.None));
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (manager.IsManagedProcessRunning && DateTime.UtcNow < deadline) await Task.Delay(10);
            Assert.False(manager.IsManagedProcessRunning);
            var arguments = await File.ReadAllLinesAsync(captured);
            Assert.Equal("-m", arguments[0]);
            Assert.Equal(model, arguments[1]);
            Assert.Equal("--alias", arguments[2]);
            Assert.Equal("--no-webui", arguments[^1]);
            Assert.Equal(16, arguments.Length);
        }
        finally { await manager.DisposeAsync(); Directory.Delete(root, true); }
    }

    /// <summary>Uses the real hosted service: Stop disposes its manager before the DI owner repeats cleanup.</summary>
    [Fact]
    public async Task Host_stop_followed_by_DI_disposal_completes()
    {
        var root = Path.Combine(Path.GetTempPath(), "yuki-manager-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var http = new HttpClient(new RejectRequests()) { BaseAddress = new Uri("http://127.0.0.1:1/v1/") };
            var host = new HostBuilder().UseContentRoot(root).ConfigureServices(services =>
            {
                services.AddSingleton(_ => new LocalLlamaProcessManager(NullLogger<LocalLlamaProcessManager>.Instance));
                services.AddSingleton(services =>
                {
                    var options = new YukiOptions("http://127.0.0.1:1/v1/", "test", root, "test", 1, root, 1);
                    var llama = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));
                    // No model manifest is supplied: setup stays local and never starts inference.
                    return new ModelSetupService(new FixedClientFactory(http), llama,
                        services.GetRequiredService<LocalLlamaProcessManager>(), services.GetRequiredService<IHostEnvironment>(),
                        NullLogger<ModelSetupService>.Instance);
                });
                services.AddHostedService<ModelSetupHostedService>();
            }).Build();
            await using var lifetime = (IAsyncDisposable)host;
            await host.StartAsync();
            await host.StopAsync();
            Assert.False(host.Services.GetRequiredService<LocalLlamaProcessManager>().IsManagedProcessRunning);
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>Returns an inert client so this lifecycle fixture cannot contact a model or download service.</summary>
    private sealed class FixedClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    /// <summary>Any accidental network request is a fixture failure rather than a real service dependency.</summary>
    private sealed class RejectRequests : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Lifecycle tests must not send HTTP requests.");
    }
}
