using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Entities;

public sealed class PhoneProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public PhoneOsType OsType { get; set; } = PhoneOsType.Android;
    public Guid ProviderId { get; set; } = BuiltInPhoneProviders.SimulatedId;
    public string? RemoteDeviceId { get; set; }
    public Guid? GroupId { get; set; }
    public Guid? ProxyId { get; set; }
    public ProfileNetworkMode NetworkMode { get; set; } = ProfileNetworkMode.Direct;
    public Guid? VpnProfileId { get; set; }
    public bool UseSimulatedSim { get; set; }
    public IReadOnlyList<Guid> Tags { get; set; } = [];
    public string? Notes { get; set; }
    public string DataDirectory { get; set; } = string.Empty;
    public MobileDeviceSpec DeviceSpec { get; set; } = new();
    public PhoneRamOptimizationMode RamMode { get; set; } = PhoneRamOptimizationMode.Balanced;
    public List<PhoneBootstrapAppSelection> BootstrapApps { get; set; } = [];
    public List<PhoneBootstrapInstallRecord> InstalledBootstrapApps { get; set; } = [];
    public PhoneStatus Status { get; set; } = PhoneStatus.Stopped;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastStartedAtUtc { get; set; }
}
