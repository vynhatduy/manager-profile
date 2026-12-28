using System.Text.Json.Serialization;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Api.Models;

public sealed record ApiErrorResponse(
    string Error,
    string Message,
    IReadOnlyList<string>? Details = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ErrorCode = null);

public sealed record HealthResponse(
    string Status,
    string Version,
    int ActiveSessions,
    string ListeningUrl,
    DateTimeOffset Timestamp);

public sealed record ProfileResponse(
    Guid Id,
    string Name,
    Guid? GroupId,
    Guid? ProxyId,
    Guid? BrowserCoreId,
    BrowserEngineType BrowserEngine,
    string UserDataDir,
    string FingerprintSeed,
    string FingerprintJson,
    ResourceLimitConfig ResourceLimits,
    IReadOnlyList<Guid> ExtensionIds,
    IReadOnlyList<Guid> TagIds,
    string? StartupUrl,
    IReadOnlyList<string> StartupUrls,
    string? Notes,
    ProfileStatus Status,
    DateTimeOffset? LastStartedAt,
    DateTimeOffset? LastStoppedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAtUtc = null,
    string NetworkMode = "direct",
    Guid? VpnProfileId = null);

public sealed record EmptyTrashResponse(
    int DeletedCount,
    int DeletedStorageCount);

public sealed class CleanCacheRequest
{
    public IReadOnlyList<Guid>? ProfileIds { get; set; }
}

public sealed record CleanCacheResponse(
    int CleanedProfilesCount,
    int SkippedRunningCount,
    int DeletedFilesCount,
    long FreedBytes);

public sealed class CreateProfileRequest
{
    public string? Name { get; set; }
    public Guid? GroupId { get; set; }
    public string? NetworkMode { get; set; }
    public Guid? ProxyId { get; set; }
    public Guid? VpnProfileId { get; set; }
    public Guid? BrowserCoreId { get; set; }
    public BrowserEngineType? BrowserEngine { get; set; }
    public string? FingerprintSeed { get; set; }
    public string? FingerprintJson { get; set; }
    public ResourceLimitConfig? ResourceLimits { get; set; }
    public FingerprintOs? TargetOs { get; set; }
    public string? Timezone { get; set; }
    public string? Locale { get; set; }
    public IReadOnlyList<Guid>? ExtensionIds { get; set; }
    public IReadOnlyList<Guid>? TagIds { get; set; }
    public string? StartupUrl { get; set; }
    public IReadOnlyList<string>? StartupUrls { get; set; }
    public string? Notes { get; set; }
}

public sealed class UpdateProfileRequest
{
    public string? Name { get; set; }
    public Guid? GroupId { get; set; }
    public string? NetworkMode { get; set; }
    public Guid? ProxyId { get; set; }
    public Guid? VpnProfileId { get; set; }
    public Guid? BrowserCoreId { get; set; }
    public BrowserEngineType? BrowserEngine { get; set; }
    public string? FingerprintSeed { get; set; }
    public string? FingerprintJson { get; set; }
    public ResourceLimitConfig? ResourceLimits { get; set; }
    public IReadOnlyList<Guid>? ExtensionIds { get; set; }
    public IReadOnlyList<Guid>? TagIds { get; set; }
    public string? StartupUrl { get; set; }
    public IReadOnlyList<string>? StartupUrls { get; set; }
    public string? Notes { get; set; }
}

public sealed class StartProfileRequest
{
    public bool? Headless { get; set; }
    public string? StartUrl { get; set; }
    public IReadOnlyList<string>? StartupUrls { get; set; }
    public bool? DisableBraveShieldsAndRewards { get; set; }
    public string? TimezoneOverride { get; set; }
    public string? LocaleOverride { get; set; }
    public WindowBounds? WindowBounds { get; set; }
    public IReadOnlyList<string>? ExtraArguments { get; set; }
    public bool? BypassKillSwitch { get; set; }
    public bool? AutoRotateBeforeLaunch { get; set; }
}

public sealed record RotateProxyResponse(
    Guid ProfileId,
    Guid ProxyId,
    bool Success,
    string? NewIp,
    string? CountryCode,
    string? Timezone,
    string? Locale,
    int? LatencyMs,
    DateTimeOffset RotatedAtUtc,
    string Message);

public sealed record StartProfileResponse(
    Guid ProfileId,
    int Pid,
    int RemoteDebuggingPort,
    string WsEndpoint,
    int? ProxyLocalPort,
    ProfileStatus Status,
    string NetworkMode = "direct",
    int? VpnLocalPort = null);

public sealed record StopProfileResponse(
    Guid ProfileId,
    bool Stopped,
    ProfileStatus Status);

public sealed record ProfileStatusResponse(
    Guid ProfileId,
    ProfileStatus Status,
    int? Pid,
    long RamBytes,
    int ProcessCount,
    int? RemoteDebuggingPort,
    string? WsEndpoint,
    int? ProxyLocalPort,
    DateTimeOffset? StartedAt,
    DateTimeOffset? LastStoppedAt,
    bool OverMemoryLimit = false,
    string NetworkMode = "direct",
    int? VpnLocalPort = null);
