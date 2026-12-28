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
