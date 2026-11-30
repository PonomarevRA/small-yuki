using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Xunit.Sdk;

namespace SmallYuki.Mcp.Tests;

/// <summary>
/// Opt-in end-to-end checks against the same GGUF that the standalone app uses.
/// The fixture never pulls a model or image: it only mounts an already present GGUF read-only.
/// </summary>
[Trait("LiveModel", "true")]
public sealed class LiveIconGenerationDockerTests(DockerLlamaServerFixture server) : IClassFixture<DockerLlamaServerFixture>
{
    [SkippableTheory]
    [InlineData("минималистичный знак для панели управления", "minimal")]
    [InlineData("контурный символ для нового раздела приложения", "rounded")]
    [InlineData("простая пиктограмма для действия в интерфейсе", "bold")]
    public async Task Real_model_returns_two_renderable_safe_svg_variants(string description, string profileId)
    {
        server.RequireStarted();
        await using var data = new TemporaryIconData();
        var generator = await CreateGeneratorAsync(server, data);

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var result = await generator.GenerateAsync(new IconIntent(description, 2), profileId, timeout.Token);

        Assert.False(result.IsFallback);
        Assert.Equal(2, result.Variants.Count);
        Assert.All(result.Variants, variant => AssertSafeRenderableSvg(variant.PreviewDataUri));
    }

    [SkippableTheory]
    [InlineData("маяк у моря", "minimal")]
    [InlineData("контурный компас путешественника", "rounded")]
    [InlineData("шестеренка с ключом", "bold")]
    public async Task Real_model_default_strict_control_accepts_non_template_subjects(string description, string profileId)
    {
        server.RequireStarted();
        await using var data = new TemporaryIconData();
        var generator = await CreateGeneratorAsync(server, data);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var result = await generator.GenerateAsync(new IconIntent(description, 2), profileId, timeout.Token);

        Assert.False(result.IsFallback);
        Assert.Equal(2, result.Variants.Count);
        Assert.All(result.Variants, variant =>
        {
            // This verifies the bounded source-code critic contract, not an external visual or vision assessment.
            Assert.True(variant.QualityScore >= 85, "Default strict control must report a score of at least 85.");
            Assert.Null(variant.QualityNote);
            var svg = AssertSafeRenderableSvg(variant.PreviewDataUri);
            Assert.True(CountVisibleSvgElements(svg) >= 2, $"Expected a composed icon for '{description}', but only found {CountVisibleSvgElements(svg)} visible shape(s).");
        });
    }

    private static Task<IconGenerationService> CreateGeneratorAsync(DockerLlamaServerFixture server, TemporaryIconData data)
    {
        var client = new HttpClient { BaseAddress = server.ApiBaseUri, Timeout = Timeout.InfiniteTimeSpan };
        var options = new YukiOptions(server.ApiBaseUri.AbsoluteUri, server.ModelAlias, data.Path, "icon-e2e", 240, Directory.GetCurrentDirectory(), 1);
        var completer = new LlamaServerClient(client, options, new GlobalBehaviorRulesStore(options));
        return Task.FromResult(new IconGenerationService(completer, new IconStyleProfileStore(options)));
    }

    private static string AssertSafeRenderableSvg(string previewDataUri)
    {
        Assert.StartsWith("data:image/svg+xml;base64,", previewDataUri, StringComparison.Ordinal);
        var svg = Encoding.UTF8.GetString(Convert.FromBase64String(previewDataUri["data:image/svg+xml;base64,".Length..]));
        Assert.DoesNotContain("<script", svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href=", svg, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(svg, IconGenerationService.NormalizeSvg(svg));
        return svg;
    }

    private static int CountVisibleSvgElements(string svg)
    {
        ReadOnlySpan<string> tags = ["path", "circle", "rect", "ellipse", "line", "polyline", "polygon"];
        var count = 0;
        foreach (var tag in tags)
        {
            count += Regex.Matches(svg, $@"<{tag}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Count;
        }

        return count;
    }

    private sealed class TemporaryIconData : IAsyncDisposable
    {
        public TemporaryIconData()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "small-yuki-live-icon-e2e-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public ValueTask DisposeAsync()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
            return ValueTask.CompletedTask;
        }
    }
}

public sealed class DockerLlamaServerFixture : IAsyncLifetime
{
    private const string ImageDefault = "ghcr.io/ggml-org/llama.cpp:server";
    private const string NativeBaseUrlDefault = "http://127.0.0.1:8081/v1/";
    private string? _containerId;
    private string? _skipReason;

    public Uri ApiBaseUri { get; private set; } = new("http://127.0.0.1:1/v1/");
    public string ModelAlias { get; private set; } = "small-yuki-icon-e2e";

