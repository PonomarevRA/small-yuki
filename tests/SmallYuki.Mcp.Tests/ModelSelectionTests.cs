using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SmallYuki.Control.Features.ModelSetup;

namespace SmallYuki.Mcp.Tests;

/// <summary>Exercises model replacement and recovery using tiny synthetic weights and an owned inert process.</summary>
public sealed class ModelSelectionTests
{
    /// <summary>Only a successful catalog identity survives a new catalog instance; damaged state safely uses the original.</summary>
    [Fact]
    public void Selection_is_atomic_known_and_restartable()
    {
        using var fixture = new Fixture();
        var catalog = new LocalModelCatalog(fixture.ManifestPath, fixture.Root);
        Assert.Equal("first", LocalModelCatalog.Identity(catalog.ReadSelected()));
        catalog.SaveSelected(catalog.Models[1]);
        Assert.Equal("second", LocalModelCatalog.Identity(new LocalModelCatalog(fixture.ManifestPath, fixture.Root).ReadSelected()));
        File.WriteAllText(Path.Combine(fixture.Root, "selected-model.json"), "\"unknown-model\"");
        Assert.Equal("first", LocalModelCatalog.Identity(catalog.ReadSelected()));
        File.WriteAllText(Path.Combine(fixture.Root, "selected-model.json"), "{broken");
        Assert.Equal("first", LocalModelCatalog.Identity(catalog.ReadSelected()));
    }

    /// <summary>A partial or truncated file cannot be offered as an installed model.</summary>
    [Fact]
    public void Catalog_rejects_incomplete_weights_and_unsafe_filenames()
    {
        using var fixture = new Fixture();
        var catalog = new LocalModelCatalog(fixture.ManifestPath, fixture.Root);
        var model = catalog.Models[1];
        Assert.True(LocalModelCatalog.IsInstalled(model, fixture.SecondPath));
        File.WriteAllText(fixture.SecondPath, "short");
        Assert.False(LocalModelCatalog.IsInstalled(model, fixture.SecondPath));
        var unsafeModel = model with { FileName = "../outside.gguf" };
        File.WriteAllText(Path.Combine(fixture.Root, "models/model-catalog.json"), JsonSerializer.Serialize(new[] { unsafeModel }));
        Assert.Throws<InvalidOperationException>(() => new LocalModelCatalog(fixture.ManifestPath, fixture.Root));
    }

