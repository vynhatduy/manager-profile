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

public sealed class ProxyCheckerOptions
{
    public string GeoIpEndpoint { get; init; } = "https://ipwho.is/";
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);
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
