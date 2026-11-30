using System.Text.Json;
using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.ModelSetup;

/// <summary>Serializes explicit model replacements with setup and refuses to terminate unowned runtimes.</summary>
public sealed partial class ModelSetupService
{
    private bool _switching;
    private string? _selectionError;

    /// <summary>Reports installed catalog choices without hashing multi-gigabyte files on every UI refresh.</summary>
    public LocalModelSelection GetSelection()
    {
        lock (_sync)
        {
            var choices = new List<LocalModelChoice>();
            if (_catalog is not null)
            {
                foreach (var model in _catalog.Models)
                {
                    var path = Path.Combine(ModelPathResolver.ResolveHome(), "models", model.FileName);
                    choices.Add(new(LocalModelCatalog.Identity(model), model.DisplayName, model.FileName,
                        LocalModelCatalog.IsInstalled(model, path), model.MemoryHint));
                }
            }
            var busy = _switching || _setupTask is { IsCompleted: false };
            var configured = ModelPathResolver.IsModelPathExplicit() || !UsesManagedEndpoint();
            var externalRuntime = _phase == ModelSetupPhase.Ready && !llamaProcessManager.IsManagedProcessRunning;
            var canSwitch = !busy && !configured && !externalRuntime && _catalog is not null;
            var message = _selectionError ?? (busy ? BuildStatusUnsafe(false).Message : configured
                ? "Выбор модели задан внешней конфигурацией. Переключение в приложении недоступно."
                : externalRuntime ? "Сервер запущен вне этого окна Yuki. Перезапустите приложение для переключения моделей."
                : "Одновременно работает одна модель. Выбор сохраняется после успешного запуска.");
            string? activeId = null;
            if (_catalog is not null && llamaProcessManager.IsManagedProcessRunning)
            {
                foreach (var model in _catalog.Models)
                    if (Path.Combine(ModelPathResolver.ResolveHome(), "models", model.FileName) == llamaProcessManager.ModelPath)
                        activeId = LocalModelCatalog.Identity(model);
            }
            return new(activeId, busy, canSwitch, message, choices);
        }
    }

    /// <summary>Accepts a known installed model only while idle; the background operation owns verification and rollback.</summary>
    public async Task<ModelSelectionResult> SelectAsync(string modelId, CancellationToken cancellationToken)
    {
        ModelManifest? target = null;
        ModelManifest? previous;
        string targetPath;
        IDisposable? maintenance;
        lock (_sync)
        {
            if (_switching || _setupTask is { IsCompleted: false }) return new(false, "Модель уже подготавливается. Дождитесь завершения.");
            if (_catalog is null || ModelPathResolver.IsModelPathExplicit() || !UsesManagedEndpoint())
                return new(false, "Модель управляется внешней конфигурацией.");
            foreach (var model in _catalog.Models) if (LocalModelCatalog.Identity(model) == modelId) target = model;
            if (target is null) return new(false, "Неизвестная модель.");
            targetPath = Path.Combine(ModelPathResolver.ResolveHome(), "models", target.FileName);
            if (!LocalModelCatalog.IsInstalled(target, targetPath)) return new(false, "Файл модели ещё не скачан полностью.");
            if (llamaProcessManager.IsManagedProcessRunning && llamaProcessManager.ModelPath == targetPath)
                return new(true, "Эта модель уже запущена.");
            maintenance = llama.TryBeginMaintenance();
            if (maintenance is null) return new(false, "Дождитесь завершения текущего запроса Yuki.");
            previous = _manifest;
            _switching = true;
            _selectionError = null;
        }
        try
        {
            if (await llama.IsHealthyAsync(cancellationToken))
            {
                if (!llamaProcessManager.IsManagedProcessRunning)
                    return Reject("Сервер модели запущен вне этого окна Yuki. Перезапустите приложение, чтобы переключать модели.");
                if (!await IsRuntimeIdleAsync(cancellationToken)) return Reject("Сервер занят запросом. Повторите переключение после его завершения.");
            }
            lock (_sync)
            {
                _manifest = target;
                _modelPath = targetPath;
                _phase = ModelSetupPhase.Verifying;
                // The request may disconnect after acceptance; application shutdown still cancels the operation.
                _setupTask = Task.Run(() => SwitchModelAsync(target, targetPath, previous, maintenance), CancellationToken.None);
            }
            return new(true, "Проверяю модель перед переключением…");
        }
        catch
        {
            Reject("Переключение не началось. Текущая модель сохранена.");
            throw;
        }

        ModelSelectionResult Reject(string message)
        {
            lock (_sync) { _switching = false; _selectionError = message; }
            maintenance.Dispose();
            return new(false, message);
        }
    }