    /// <summary>The shipped original model must also have an exact size so truncated weights cannot appear selectable.</summary>
    [Fact]
    public void Shipped_primary_manifest_excludes_truncated_original_weights()
    {
        var manifestPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../models/model-manifest.json"));
        var original = ModelManifestReader.Load(manifestPath);
        Assert.Equal(3013027808, original.SizeBytes);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "truncated original weights");
            Assert.False(LocalModelCatalog.IsInstalled(original, path));
        }
        finally { File.Delete(path); }
    }

    /// <summary>Maintenance cannot preempt active work and denies new work until released, including repeated cleanup.</summary>
    [Fact]
    public async Task Admission_maintenance_does_not_interrupt_active_generation()
    {
        using var fixture = new Fixture();
        var admission = new InProcessModelAdmission(fixture.Options);
        var started = new TaskCompletionSource();
        var finish = new TaskCompletionSource();
        var running = admission.ExecuteAsync(async token => { started.SetResult(); await finish.Task; return 42; }, CancellationToken.None);
        await started.Task;
        Assert.Null(admission.TryBeginMaintenance());
        finish.SetResult();
        Assert.Equal(42, await running);
        var lease = admission.TryBeginMaintenance();
        Assert.NotNull(lease);
        Assert.Null(admission.TryBeginMaintenance());
        await Assert.ThrowsAsync<InvalidOperationException>(() => admission.ExecuteAsync(_ => Task.FromResult(1), CancellationToken.None));
        lease.Dispose(); lease.Dispose();
        Assert.Equal(1, await admission.ExecuteAsync(_ => Task.FromResult(1), CancellationToken.None));
    }

    /// <summary>A rejected download must preserve already installed weights and never promote corrupt bytes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Download_verifies_before_replacing_existing_file(bool wrongSize)
    {
        using var fixture = new Fixture();
        var old = File.ReadAllBytes(fixture.SecondPath);
        var response = new StaticHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[12]) });
        using var http = new HttpClient(response);
        var downloader = new ModelDownloadService(new ClientFactory(http));
        var model = fixture.Second with { SizeBytes = wrongSize ? 13 : 12 };
        await Assert.ThrowsAsync<InvalidOperationException>(() => downloader.DownloadAsync(model, fixture.SecondPath,
            new Progress<(long, long?)>(), CancellationToken.None));
        Assert.Equal(old, File.ReadAllBytes(fixture.SecondPath));
    }

    /// <summary>Both switches replace the owned process, persist only ready models and reject missing/unknown choices.</summary>
    [Fact]
    public async Task Switching_round_trip_and_corrupt_target_preserve_previous_model()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await using var manager = new LocalLlamaProcessManager(NullLogger<LocalLlamaProcessManager>.Instance, Path.Combine(fixture.Root, "logs"));
        using var http = new HttpClient(new StaticHandler(request => RuntimeResponse(request, manager))) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var setup = fixture.CreateSetup(http, manager);
        try
        {
            setup.StartBackgroundSetupIfNeeded();
            await WaitForIdle(setup);
            Assert.Equal("first", setup.GetSelection().ActiveId);
            Assert.False((await setup.SelectAsync("unknown", CancellationToken.None)).Accepted);
            Assert.True((await setup.SelectAsync("second", CancellationToken.None)).Accepted);
            await WaitForIdle(setup);
            Assert.Equal("second", setup.GetSelection().ActiveId);
            Assert.Equal("second", LocalModelCatalog.Identity(new LocalModelCatalog(fixture.ManifestPath, fixture.Root).ReadSelected()));
            Assert.True((await setup.SelectAsync("first", CancellationToken.None)).Accepted);
            await WaitForIdle(setup);
            Assert.Equal("first", setup.GetSelection().ActiveId);
            // Keep length unchanged: the preflight size check passes, while SHA-256 must reject these bytes.
            File.WriteAllBytes(fixture.SecondPath, new byte[12]);
            Assert.True((await setup.SelectAsync("second", CancellationToken.None)).Accepted);
            await WaitForIdle(setup);
            Assert.Equal("first", setup.GetSelection().ActiveId);
            Assert.Contains("Не удалось", setup.GetSelection().Message);
            Assert.Equal("first", LocalModelCatalog.Identity(new LocalModelCatalog(fixture.ManifestPath, fixture.Root).ReadSelected()));
        }
        finally { await setup.StopAsync(CancellationToken.None); }
    }

    /// <summary>A failed process start restores the previous runtime and never persists the rejected choice.</summary>
    [Fact]
    public async Task Failed_target_startup_restores_previous_runtime()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var executable = Environment.GetEnvironmentVariable("SMALL_YUKI_LLAMA_SERVER_BIN")!;
        File.WriteAllText(executable, "#!/bin/sh\ncase \"$2\" in *second.gguf) exit 11;; esac\nexec sleep 30\n");
        await using var manager = new LocalLlamaProcessManager(NullLogger<LocalLlamaProcessManager>.Instance, Path.Combine(fixture.Root, "logs"));
        using var http = new HttpClient(new StaticHandler(request => manager.ModelPath == fixture.SecondPath
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : RuntimeResponse(request, manager))) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var setup = fixture.CreateSetup(http, manager);
        try
        {
            setup.StartBackgroundSetupIfNeeded();
            await WaitForIdle(setup);
            Assert.True((await setup.SelectAsync("second", CancellationToken.None)).Accepted);
            await WaitForIdle(setup);
            Assert.Equal("first", setup.GetSelection().ActiveId);
            Assert.Equal("first", LocalModelCatalog.Identity(new LocalModelCatalog(fixture.ManifestPath, fixture.Root).ReadSelected()));
            Assert.Contains("Не удалось", setup.GetSelection().Message);
        }
        finally { await setup.StopAsync(CancellationToken.None); }
    }

    /// <summary>A healthy external listener is never killed or silently relabelled as the selected local model.</summary>
    [Fact]
    public async Task External_runtime_cannot_be_replaced()
    {
        using var fixture = new Fixture();
        await using var manager = new LocalLlamaProcessManager(NullLogger<LocalLlamaProcessManager>.Instance);
        using var http = new HttpClient(new StaticHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var setup = fixture.CreateSetup(http, manager);
        setup.StartBackgroundSetupIfNeeded();
        await WaitForIdle(setup);
        var result = await setup.SelectAsync("second", CancellationToken.None);
        Assert.False(result.Accepted);
        Assert.Null(setup.GetSelection().ActiveId);
        Assert.False(manager.IsManagedProcessRunning);
        await setup.StopAsync(CancellationToken.None);
    }

    /// <summary>Simulates only the readiness/identity/slots contracts; no listener or model is used.</summary>
    private static HttpResponseMessage RuntimeResponse(HttpRequestMessage request, LocalLlamaProcessManager manager)
    {
        if (!manager.IsManagedProcessRunning) return new(HttpStatusCode.ServiceUnavailable);
        if (request.RequestUri!.AbsolutePath == "/props") return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { model_path = manager.ModelPath }) };
        if (request.RequestUri.AbsolutePath == "/slots") return new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { new { is_processing = false } }) };
        return new(HttpStatusCode.OK);
    }

    /// <summary>Bounds asynchronous setup polling so failures cannot leave the test runner waiting indefinitely.</summary>
    private static async Task WaitForIdle(ModelSetupService setup)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (setup.GetSelection().Busy) await Task.Delay(10, timeout.Token);
    }

    private sealed class StaticHandler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(response(request));
    }
    private sealed class ClientFactory(HttpClient client) : IHttpClientFactory { public HttpClient CreateClient(string name) => client; }

    /// <summary>Owns isolated environment variables, tiny catalog files and a short-lived executable fixture.</summary>
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "yuki-model-selection-" + Guid.NewGuid().ToString("N"));
        public string ManifestPath => Path.Combine(Root, "models/model-manifest.json");
        public string SecondPath => Path.Combine(Root, "models/second.gguf");
        public ModelManifest Second { get; }
        public YukiOptions Options => new("http://127.0.0.1:8081/v1/", "fixture", Root, "fixture", 5, Root, 2);
        private readonly Dictionary<string, string?> _previous = new();

        public Fixture()
        {
            Directory.CreateDirectory(Path.Combine(Root, "models"));
            foreach (var key in new[] { "SMALL_YUKI_HOME", "SMALL_YUKI_MODEL_PATH", "SMALL_YUKI_MODEL_PATH_EXPLICIT", "SMALL_YUKI_LLAMA_BASE_URL", "SMALL_YUKI_LLAMA_SERVER_BIN", "SMALL_YUKI_AUTO_DOWNLOAD_MODEL" })
            {
                _previous[key] = Environment.GetEnvironmentVariable(key);
                Environment.SetEnvironmentVariable(key, null);
            }
            Environment.SetEnvironmentVariable("SMALL_YUKI_HOME", Root);
            var bytes = System.Text.Encoding.UTF8.GetBytes("tiny weights");
            var first = new ModelManifest { Id = "first", DisplayName = "First", FileName = "first.gguf", DownloadUrl = "https://example.invalid/weights", Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), SizeBytes = bytes.Length };
            Second = first with { Id = "second", DisplayName = "Second", FileName = "second.gguf" };
            File.WriteAllBytes(Path.Combine(Root, "models/first.gguf"), bytes);
            File.WriteAllBytes(SecondPath, bytes);
            File.WriteAllText(ManifestPath, JsonSerializer.Serialize(first));
            File.WriteAllText(Path.Combine(Root, "models/model-catalog.json"), JsonSerializer.Serialize(new[] { Second }));
            if (!OperatingSystem.IsWindows())
            {
                var executable = Path.Combine(Root, "fake llama.sh");
                File.WriteAllText(executable, "#!/bin/sh\nexec sleep 30\n");
                File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                Environment.SetEnvironmentVariable("SMALL_YUKI_LLAMA_SERVER_BIN", executable);
            }
        }

        public ModelSetupService CreateSetup(HttpClient http, LocalLlamaProcessManager manager) => new(new ClientFactory(http),
            new LlamaServerClient(http, Options, new GlobalBehaviorRulesStore(Options)), manager,
            new TestEnvironment { ContentRootPath = Root }, NullLogger<ModelSetupService>.Instance);

        public void Dispose()
        {
            foreach (var (key, value) in _previous) Environment.SetEnvironmentVariable(key, value);
            Directory.Delete(Root, true);
        }
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Fixture";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
