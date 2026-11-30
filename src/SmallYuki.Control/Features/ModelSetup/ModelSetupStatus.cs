namespace SmallYuki.Control.Features.ModelSetup;

public enum ModelSetupPhase
{
    Ready,
    WaitingForDownload,
    Downloading,
    Verifying,
    StartingServer,
    MissingServer,
    Failed
}

public sealed record ModelSetupStatus(
    string Phase,
    string Message,
    bool CanChat,
    bool LlamaServerReachable,
    bool AutoDownloadEnabled,
    string FileName,
    long BytesReceived,
    long? TotalBytes,
    int? PercentComplete,
    string? ModelPath,
    string? Error);