    /// <summary>Verifies before unloading the current model, then restores it if startup or persistence fails.</summary>
    private async Task SwitchModelAsync(ModelManifest target, string path, ModelManifest? previous, IDisposable maintenance)
    {
        var stopped = false;
        try
        {
            await ModelDownloadService.VerifySha256Async(path, target.Sha256, _lifetime.Token);
            await llamaProcessManager.StopAsync(_lifetime.Token);
            stopped = true;
            lock (_sync) _phase = ModelSetupPhase.StartingServer;
            await TryEnsureLlamaReadyAsync(target, path, _lifetime.Token);
            if (!llamaProcessManager.IsManagedProcessRunning) throw new InvalidOperationException("Не удалось запустить выбранную модель.");
            _catalog!.SaveSelected(target);
        }
        catch (Exception error)
        {
            logger.LogError(error, "Model replacement failed; restoring previous model when possible.");
            lock (_sync) _selectionError = "Не удалось переключить модель. " + error.Message;
            if (!_lifetime.IsCancellationRequested && previous is not null)
            {
                try
                {
                    if (stopped) await llamaProcessManager.StopAsync(_lifetime.Token);
                    var previousPath = ModelPathResolver.ResolveModelPath(previous);
                    lock (_sync) { _manifest = previous; _modelPath = previousPath; }
                    await TryEnsureLlamaReadyAsync(previous, previousPath, _lifetime.Token);
                }
                catch (Exception rollbackError)
                {
                    logger.LogError(rollbackError, "Previous model could not be restored.");
                    lock (_sync) { _phase = ModelSetupPhase.Failed; _error = "Не удалось восстановить прежнюю модель. Перезапустите Yuki."; }
                }
            }
        }
        finally
        {
            maintenance.Dispose();
            lock (_sync) _switching = false;
        }
    }

    /// <summary>Checks live llama slots to avoid interrupting work submitted by a separate MCP/ACP host.</summary>
    private async Task<bool> IsRuntimeIdleAsync(CancellationToken token)
    {
        using var response = await httpClientFactory.CreateClient("llama-server").GetAsync("../slots", token);
        if (!response.IsSuccessStatusCode) return false;
        using var data = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
        if (data.RootElement.ValueKind != JsonValueKind.Array) return false;
        foreach (var slot in data.RootElement.EnumerateArray())
            if (!slot.TryGetProperty("is_processing", out var processing) || processing.ValueKind != JsonValueKind.False) return false;
        return true;
    }

    /// <summary>Confirms that readiness belongs to the exact weights started by this host, rather than another listener.</summary>
    private async Task<bool> IsExpectedRuntimeAsync(string modelPath, CancellationToken token)
    {
        using var response = await httpClientFactory.CreateClient("llama-server").GetAsync("../props", token);
        if (!response.IsSuccessStatusCode) return false;
        using var data = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
        return data.RootElement.TryGetProperty("model_path", out var path) && path.GetString() == modelPath;
    }

    /// <summary>Only the default loopback listener belongs to the process manager.</summary>
    private static bool UsesManagedEndpoint()
    {
        var endpoint = Environment.GetEnvironmentVariable("SMALL_YUKI_LLAMA_BASE_URL");
        return string.IsNullOrWhiteSpace(endpoint) || endpoint.TrimEnd('/') == "http://127.0.0.1:8081/v1";
    }

    /// <summary>Cancels background downloads/startup before the host disposes its owned model process.</summary>
    public async Task StopAsync(CancellationToken token)
    {
        _lifetime.Cancel();
        Task? pending;
        lock (_sync) pending = _setupTask;
        if (pending is not null)
        {
            try { await pending.WaitAsync(token); }
            catch (OperationCanceledException) { }
        }
    }
}
