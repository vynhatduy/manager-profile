using System.Text;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Vpn;

public sealed record VpnConfigTemplate(
    string Id,
    string Name,
    VpnProtocolType Protocol,
    string Description,
    string Content);

/// <summary>
/// Built-in valid configuration templates for all 5 supported VPN protocols.
/// Every template parses cleanly via <see cref="VpnConfigParser"/> and renders valid <c>sing-box</c> JSON.
/// </summary>
public static class VpnConfigTemplates
{
    private const string SamplePrivKey = "cGFzc3dvcmQtc2FtcGxlLXByaXZhdGUta2V5LTAwMDE=";
    private const string SamplePubKey = "cGFzc3dvcmQtc2FtcGxlLXB1YmxpYy1rZXktMDAwMDI=";

    private static readonly string VmessSampleUri =
        "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(
            """{"v":"2","ps":"VMess-WS-TLS-Sample","add":"vmess.example.com","port":"443","id":"11111111-2222-3333-4444-555555555555","aid":"0","scy":"auto","net":"ws","type":"none","host":"vmess.example.com","path":"/vmess-ws","tls":"tls","sni":"vmess.example.com"}"""));

    private static readonly string ShadowsocksSampleUri =
        "ss://" + Convert.ToBase64String(Encoding.UTF8.GetBytes("2022-blake3-aes-128-gcm:replace-with-key"))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=') +
        "@ss.example.com:8388/#Shadowsocks-SIP002-Sample";

    public static IReadOnlyList<VpnConfigTemplate> All { get; } =
    [
        new(
            Id: "wireguard-standard",
            Name: "WireGuard (.conf) mẫu",
            Protocol: VpnProtocolType.WireGuard,
            Description: "Mẫu WireGuard đầy đủ [Interface], [Peer], DNS, MTU và AllowedIPs.",
            Content: $"""
                # Name = WireGuard-Sample
                [Interface]
                PrivateKey = {SamplePrivKey}
                Address = 10.66.66.2/32, fd42:42:42::2/128
                DNS = 1.1.1.1
                MTU = 1420

                [Peer]
                PublicKey = {SamplePubKey}
                Endpoint = vpn.example.com:51820
                AllowedIPs = 0.0.0.0/0, ::/0
                PersistentKeepalive = 25
                """),
        new(
            Id: "vless-reality",
            Name: "VLESS + Reality mẫu",
            Protocol: VpnProtocolType.Vless,
            Description: "VLESS TCP + XTLS Reality kèm uTLS chrome fingerprint và short_id.",
            Content: "vless://11111111-2222-3333-4444-555555555555@vless.example.com:443?security=reality&sni=www.microsoft.com&fp=chrome&pbk=replace-with-server-reality-public-key&sid=1a2b3c4d&type=tcp&flow=xtls-rprx-vision#VLESS-Reality-Sample"),
        new(
            Id: "vless-ws-tls",
            Name: "VLESS + TLS (WebSocket) mẫu",
            Protocol: VpnProtocolType.Vless,
            Description: "VLESS qua WebSocket có TLS (phù hợp CDN / Nginx reverse proxy).",
            Content: "vless://11111111-2222-3333-4444-555555555555@cdn.example.com:443?security=tls&sni=cdn.example.com&fp=chrome&type=ws&path=%2Fvless-ws&host=cdn.example.com#VLESS-WS-TLS-Sample"),
        new(
            Id: "vmess-ws-tls",
            Name: "VMess (WS + TLS) mẫu",
            Protocol: VpnProtocolType.Vmess,
            Description: "Liên kết vmess:// chuẩn V2RayN Base64 JSON với WebSocket + TLS.",
            Content: VmessSampleUri),
        new(
            Id: "trojan-tls",
            Name: "Trojan + TLS mẫu",
            Protocol: VpnProtocolType.Trojan,
            Description: "Trojan bảo mật TLS tiêu chuẩn trên cổng 443.",
            Content: "trojan://replace-with-password@trojan.example.com:443?security=tls&sni=trojan.example.com&type=tcp#Trojan-TLS-Sample"),
        new(
            Id: "shadowsocks-sip002",
            Name: "Shadowsocks (SIP002) mẫu",
            Protocol: VpnProtocolType.Shadowsocks,
            Description: "Shadowsocks-2022 chuẩn SIP002 Base64URL.",
            Content: ShadowsocksSampleUri),
    ];
}
