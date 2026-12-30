using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Api.Models;

public sealed record PhoneProviderResponse(
    Guid Id,
    string Name,
    PhoneProviderType ProviderType,
    PhoneOsSupport SupportedOs,
    string? BaseUrl,
    bool IsBuiltIn,
    bool IsEnabled,
    PhoneProviderCapabilities Capabilities,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record PhoneProfileResponse(
    Guid Id,
    string Name,
    PhoneOsType OsType,
    Guid ProviderId,
    string? RemoteDeviceId,
    Guid? GroupId,
    Guid? ProxyId,
    IReadOnlyList<Guid> TagIds,
    string? Notes,
    string DataDirectory,
    MobileDeviceSpec DeviceSpec,
    PhoneStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? LastStartedAtUtc,
    PhoneRamOptimizationMode RamMode = PhoneRamOptimizationMode.Balanced,
    IReadOnlyList<PhoneBootstrapAppSelection>? BootstrapApps = null,
    IReadOnlyList<PhoneBootstrapInstallRecord>? InstalledBootstrapApps = null,
    string NetworkMode = "direct",
    Guid? VpnProfileId = null,
    bool UseSimulatedSim = false);

public sealed class CreatePhoneApiRequest
{
    public string? Name { get; set; }
    public PhoneOsType OsType { get; set; } = PhoneOsType.Android;
    public Guid? ProviderId { get; set; }
    public string? RemoteDeviceId { get; set; }
    public Guid? GroupId { get; set; }
    public Guid? ProxyId { get; set; }
    public string? NetworkMode { get; set; }
    public Guid? VpnProfileId { get; set; }
    public bool? UseSimulatedSim { get; set; }
    public IReadOnlyList<Guid>? TagIds { get; set; }
    public string? Notes { get; set; }
    public int? Seed { get; set; }
    public string? PreferredBrand { get; set; }
    public string? Timezone { get; set; }
    public string? Locale { get; set; }
    public MobileDeviceSpec? DeviceSpec { get; set; }
    public PhoneRamOptimizationMode? RamMode { get; set; }
    public IReadOnlyList<PhoneBootstrapAppSelection>? BootstrapApps { get; set; }
}

public sealed class UpdatePhoneApiRequest
{
    public string? Name { get; set; }
    public Guid? ProviderId { get; set; }
    public Guid? GroupId { get; set; }
    public Guid? ProxyId { get; set; }
    public string? NetworkMode { get; set; }
    public Guid? VpnProfileId { get; set; }
    public bool? UseSimulatedSim { get; set; }
    public string? RemoteDeviceId { get; set; }
    public IReadOnlyList<Guid>? TagIds { get; set; }
    public string? Notes { get; set; }
    public MobileDeviceSpec? DeviceSpec { get; set; }
    public PhoneRamOptimizationMode? RamMode { get; set; }
    public IReadOnlyList<PhoneBootstrapAppSelection>? BootstrapApps { get; set; }
}

public sealed record PhoneLifecycleResponse(
    Guid PhoneId,
    PhoneProviderType ProviderType,
    PhoneStatus Status,
    string ControlEndpoint,
    int? ProxyLocalPort,
    DateTimeOffset StartedAtUtc);

public sealed record PhoneStopResponse(
    Guid PhoneId,
    bool Stopped,
    PhoneStatus Status);

public sealed record PhoneStatusResponse(
    Guid PhoneId,
    PhoneStatus Status,
    string? ControlEndpoint,
    int? ProxyLocalPort,
    DateTimeOffset? StartedAtUtc,
    PhoneTelemetry? Telemetry);

public sealed class PhoneInstallAppApiRequest
{
    public string? PackageId { get; set; }
    public string? DisplayName { get; set; }
    public string? Version { get; set; }
    public string? SourcePath { get; set; }
}

public sealed class PhoneInputApiRequest
{
    public PhoneInputCommandType CommandType { get; set; }
    public int? X { get; set; }
    public int? Y { get; set; }
    public int? EndX { get; set; }
    public int? EndY { get; set; }
    public int? DurationMs { get; set; }
    public string? Text { get; set; }
    public PhoneKeyEvent? KeyEvent { get; set; }
}

public sealed record PhoneInputAckResponse(
    Guid PhoneId,
    bool Accepted,
    PhoneInputCommandType CommandType);
