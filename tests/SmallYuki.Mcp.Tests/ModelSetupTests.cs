namespace SmallYuki.Mcp.Tests;

public sealed class ModelSetupTests
{
    [Fact]
    public void Manifest_reader_loads_download_url_and_checksum()
    {
        var manifestPath = Path.Combine(Path.GetTempPath(), "small-yuki-manifest-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(manifestPath, """
            {
              "alias": "small-yuki-local",
              "fileName": "sample.gguf",
              "source": "https://huggingface.co/example/model",
              "downloadUrl": "https://huggingface.co/example/model/resolve/main/sample.gguf",
              "sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            }
            """);
        try
        {
            var manifest = ModelManifestReader.Load(manifestPath);
            Assert.Equal("sample.gguf", manifest.FileName);
            Assert.Contains("huggingface.co", manifest.DownloadUrl, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(64, manifest.Sha256.Length);
        }
        finally
        {
            File.Delete(manifestPath);
        }
    }

    [Fact]
    public void Manifest_reader_builds_download_url_from_source_when_missing()
    {
        var manifestPath = Path.Combine(Path.GetTempPath(), "small-yuki-manifest-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(manifestPath, """
            {
              "alias": "small-yuki-local",
              "fileName": "sample.gguf",
              "source": "https://huggingface.co/example/model",
              "sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            }
            """);
        try
        {
            var manifest = ModelManifestReader.Load(manifestPath);
            Assert.Equal("https://huggingface.co/example/model/resolve/main/sample.gguf", manifest.DownloadUrl);
        }
        finally
        {
            File.Delete(manifestPath);
        }
    }

    [Fact]
    public void Path_resolver_uses_home_models_directory_by_default()
    {
        var home = Path.Combine(Path.GetTempPath(), "small-yuki-path-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("SMALL_YUKI_HOME", home);
        Environment.SetEnvironmentVariable("SMALL_YUKI_MODEL_PATH", null);
        Environment.SetEnvironmentVariable("SMALL_YUKI_MODEL_PATH_EXPLICIT", null);
        try
        {
            var manifest = new ModelManifest
            {
                FileName = "sample.gguf",
                Source = "https://example.test",
                DownloadUrl = "https://example.test/file.gguf",
                Sha256 = new string('a', 64)
            };
            var path = ModelPathResolver.ResolveModelPath(manifest);
            Assert.Equal(Path.Combine(home, "models", "sample.gguf"), path);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SMALL_YUKI_HOME", null);
        }
    }

    [Fact]
    public void Auto_download_is_enabled_only_when_launcher_sets_flag()
    {
        Environment.SetEnvironmentVariable("SMALL_YUKI_AUTO_DOWNLOAD_MODEL", "1");
        Environment.SetEnvironmentVariable("SMALL_YUKI_MODEL_PATH_EXPLICIT", null);
        try
        {
            Assert.True(ModelPathResolver.ShouldAutoDownloadModel());
        }
        finally
        {
            Environment.SetEnvironmentVariable("SMALL_YUKI_AUTO_DOWNLOAD_MODEL", null);
        }
    }
}