    public async Task InitializeAsync()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("SMALL_YUKI_ICON_E2E"), "true", StringComparison.OrdinalIgnoreCase))
        {
            _skipReason = "Set SMALL_YUKI_ICON_E2E=true to run live-icon checks.";
            return;
        }

        var configuredBaseUrl = Environment.GetEnvironmentVariable("SMALL_YUKI_ICON_E2E_BASE_URL");
        var nativeBaseUrl = string.IsNullOrWhiteSpace(configuredBaseUrl) ? NativeBaseUrlDefault : configuredBaseUrl;
        if (await TryUseExistingServerAsync(nativeBaseUrl))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(configuredBaseUrl))
        {
            _skipReason = $"Configured llama-server endpoint is unavailable: {configuredBaseUrl}";
            return;
        }

        var modelPath = Environment.GetEnvironmentVariable("SMALL_YUKI_ICON_E2E_MODEL_PATH")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "small-yuki", "models", "Qwen_Qwen3.5-4B-Q4_K_M.gguf");
        if (!File.Exists(modelPath))
        {
            _skipReason = "The standalone GGUF model was not found. Set SMALL_YUKI_ICON_E2E_MODEL_PATH to an existing local file.";
            return;
        }

        var image = Environment.GetEnvironmentVariable("SMALL_YUKI_ICON_E2E_IMAGE") ?? ImageDefault;
        if ((await Docker.RunAsync("image", "inspect", image)).ExitCode != 0)
        {
            _skipReason = $"No llama-server on {nativeBaseUrl} and Docker image {image} is not cached. Start the local runtime or set SMALL_YUKI_ICON_E2E_BASE_URL.";
            return;
        }

        var started = await Docker.RunAsync(
            "run", "--pull=never", "--rm", "--detach",
            "--label", "small-yuki.live-icon-e2e=true",
            "--cap-drop=ALL", "--security-opt=no-new-privileges", "--pids-limit=128",
            "--publish", "127.0.0.1::8080",
            "--mount", $"type=bind,source={modelPath},target=/models/standalone.gguf,readonly",
            image,
            "-m", "/models/standalone.gguf", "--alias", "small-yuki-icon-e2e",
            "--host", "0.0.0.0", "--port", "8080", "-c", "4096", "-n", "2048", "--parallel", "1", "--jinja", "--no-webui");
        if (started.ExitCode != 0 || string.IsNullOrWhiteSpace(started.StandardOutput))
        {
            _skipReason = "Docker could not start the isolated llama-server container.";
            return;
        }

        _containerId = started.StandardOutput.Trim();
        try
        {
            var port = await WaitForPortAsync(_containerId);
            ApiBaseUri = new Uri($"http://127.0.0.1:{port}/v1/", UriKind.Absolute);
            using var http = new HttpClient { BaseAddress = ApiBaseUri, Timeout = TimeSpan.FromSeconds(5) };
            for (var attempt = 0; attempt < 45; attempt++)
            {
                try
                {
                    using var response = await http.GetAsync("models");
                    if (response.IsSuccessStatusCode) return;
                }
                catch (HttpRequestException)
                {
                    // Model loading is expected to take time; no model output is captured or logged.
                }

                await Task.Delay(TimeSpan.FromSeconds(2));
            }

            _skipReason = "The Docker llama-server did not become ready within 90 seconds.";
        }
        catch
        {
            _skipReason = "The Docker llama-server did not expose a loopback port.";
        }
    }

    public async Task DisposeAsync()
    {
        if (!string.IsNullOrWhiteSpace(_containerId))
        {
            await Docker.RunAsync("rm", "--force", _containerId);
        }
    }

    public void RequireStarted() => Skip.IfNot(_skipReason is null, _skipReason);

    private async Task<bool> TryUseExistingServerAsync(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || !uri.IsLoopback || uri.Scheme != Uri.UriSchemeHttp)
        {
            return false;
        }

        using var http = new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(3) };
        try
        {
            using var response = await http.GetAsync("models");
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            ApiBaseUri = uri;
            ModelAlias = Environment.GetEnvironmentVariable("SMALL_YUKI_ICON_E2E_MODEL_ALIAS")
                ?? Environment.GetEnvironmentVariable("SMALL_YUKI_MODEL")
                ?? await ReadFirstModelAliasAsync(response)
                ?? "small-yuki-local";
            return true;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    private static async Task<string?> ReadFirstModelAliasAsync(HttpResponseMessage response)
    {
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var document = await System.Text.Json.JsonDocument.ParseAsync(stream);
        if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } alias)
                {
                    return alias;
                }
            }
        }

        if (document.RootElement.TryGetProperty("models", out var models) && models.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var item in models.EnumerateArray())
            {
                if (item.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } alias)
                {
                    return alias;
                }
            }
        }

        return null;
    }

    private static async Task<int> WaitForPortAsync(string containerId)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var port = await Docker.RunAsync("port", containerId, "8080/tcp");
            if (port.ExitCode == 0)
            {
                var binding = port.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (binding is not null && binding.LastIndexOf(':') is var separator && separator >= 0 && int.TryParse(binding[(separator + 1)..], out var value))
                {
                    return value;
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        throw new InvalidOperationException();
    }

    private static class Docker
    {
        internal static async Task<ProcessResult> RunAsync(params string[] arguments)
        {
            using var process = new Process { StartInfo = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false } };
            foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token);
            return new ProcessResult(process.ExitCode, await stdout, await stderr);
        }

        internal sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
    }
}
