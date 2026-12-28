using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Entities;

public sealed class ProxyServer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string? Name { get; set; }
    public ProxyType ProxyType { get; set; } = ProxyType.Http;
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? CountryCode { get; set; }
    public string? Timezone { get; set; }
    public string? Locale { get; set; }
    public string? LastIp { get; set; }
    public int? LatencyMs { get; set; }
    public ProxyStatus Status { get; set; } = ProxyStatus.Unknown;
    public DateTimeOffset? LastCheckedAt { get; set; }
    public string? RotateIpUrl { get; set; }
    public DateTimeOffset? LastRotatedAtUtc { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
