using System.Diagnostics;
using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.ModelSetup;

/// <summary>Starts a managed llama-server process after the model file is available.</summary>
public sealed class LocalLlamaProcessManager(ILogger<LocalLlamaProcessManager> logger, string? logDirectory = null) : IAsyncDisposable
{
    private Process? _process;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;
    private readonly object _logSync = new();
    public string? ModelPath { get; private set; }

    public bool IsManagedProcessRunning
    {
        get
        {
            try { return _process is { HasExited: false }; }
            catch (InvalidOperationException) { return false; } // A status read may race with completed process disposal.
        }
    }

    /// <summary>Starts the owned process only while active and both paths exist; cancellation applies while waiting for ownership.</summary>
    public async Task<bool> TryStartAsync(string llamaServerPath, string modelPath, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_disposed) return false;
            if (!File.Exists(llamaServerPath))
            {
                return false;
            }

            if (!File.Exists(modelPath))
            {
                return false;
            }

            if (_process is { HasExited: false })
            {
                return ModelPath == modelPath;
            }

            var contextSize = Environment.GetEnvironmentVariable("SMALL_YUKI_CONTEXT_SIZE");
            var maxTokens = Environment.GetEnvironmentVariable("SMALL_YUKI_MAX_RESPONSE_TOKENS") ?? "2048";
            var parallel = Environment.GetEnvironmentVariable("SMALL_YUKI_PARALLEL_REQUESTS") ?? "1";
            var logRoot = logDirectory ?? Path.Combine(ModelPathResolver.ResolveHome(), "logs");
            Directory.CreateDirectory(logRoot);
            var logPath = Path.Combine(logRoot, "llama-server-control.log");
            var startInfo = new ProcessStartInfo
            {
                FileName = llamaServerPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            // Cap the cross-request prompt cache without changing the model context or operator overrides.
            startInfo.Environment.TryAdd("LLAMA_ARG_CACHE_RAM", "512");

            // ArgumentList keeps model paths with spaces and operator values as single arguments on every OS.
            foreach (var argument in new[]
            {
                "-m", modelPath, "--alias", "small-yuki-local", "--host", "127.0.0.1", "--port", "8081",
                "-c", string.IsNullOrWhiteSpace(contextSize) ? "8192" : contextSize,
                "-n", maxTokens, "--parallel", parallel, "--jinja", "--no-webui"
            }) startInfo.ArgumentList.Add(argument);

            _process?.Dispose();
            _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            _process.OutputDataReceived += (_, args) => AppendLogLine(logPath, args.Data);
            _process.ErrorDataReceived += (_, args) => AppendLogLine(logPath, args.Data);
            if (!_process.Start())
            {
                _process = null;
                return false;
            }

            ModelPath = modelPath;
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
            logger.LogInformation("Started managed llama-server from Control.");
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Serializes stdout/stderr writes; unavailable diagnostics must not terminate the Control host.</summary>
    private void AppendLogLine(string logPath, string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_logSync)
        {
            try { File.AppendAllText(logPath, line + Environment.NewLine); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(error, "Could not append the local model diagnostic log.");
            }
        }
    }

    /// <summary>Stops and reaps only the process owned by this Control host before another model can start.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try { await StopOwnedProcessAsync(cancellationToken); }
        finally { _gate.Release(); }
    }

    /// <summary>Runs under the ownership gate; waiting for exit prevents two models overlapping in memory.</summary>
    private async Task StopOwnedProcessAsync(CancellationToken cancellationToken)
    {
        if (_process is null) return;
        if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync(cancellationToken);
        _process.Dispose();
        _process = null;
        ModelPath = null;
    }

    /// <summary>Serializes repeated shutdown with starts and stops only the owned process; later starts are rejected.</summary>
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            await StopOwnedProcessAsync(CancellationToken.None);
        }
        finally
        {
            // Keep the managed gate available to queued starts and repeated hosted-service/DI cleanup.
            _gate.Release();
        }
    }

}
