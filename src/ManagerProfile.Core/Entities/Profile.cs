using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Entities;

public sealed class Profile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public Guid? GroupId { get; set; }
    public ProfileNetworkMode NetworkMode { get; set; } = ProfileNetworkMode.Direct;
    public Guid? ProxyId { get; set; }
    public Guid? VpnProfileId { get; set; }
    public Guid? BrowserCoreId { get; set; }
    public BrowserEngineType BrowserEngine { get; set; } = BrowserEngineType.Chrome;
    public string UserDataDir { get; set; } = string.Empty;
    public string FingerprintSeed { get; set; } = string.Empty;
    public string FingerprintJson { get; set; } = "{}";
    public string ResourceLimitJson { get; set; } = "{}";
    public string ExtensionIdsJson { get; set; } = "[]";
    public string? StartupUrl { get; set; }
    public string StartupUrlsJson { get; set; } = "[]";
    public string? Notes { get; set; }
    public ProfileStatus Status { get; set; } = ProfileStatus.Stopped;
    public DateTimeOffset? LastStartedAt { get; set; }
    public DateTimeOffset? LastStoppedAt { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
