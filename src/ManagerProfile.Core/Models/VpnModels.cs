using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Models;

public static class VpnSafetySettings
{
    /// <summary>
    /// Pinned stable sing-box release version matching <c>SingBoxConfigGenerator</c>'s JSON schema.
    /// WireGuard uses the v1.11 <c>endpoints</c> schema (userspace gVisor, <c>system: false</c>).
    /// </summary>
    public const string PinnedSingBoxVersion = "1.11.15";

    public const string SingBoxBinaryPathSettingKey = "vpn.singbox_binary_path";
    public const string SingBoxDownloadUrlSettingKey = "vpn.singbox_download_url";
    public const string SingBoxSha256SettingKey = "vpn.singbox_sha256";
    public const string WarpApiUrlSettingKey = "vpn.warp_api_url";
    public const string DefaultWarpApiUrl = "https://api.cloudflareclient.com/v0a2158/reg";
    public const string MullvadWgApiUrlSettingKey = "vpn.mullvad_wg_api_url";
    public const string DefaultMullvadWgApiUrl = "https://api.mullvad.net/wg/";
    public const string MullvadRelaysUrlSettingKey = "vpn.mullvad_relays_url";
    public const string DefaultMullvadRelaysUrl = "https://api.mullvad.net/public/relays/wireguard/v1/";
    public const string ProtonVpnDownloadPageUrl = "https://account.protonvpn.com/downloads#wireguard-configuration";

    public static readonly TimeSpan DefaultTunnelReadyTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DefaultVpnCheckTimeout = TimeSpan.FromSeconds(12);
    public static readonly TimeSpan DefaultVpnKillSwitchTimeout = TimeSpan.FromSeconds(12);
    public static readonly TimeSpan DefaultProviderSyncTimeout = TimeSpan.FromSeconds(15);
}

public sealed class VpnUnreachableException : InvalidOperationException
{
    public VpnUnreachableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

public sealed class VpnBinaryMissingException : InvalidOperationException
{
    public VpnBinaryMissingException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

public sealed record VpnTlsConfig(
    bool Enabled,
    string? ServerName = null,
    string? Fingerprint = null,
    IReadOnlyList<string>? Alpn = null,
    bool AllowInsecure = false,
    string? RealityPublicKey = null,
    string? RealityShortId = null,
    string? RealitySpiderX = null);

public sealed record VpnTransportConfig(
    string Type,
    string? Path = null,
    string? Host = null,
    string? ServiceName = null,
    string? Authority = null);

public sealed record WireGuardVpnConfig(
    string PrivateKey,
    IReadOnlyList<string> Addresses,
    IReadOnlyList<string> DnsServers,
    int? Mtu,
    string PeerPublicKey,
    string? PresharedKey,
    string EndpointHost,
    int EndpointPort,
    IReadOnlyList<string> AllowedIps,
    int? PersistentKeepalive = null,
    IReadOnlyList<int>? Reserved = null,
    int? ListenPort = null);

public sealed record VlessVpnConfig(
    string Uuid,
    string Server,
    int ServerPort,
    string? Flow = null,
    VpnTlsConfig? Tls = null,
    VpnTransportConfig? Transport = null);

public sealed record VmessVpnConfig(
    string Uuid,
    string Server,
    int ServerPort,
    int AlterId = 0,
    string Security = "auto",
    VpnTlsConfig? Tls = null,
    VpnTransportConfig? Transport = null);

public sealed record TrojanVpnConfig(
    string Password,
    string Server,
    int ServerPort,
    VpnTlsConfig? Tls = null,
    VpnTransportConfig? Transport = null);

public sealed record ShadowsocksVpnConfig(
    string Method,
    string Password,
    string Server,
    int ServerPort);

public sealed record ParsedVpnConfig(
    VpnProtocolType Protocol,
    string Name,
    string ServerAddress,
    int ServerPort,
    string RawConfigOrUri,
    WireGuardVpnConfig? WireGuard = null,
    VlessVpnConfig? Vless = null,
    VmessVpnConfig? Vmess = null,
    TrojanVpnConfig? Trojan = null,
    ShadowsocksVpnConfig? Shadowsocks = null);

public sealed record VpnParseError(int LineNumber, string RawLine, string Reason);

public sealed record VpnParseResult(bool Success, ParsedVpnConfig? Config, string? ErrorMessage);

public sealed record VpnBulkParseResult(
    IReadOnlyList<ParsedVpnConfig> ValidConfigs,
    IReadOnlyList<VpnParseError> Errors);

public sealed record SingBoxPackageDescriptor(
    string Version,
    string RuntimeId,
    string DownloadUrl,
    string? ExpectedSha256,
    CoreArchiveFormat ArchiveFormat,
    string RelativeExecutablePath);

public sealed record VpnBinaryStatus(
    bool IsReady,
    string? BinaryPath,
    string? Source,
    string? Version,
    bool RequiresDownload,
    string Message);

public sealed record VpnBinaryDownloadProgress(
    CoreDownloadStage Stage,
    long BytesReceived,
    long? TotalBytes,
    double? Percent,
    string Message);

public sealed record VpnBinaryInstallResult(
    bool Success,
    string? BinaryPath,
    bool WasCancelled,
    string Message);

public static class VpnNetworkLabelFormatter
{
    public static string FormatProtocolShort(VpnProtocolType protocol) => protocol switch
    {
        VpnProtocolType.WireGuard => "WG",
        VpnProtocolType.Vless => "VLESS",
        VpnProtocolType.Vmess => "VMess",
        VpnProtocolType.Trojan => "Trojan",
        VpnProtocolType.Shadowsocks => "SS",
        _ => protocol.ToString(),
    };

