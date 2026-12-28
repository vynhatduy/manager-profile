using ManagerProfile.Core.Entities;

namespace ManagerProfile.Core.Models;

public sealed record GeoIpInfo(
    string Ip,
    string? CountryCode,
    string? Timezone,
    string? Locale);

public sealed record ProxyCheckResult(
    bool IsOnline,
    int? LatencyMs,
    string? ExitIp,
    string? CountryCode,
    string? Timezone,
    string? Locale,
    string? ErrorMessage,
    DateTimeOffset CheckedAt);

public static class ProxySafetySettings
{
    public const string KillSwitchEnabledSettingKey = "proxy.kill_switch_enabled";
    public static readonly TimeSpan DefaultKillSwitchTimeout = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan DefaultRotateTimeout = TimeSpan.FromSeconds(15);
}

public sealed class ProxyUnreachableException : InvalidOperationException
{
    public ProxyUnreachableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

public sealed record ProxyRotateResult(
    bool Success,
    Guid ProxyId,
    string? RotateResponseMessage,
    ProxyCheckResult? CheckResult,
    string? ErrorMessage,
    DateTimeOffset RotatedAtUtc);

public sealed class ProxyCheckerOptions
{
    public string GeoIpEndpoint { get; init; } = "https://ipwho.is/";
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan RotateTimeout { get; init; } = ProxySafetySettings.DefaultRotateTimeout;
}

public interface IProxyBridgeSession : IAsyncDisposable
{
    Guid SessionId { get; }
    string LocalAddress { get; }
    int LocalPort { get; }
    string LocalProxyUrl { get; }
    ProxyServer UpstreamProxy { get; }
    bool IsRunning { get; }
    int ActiveConnectionCount { get; }
    Task StopAsync(CancellationToken cancellationToken = default);
}
