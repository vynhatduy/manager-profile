using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Entities;

public sealed class VpnProvider
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public VpnProviderType ProviderType { get; set; } = VpnProviderType.Manual;
    public string? SubscriptionUrl { get; set; }
    public string? ApiKeyOrToken { get; set; }
    public bool AutoSyncEnabled { get; set; }
    public DateTimeOffset? LastSyncedAtUtc { get; set; }
    public string? LastSyncStatus { get; set; }
    public int SyncedCount { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