    public static string FormatVpnBadge(ManagerProfile.Core.Entities.VpnProfile vpn) =>
        FormatVpnBadge(vpn.Protocol, vpn.CountryCode);

    public static string FormatVpnBadge(VpnProtocolType protocol, string? countryCode)
    {
        var proto = FormatProtocolShort(protocol);
        return string.IsNullOrWhiteSpace(countryCode)
            ? $"VPN [{proto}]"
            : $"VPN [{proto} - {countryCode.Trim().ToUpperInvariant()}]";
    }

    public static string ResolveProbeAddress(string? listenAddress)
    {
        if (string.IsNullOrWhiteSpace(listenAddress))
        {
            return "127.0.0.1";
        }

        var trimmed = listenAddress.Trim();
        if (trimmed is "0.0.0.0" or "*" or "0:0:0:0:0:0:0:0")
        {
            return "127.0.0.1";
        }

        if (trimmed == "::")
        {
            return "::1";
        }

        return trimmed;
    }
}

public sealed record VpnTunnelSession(
    Guid TunnelId,
    Guid VpnProfileId,
    int LocalPort,
    int ProcessId,
    string TempConfigPath,
    DateTimeOffset StartedAt,
    string ListenAddress = "127.0.0.1")
{
    public string LocalProxyUrl
    {
        get
        {
            var probeHost = VpnNetworkLabelFormatter.ResolveProbeAddress(ListenAddress);
            return probeHost.Contains(':', StringComparison.Ordinal)
                ? $"http://[{probeHost}]:{LocalPort}"
                : $"http://{probeHost}:{LocalPort}";
        }
    }
}

public sealed record VpnCheckResult(
    bool IsOnline,
    int? LatencyMs,
    string? ExitIp,
    string? CountryCode,
    string? Timezone,
    string? Locale,
    string? ErrorMessage,
    DateTimeOffset CheckedAt);

public sealed record VpnProvisionResult(
    bool Success,
    ManagerProfile.Core.Entities.VpnProfile? VpnProfile,
    string? DeviceId,
    string? ErrorMessage);

public sealed record VpnProviderSyncResult(
    bool Success,
    Guid ProviderId,
    int AddedCount,
    int UpdatedCount,
    int SkippedErrorCount,
    IReadOnlyList<string> Errors,
    string Summary);

public sealed record VpnAutoConfigureResult(
    bool Success,
    ManagerProfile.Core.Entities.VpnProfile? VpnProfile,
    bool CreatedNew,
    string SourceSummary,
    VpnCheckResult? CheckResult,
    string? ErrorMessage);
