using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Models;

public sealed record GeolocationOverride(double Latitude, double Longitude, double Accuracy = 100.0);

public sealed record WindowBounds(int X, int Y, int Width, int Height);

public sealed record CdpVersionInfo(
    string Browser,
    string WebSocketDebuggerUrl,
    string? UserAgent = null,
    string? ProtocolVersion = null);

public sealed record CdpEmulationOverrides(
    string? TimezoneId = null,
    string? Locale = null,
    GeolocationOverride? Geolocation = null,
    string? UserAgent = null,
    string? AcceptLanguage = null,
    string? Platform = null,
    FingerprintProfile? FingerprintForMetadata = null);

public sealed class ChromiumArgumentContext
{
    public Guid? ProfileId { get; init; }
    public bool? IsLinuxOverride { get; init; }
    public BrowserEngineType EngineType { get; init; } = BrowserEngineType.Chrome;
    public string? BrowserVersion { get; init; }
    public string UserDataDir { get; init; } = string.Empty;
    public int RemoteDebuggingPort { get; init; }
    public int? LocalProxyPort { get; init; }
    public FingerprintProfile? Fingerprint { get; init; }
    public ResourceLimitConfig? ResourceLimits { get; init; }
    public IReadOnlyList<string> ExtensionPaths { get; init; } = [];
    public WindowBounds? WindowBounds { get; init; }
    public bool Headless { get; init; }
    public bool DisableBraveShieldsAndRewards { get; init; } = true;
    public bool DisableSandbox { get; init; }
    public bool DisableSetuidSandbox { get; init; }
    public bool DisableDevShmUsage { get; init; }
    public string? StartUrl { get; init; }
    public IReadOnlyList<string> StartupUrls { get; init; } = [];
    public IReadOnlyList<string> ExtraArguments { get; init; } = [];
}

public sealed class BrowserLaunchRequest
{
    public required Profile Profile { get; init; }
    public required BrowserCore BrowserCore { get; init; }
    public ProxyServer? Proxy { get; init; }
    public VpnProfile? VpnProfile { get; init; }
    public FingerprintProfile? Fingerprint { get; init; }
    public ResourceLimitConfig? ResourceLimits { get; init; }
    public IReadOnlyList<string> ExtensionPaths { get; init; } = [];
    public string? UserDataDirOverride { get; init; }
    public WindowBounds? WindowBounds { get; init; }
    public bool Headless { get; init; }
    public bool DisableBraveShieldsAndRewards { get; init; } = true;
    public string? TimezoneOverride { get; init; }
    public string? LocaleOverride { get; init; }
    public GeolocationOverride? GeolocationOverride { get; init; }
    public string? StartUrl { get; init; }
    public IReadOnlyList<string> StartupUrls { get; init; } = [];
    public IReadOnlyList<string> ExtraArguments { get; init; } = [];
    public bool? KillSwitchOverride { get; init; }
    public bool BypassKillSwitch { get; init; }
    public bool AutoRotateBeforeLaunch { get; init; }
}

public interface IBrowserProcessHandle : IAsyncDisposable
{
    int ProcessId { get; }
    bool HasExited { get; }
    int? ExitCode => null;
    string? StandardErrorTail => null;
    Task StopAsync(CancellationToken cancellationToken = default);
}

public interface IBrowserLaunchSession : IAsyncDisposable
{
    Guid ProfileId { get; }
    BrowserEngineType EngineType { get; }
    int ProcessId { get; }
    int RemoteDebuggingPort { get; }
    string WebSocketDebuggerUrl { get; }
    int? LocalProxyPort { get; }
    int? VpnLocalPort => null;
    ProfileNetworkMode NetworkMode => ProfileNetworkMode.Direct;
    string UserDataDir { get; }
    DateTimeOffset StartedAt { get; }
    bool IsRunning { get; }
    Task StopAsync(CancellationToken cancellationToken = default);
}
