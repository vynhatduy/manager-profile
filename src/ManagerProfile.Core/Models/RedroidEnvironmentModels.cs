namespace ManagerProfile.Core.Models;

public enum RedroidSetupStage
{
    CheckingDocker = 0,
    DownloadingDocker = 1,
    InstallingDocker = 2,
    StartingDockerDaemon = 3,
    ConfiguringEnvironment = 4,
    CheckingImage = 5,
    PullingImage = 6,
    StartingContainer = 7,
    WaitingForBoot = 8,
    Ready = 9,
    Failed = 10,
    Cancelled = 11,
}

public sealed record RedroidSetupProgress(
    RedroidSetupStage Stage,
    double? Percentage,
    long? DownloadedBytes,
    long? TotalBytes,
    string Message,
    string Detail = "",
    double? SpeedBytesPerSecond = null,
    TimeSpan? Elapsed = null);

public sealed record RedroidSetupResult(
    bool Success,
    bool WasCancelled = false,
    bool RequiredEnvironmentSetup = false,
    bool RequiresReloginOrRestart = false,
    string Message = "",
    string? Detail = null);
