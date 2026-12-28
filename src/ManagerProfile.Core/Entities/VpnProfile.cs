using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Entities;

public sealed class VpnProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public VpnProtocolType Protocol { get; set; } = VpnProtocolType.WireGuard;
    public string RawConfigOrUri { get; set; } = string.Empty;
    public string ServerAddress { get; set; } = string.Empty;
    public int ServerPort { get; set; }
    public string? CountryCode { get; set; }
    public string? Timezone { get; set; }
    public string? Locale { get; set; }
    public string? LastCheckedIp { get; set; }
    public int? LatencyMs { get; set; }
    public VpnStatus Status { get; set; } = VpnStatus.Unknown;
    public string? Notes { get; set; }
    public Guid? ProviderId { get; set; }
    public string? ExternalId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
