using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.ModelSetup;

/// <summary>Coordinates first-run model download, verification, and llama-server startup.</summary>
public sealed partial class ModelSetupService(
    IHttpClientFactory httpClientFactory,
    LlamaServerClient llama,
    LocalLlamaProcessManager llamaProcessManager,
    IHostEnvironment environment,
    ILogger<ModelSetupService> logger)
{
    private readonly ModelDownloadService _downloader = new(httpClientFactory);
    private readonly object _sync = new();
    private ModelSetupPhase _phase = ModelSetupPhase.WaitingForDownload;
    private long _bytesReceived;
    private long? _totalBytes;
    private string? _error;
    private string? _modelPath;
    private ModelManifest? _manifest;
    private Task? _setupTask;
    private LocalModelCatalog? _catalog;
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>Reads model setup status after probing the runtime.</summary>
    public async Task<ModelSetupStatus> GetStatusAsync(CancellationToken cancellationToken) =>
        GetStatus(await llama.IsHealthyAsync(cancellationToken));

    /// <summary>Uses the readiness already measured by the same status request.</summary>
    internal ModelSetupStatus GetStatus(bool llamaReady)
    {
        lock (_sync)
        {
            return BuildStatusUnsafe(llamaReady);
        }
    }

    /// <summary>Starts the persisted catalog choice without blocking application startup.</summary>
    public void StartBackgroundSetupIfNeeded()
    {
        lock (_sync)
        {
            if (_setupTask is { IsCompleted: false })
            {
                return;
            }

            try
            {
                _catalog = new LocalModelCatalog(ModelPathResolver.ResolveManifestPath(environment.ContentRootPath), ModelPathResolver.ResolveHome());
                _manifest = ModelPathResolver.IsModelPathExplicit() ? _catalog.Models[0] : _catalog.ReadSelected();
                _modelPath = ModelPathResolver.ResolveModelPath(_manifest);
                if (LocalModelCatalog.IsInstalled(_manifest, _modelPath))
                {
                    _phase = ModelSetupPhase.StartingServer;
                    _setupTask = RunExistingModelStartupAsync(_manifest, _modelPath);
                    return;
                }

                if (!ModelPathResolver.ShouldAutoDownloadModel() || ModelPathResolver.IsModelPathExplicit())
                {
                    _phase = ModelSetupPhase.WaitingForDownload;
                    return;
                }

                _phase = ModelSetupPhase.Downloading;
                _setupTask = RunDownloadAndStartupAsync(_manifest, _modelPath);
            }
            catch (Exception exception)
            {
                _phase = ModelSetupPhase.Failed;
                _error = exception.Message;
            }
        }
    }

    private async Task RunExistingModelStartupAsync(ModelManifest manifest, string modelPath)
    {
        try
        {
            await TryEnsureLlamaReadyAsync(manifest, modelPath, _lifetime.Token);
        }
        catch (Exception exception)
        {
            lock (_sync)
            {
                _phase = ModelSetupPhase.Failed;
                _error = exception.Message;
            }

            logger.LogError(exception, "Failed to start llama-server for an existing model.");
        }
    }

    private async Task RunDownloadAndStartupAsync(ModelManifest manifest, string modelPath)
    {
        try
        {
            var progress = new Progress<(long Received, long? Total)>(update =>
            {
                lock (_sync)
                {
                    _bytesReceived = update.Received;
                    _totalBytes = update.Total;
                }
            });

            await _downloader.DownloadAsync(manifest, modelPath, progress, _lifetime.Token);
            lock (_sync)
            {
                _phase = ModelSetupPhase.Verifying;
            }

            lock (_sync)
            {
                _phase = ModelSetupPhase.StartingServer;
            }

            await TryEnsureLlamaReadyAsync(manifest, modelPath, _lifetime.Token);
        }
        catch (Exception exception)
        {
            lock (_sync)
            {
                _phase = ModelSetupPhase.Failed;
                _error = exception.Message;
            }

            logger.LogError(exception, "Automatic model setup failed.");
            // Keep a verified download even when runtime startup fails; the next launch can retry it.
        }
    }

    private async Task TryEnsureLlamaReadyAsync(ModelManifest manifest, string modelPath, CancellationToken cancellationToken)
    {
        if (await llama.IsHealthyAsync(cancellationToken))
        {
            if (_switching && (!llamaProcessManager.IsManagedProcessRunning || llamaProcessManager.ModelPath != modelPath))
                throw new InvalidOperationException("Адрес модели занят другим сервером.");
            lock (_sync)
            {
                _phase = ModelSetupPhase.Ready;
                _error = null;
            }

            return;
        }

        var llamaPath = ModelPathResolver.ResolveLlamaServerPath();
        if (!File.Exists(llamaPath))
        {
            lock (_sync)
            {
                _phase = ModelSetupPhase.MissingServer;
                _error = null;
            }

            return;
        }

        if (!await llamaProcessManager.TryStartAsync(llamaPath, modelPath, cancellationToken))
        {
            lock (_sync)
            {
                _phase = ModelSetupPhase.MissingServer;
            }

            return;
        }

        for (var attempt = 0; attempt < 360; attempt++)
        {
            if (!llamaProcessManager.IsManagedProcessRunning)
                throw new InvalidOperationException("llama-server завершился при загрузке модели. Проверьте журнал llama-server-control.log.");
            if (await llama.IsHealthyAsync(cancellationToken) && await IsExpectedRuntimeAsync(modelPath, cancellationToken))
            {
                lock (_sync)
                {
                    _phase = ModelSetupPhase.Ready;
                    _error = null;
                }

                Environment.SetEnvironmentVariable("SMALL_YUKI_MODEL_PATH", modelPath);
                return;
            }

            if (!llamaProcessManager.IsManagedProcessRunning)
                throw new InvalidOperationException("llama-server завершился при загрузке модели. Проверьте совместимость runtime и журнал llama-server-control.log.");
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }

        throw new InvalidOperationException("llama-server did not become ready after the model download finished.");
    }

    private ModelSetupStatus BuildStatusUnsafe(bool llamaReady)
    {
        var phase = _phase;
        if (!_switching && phase is ModelSetupPhase.StartingServer && llamaReady)
        {
            phase = ModelSetupPhase.Ready;
        }

        var fileName = _manifest?.FileName ?? "model";
        var percent = _totalBytes is > 0
            ? (int?)Math.Clamp(_bytesReceived * 100 / _totalBytes.Value, 0, 100)
            : null;
        var autoDownload = ModelPathResolver.ShouldAutoDownloadModel() && !ModelPathResolver.IsModelPathExplicit();
        var message = phase switch
        {
            ModelSetupPhase.Ready => "Модель готова. Можно начинать общение.",
            ModelSetupPhase.Downloading => "Скачиваю локальную модель. После завершения загрузки и запуска llama-server можно будет начать общение.",
            ModelSetupPhase.Verifying => "Проверяю контрольную сумму модели…",
            ModelSetupPhase.StartingServer => "Запускаю llama-server… После готовности можно будет начать общение.",
            ModelSetupPhase.MissingServer => "Модель на месте, но llama-server не найден. Установите llama-server в каталог runtime или укажите SMALL_YUKI_LLAMA_SERVER_BIN.",
            ModelSetupPhase.Failed => _error ?? "Не удалось подготовить локальную модель.",
            _ when autoDownload => "Подготавливаю первую загрузку модели…",
            _ => "Локальная модель не найдена. Укажите SMALL_YUKI_MODEL_PATH или дождитесь автоматической загрузки."
        };

        return new ModelSetupStatus(
            phase.ToString(),
            message,
            CanChat: llamaReady && !_switching,
            LlamaServerReachable: llamaReady,
            AutoDownloadEnabled: autoDownload,
            fileName,
            _bytesReceived,
            _totalBytes,
            percent,
            _modelPath,
            _error);
    }
}

public sealed class ModelSetupHostedService(ModelSetupService setup, LocalLlamaProcessManager llamaProcessManager) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        setup.StartBackgroundSetupIfNeeded();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await setup.StopAsync(cancellationToken);
        await llamaProcessManager.DisposeAsync();
    }
}
