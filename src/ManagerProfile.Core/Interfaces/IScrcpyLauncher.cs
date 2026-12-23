using ManagerProfile.Core.Entities;

namespace ManagerProfile.Core.Interfaces;

public sealed record ScrcpyAvailabilityResult(
    bool IsAvailable,
    string? AdbPath,
    string? ScrcpyPath,
    string? ScrcpyVersion,
    string InstallHint);

public sealed record ScrcpyLaunchOptions(
    int MaxFps = 60,
    string Bitrate = "4M",
    string? AdbBinary = null,
    string? ScrcpyBinary = null);

public sealed record ScrcpySession(
    Guid PhoneId,
    string Endpoint,
    int? ProcessId,
    DateTimeOffset StartedAtUtc);

public interface IScrcpyLauncher
{
    Task<ScrcpyAvailabilityResult> CheckAvailabilityAsync(
        string? adbBinary = null,
        string? scrcpyBinary = null,
        CancellationToken cancellationToken = default);

    Task<ScrcpySession> OpenAsync(
        PhoneProfile profile,
        string adbEndpoint,
        ScrcpyLaunchOptions? options = null,
        CancellationToken cancellationToken = default);

    bool IsRunning(Guid phoneId);

    Task CloseAsync(Guid phoneId, CancellationToken cancellationToken = default);

    Task CloseAllAsync(CancellationToken cancellationToken = default);
}
