using ManagerProfile.Core.Enums;

namespace ManagerProfile.Api.Models;

/// <summary>
/// Safe metadata-only representation of a VPN profile returned by REST APIs.
/// Intentionally omits <c>RawConfigOrUri</c> so private keys, UUIDs, and passwords are never leaked.
/// </summary>
public sealed record VpnProfileResponse(
    Guid Id,
    string Name,
    VpnProtocolType Protocol,
    string ServerAddress,
    int ServerPort,
    string? CountryCode,
    string? Timezone,
    string? Locale,
    string? LastCheckedIp,
    int? LatencyMs,
    VpnStatus Status,
    string? Notes,
    int UsageCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed class CreateVpnRequest
{
    public string? Name { get; set; }
    public string? RawConfigOrUri { get; set; }
    public string? Notes { get; set; }
}

public sealed class UpdateVpnRequest
{
    public string? Name { get; set; }
    public string? RawConfigOrUri { get; set; }
    public string? Notes { get; set; }
}

public sealed class ImportVpnsRequest
{
    public string? Content { get; set; }
    public string? RawConfigOrUri { get; set; }
    public string? FallbackName { get; set; }
    public string? Notes { get; set; }
}

public sealed record VpnImportErrorDto(
    int LineNumber,
    string RawLine,
    string Reason);

public sealed record ImportVpnsResponse(
    IReadOnlyList<VpnProfileResponse> Imported,
    IReadOnlyList<VpnImportErrorDto> Errors);

public sealed record CheckVpnResponse(
    VpnProfileResponse Vpn,
    bool IsOnline,
    int? LatencyMs,
    string? ExitIp,
    string? CountryCode,
    string? Timezone,
    string? Locale,
    string? ErrorMessage,
    DateTimeOffset CheckedAt);

public sealed record VpnTemplateResponse(
    string Id,
    string Name,
    VpnProtocolType Protocol,
    string Description,
    string Content);

public sealed class AutoProvisionVpnRequest
{
    public string? Provider { get; set; }
    public string? Name { get; set; }
    public string? LicenseKey { get; set; }
    public bool? CheckLive { get; set; }
}

public sealed class AutoConfigureVpnRequest
{
    public bool? PreferExistingLive { get; set; }
    public bool? RunLiveCheck { get; set; }
}

public sealed record AutoConfigureVpnResponse(
    VpnProfileResponse Vpn,
    bool CreatedNew,
    string SourceSummary,
    bool? IsOnline,
    int? LatencyMs,
    string? ExitIp,
    string? CountryCode);

/// <summary>
/// Safe metadata-only representation of a VPN provider.
/// Intentionally omits <c>SubscriptionUrl</c> and <c>ApiKeyOrToken</c> so tokens are never exposed.
/// </summary>
public sealed record VpnProviderResponse(
    Guid Id,
    string Name,
    VpnProviderType ProviderType,
    bool HasSubscriptionUrl,
    bool HasApiKeyOrToken,
    bool AutoSyncEnabled,
    DateTimeOffset? LastSyncedAtUtc,
    string? LastSyncStatus,
    int SyncedCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed class CreateVpnProviderRequest
{
    public string? Name { get; set; }
    public VpnProviderType? ProviderType { get; set; }
    public string? SubscriptionUrl { get; set; }
    public string? ApiKeyOrToken { get; set; }
    public bool? AutoSyncEnabled { get; set; }
}

public sealed record SyncVpnProviderResponse(
    bool Success,
    Guid ProviderId,
    int AddedCount,
    int UpdatedCount,
    int SkippedErrorCount,
    IReadOnlyList<string> Errors,
    string Summary);
