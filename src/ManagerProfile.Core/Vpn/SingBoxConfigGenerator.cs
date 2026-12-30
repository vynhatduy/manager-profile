using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Vpn;

/// <summary>
/// Generates minimal, isolated userspace <c>sing-box</c> configurations pinned to schema version
/// <see cref="VpnSafetySettings.PinnedSingBoxVersion"/> (<c>1.11.15</c>).
/// Never creates system TUN interfaces and never requires root/admin privileges.
/// </summary>
public sealed class SingBoxConfigGenerator : ISingBoxConfigGenerator
{
    public const string MixedInboundTag = "mixed-in";
    public const string VpnOutboundTag = "vpn-out";
    public const string DirectOutboundTag = "direct";
    public const string DirectDnsTag = "direct-dns";
    public const string VpnDnsTag = "vpn-dns";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    private readonly IVpnConfigParser _parser;

    public SingBoxConfigGenerator(IVpnConfigParser? parser = null)
    {
        _parser = parser ?? VpnConfigParser.Instance;
    }

    public string PinnedVersion => VpnSafetySettings.PinnedSingBoxVersion;

    public string GenerateJson(VpnProfile vpnProfile, int localPort) =>
        GenerateJson(vpnProfile, localPort, "127.0.0.1");

    public string GenerateJson(VpnProfile vpnProfile, int localPort, string listenAddress)
    {
        ArgumentNullException.ThrowIfNull(vpnProfile);
        var parsed = _parser.ParseSingle(vpnProfile.RawConfigOrUri, vpnProfile.Name);
        if (!parsed.Success || parsed.Config is null)
        {
            throw new InvalidOperationException(
                $"Không thể sinh cấu hình sing-box cho VPN '{vpnProfile.Name}': {parsed.ErrorMessage}");
        }

        return GenerateJson(parsed.Config, localPort, listenAddress);
    }

    public string GenerateJson(ParsedVpnConfig config, int localPort) =>
        GenerateJson(config, localPort, "127.0.0.1");

    public string GenerateJson(ParsedVpnConfig config, int localPort, string listenAddress)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (localPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(localPort), localPort, "Local port must be between 1 and 65535.");
        }

        var normalizedListen = string.IsNullOrWhiteSpace(listenAddress) ? "127.0.0.1" : listenAddress.Trim();
        if (!IPAddress.TryParse(normalizedListen, out _))
        {
            throw new ArgumentException($"Invalid listenAddress IP: '{listenAddress}'.", nameof(listenAddress));
        }

        var root = new JsonObject
        {
            ["log"] = new JsonObject
            {
                ["level"] = "warn",
            },
            ["inbounds"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "mixed",
                    ["tag"] = MixedInboundTag,
                    ["listen"] = normalizedListen,
                    ["listen_port"] = localPort,
                },
            },
        };

        var outbounds = new JsonArray();
        WireGuardVpnConfig? wireGuard = null;
        switch (config.Protocol)
        {
            case VpnProtocolType.WireGuard:
                wireGuard = config.WireGuard
                    ?? throw new InvalidOperationException("Thiếu dữ liệu WireGuardVpnConfig.");
                // sing-box v1.11.x official non-deprecated userspace schema uses top-level "endpoints".
                root["endpoints"] = new JsonArray { BuildWireGuardEndpoint(wireGuard) };
                break;

            case VpnProtocolType.Vless:
                outbounds.Add(BuildVlessOutbound(config.Vless
                    ?? throw new InvalidOperationException("Thiếu dữ liệu VlessVpnConfig.")));
                break;

            case VpnProtocolType.Vmess:
                outbounds.Add(BuildVmessOutbound(config.Vmess
                    ?? throw new InvalidOperationException("Thiếu dữ liệu VmessVpnConfig.")));
                break;

            case VpnProtocolType.Trojan:
                outbounds.Add(BuildTrojanOutbound(config.Trojan
                    ?? throw new InvalidOperationException("Thiếu dữ liệu TrojanVpnConfig.")));
                break;

            case VpnProtocolType.Shadowsocks:
                outbounds.Add(BuildShadowsocksOutbound(config.Shadowsocks
                    ?? throw new InvalidOperationException("Thiếu dữ liệu ShadowsocksVpnConfig.")));
                break;

            default:
                throw new NotSupportedException($"Giao thức VPN không được hỗ trợ: {config.Protocol}.");
        }

        outbounds.Add(new JsonObject
        {
            ["type"] = "direct",
            ["tag"] = DirectOutboundTag,
        });

        root["dns"] = BuildDnsBlock(wireGuard);
        root["outbounds"] = outbounds;
        root["route"] = new JsonObject
        {
            ["final"] = VpnOutboundTag,
        };

        return root.ToJsonString(SerializerOptions);
    }

    private static JsonObject BuildDnsBlock(WireGuardVpnConfig? wireGuard)
    {
        var servers = new JsonArray
        {
            new JsonObject
            {
                ["tag"] = DirectDnsTag,
                ["address"] = "local",
                ["detour"] = DirectOutboundTag,
            },
        };

        // Always route outbound/server lookups directly to avoid circular DNS deadlocks on sing-box v1.11.15.
        var rules = new JsonArray
        {
            new JsonObject
            {
                ["outbound"] = "any",
                ["server"] = DirectDnsTag,
            },
        };

        if (wireGuard is not null)
        {
            var vpnDnsAddress = wireGuard.DnsServers.Count > 0 && !string.IsNullOrWhiteSpace(wireGuard.DnsServers[0])
                ? wireGuard.DnsServers[0].Trim()
                : "1.1.1.1";

            servers.Add(new JsonObject
            {
                ["tag"] = VpnDnsTag,
                ["address"] = vpnDnsAddress,
                ["detour"] = VpnOutboundTag,
            });

            // Belt-and-suspenders guard in case WireGuard endpoint bootstrap bypasses outbound DNS matching.
            if (!string.IsNullOrWhiteSpace(wireGuard.EndpointHost) &&
                !IPAddress.TryParse(wireGuard.EndpointHost, out _))
            {
                rules.Add(new JsonObject
                {
                    ["domain"] = new JsonArray(wireGuard.EndpointHost),
                    ["server"] = DirectDnsTag,
                });
            }
        }

        return new JsonObject
        {
            ["servers"] = servers,
            ["rules"] = rules,
            ["final"] = wireGuard is not null ? VpnDnsTag : DirectDnsTag,
        };
    }

    private static JsonObject BuildWireGuardEndpoint(WireGuardVpnConfig wg)
    {
        var allowedIps = wg.AllowedIps.Count > 0
            ? wg.AllowedIps.Select(EnsureCidr).ToArray()
            : ["0.0.0.0/0", "::/0"];

        var peer = new JsonObject
        {
            ["address"] = wg.EndpointHost,
            ["port"] = wg.EndpointPort,
            ["public_key"] = wg.PeerPublicKey,
            ["allowed_ips"] = ToStringArray(allowedIps),
        };

        if (!string.IsNullOrWhiteSpace(wg.PresharedKey))
        {
            peer["pre_shared_key"] = wg.PresharedKey;
        }

        if (wg.PersistentKeepalive.HasValue && wg.PersistentKeepalive.Value > 0)
        {
            peer["persistent_keepalive_interval"] = wg.PersistentKeepalive.Value;
        }

        if (wg.Reserved is { Count: 3 })
        {
            peer["reserved"] = new JsonArray(wg.Reserved[0], wg.Reserved[1], wg.Reserved[2]);
        }

        var addresses = wg.Addresses.Select(EnsureCidr).ToArray();
        var endpoint = new JsonObject
        {
            ["type"] = "wireguard",
            ["tag"] = VpnOutboundTag,
            ["system"] = false,
            ["address"] = ToStringArray(addresses),
            ["private_key"] = wg.PrivateKey,
            ["mtu"] = wg.Mtu ?? 1280,
            ["peers"] = new JsonArray { peer },
        };

        if (wg.ListenPort.HasValue && wg.ListenPort.Value > 0)
        {
            endpoint["listen_port"] = wg.ListenPort.Value;
        }

        return endpoint;
    }

    private static string EnsureCidr(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Contains('/', StringComparison.Ordinal))
        {
            return trimmed;
        }

        return IPAddress.TryParse(trimmed, out var ip)
            ? ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"{trimmed}/128" : $"{trimmed}/32"
            : trimmed;
    }

    private static JsonObject BuildVlessOutbound(VlessVpnConfig vless)
    {
        var obj = new JsonObject
        {
            ["type"] = "vless",
            ["tag"] = VpnOutboundTag,
            ["server"] = vless.Server,
            ["server_port"] = vless.ServerPort,
            ["uuid"] = vless.Uuid,
        };

        if (!string.IsNullOrWhiteSpace(vless.Flow))
        {
            obj["flow"] = vless.Flow;
        }

        AttachTlsAndTransport(obj, vless.Tls, vless.Transport);
        return obj;
    }

    private static JsonObject BuildVmessOutbound(VmessVpnConfig vmess)
    {
        var obj = new JsonObject
        {
            ["type"] = "vmess",
            ["tag"] = VpnOutboundTag,
            ["server"] = vmess.Server,
            ["server_port"] = vmess.ServerPort,
            ["uuid"] = vmess.Uuid,
            ["alter_id"] = vmess.AlterId,
            ["security"] = string.IsNullOrWhiteSpace(vmess.Security) ? "auto" : vmess.Security,
        };

        AttachTlsAndTransport(obj, vmess.Tls, vmess.Transport);
        return obj;
    }

    private static JsonObject BuildTrojanOutbound(TrojanVpnConfig trojan)
    {
        var obj = new JsonObject
        {
            ["type"] = "trojan",
            ["tag"] = VpnOutboundTag,
            ["server"] = trojan.Server,
            ["server_port"] = trojan.ServerPort,
            ["password"] = trojan.Password,
        };

        AttachTlsAndTransport(obj, trojan.Tls, trojan.Transport);
        return obj;
    }

    private static JsonObject BuildShadowsocksOutbound(ShadowsocksVpnConfig ss) =>
        new()
        {
            ["type"] = "shadowsocks",
            ["tag"] = VpnOutboundTag,
            ["server"] = ss.Server,
            ["server_port"] = ss.ServerPort,
            ["method"] = ss.Method,
            ["password"] = ss.Password,
        };

    private static void AttachTlsAndTransport(JsonObject outbound, VpnTlsConfig? tls, VpnTransportConfig? transport)
    {
        if (tls is { Enabled: true })
        {
            var tlsObj = new JsonObject
            {
                ["enabled"] = true,
            };

            if (!string.IsNullOrWhiteSpace(tls.ServerName))
            {
                tlsObj["server_name"] = tls.ServerName;
            }

            if (tls.AllowInsecure)
            {
                tlsObj["insecure"] = true;
            }

            if (tls.Alpn is { Count: > 0 })
            {
                tlsObj["alpn"] = ToStringArray(tls.Alpn);
            }

            if (!string.IsNullOrWhiteSpace(tls.Fingerprint))
            {
                tlsObj["utls"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["fingerprint"] = tls.Fingerprint,
                };
            }

            if (!string.IsNullOrWhiteSpace(tls.RealityPublicKey))
            {
                var reality = new JsonObject
                {
                    ["enabled"] = true,
                    ["public_key"] = tls.RealityPublicKey,
                };

                if (!string.IsNullOrWhiteSpace(tls.RealityShortId))
                {
                    reality["short_id"] = tls.RealityShortId;
                }

                tlsObj["reality"] = reality;
            }

            outbound["tls"] = tlsObj;
        }

        if (transport is not null && !string.IsNullOrWhiteSpace(transport.Type))
        {
            var transObj = new JsonObject
            {
                ["type"] = transport.Type,
            };

            switch (transport.Type)
            {
                case "ws":
                    if (!string.IsNullOrWhiteSpace(transport.Path))
                    {
                        transObj["path"] = transport.Path;
                    }

                    if (!string.IsNullOrWhiteSpace(transport.Host))
                    {
                        transObj["headers"] = new JsonObject
                        {
                            ["Host"] = transport.Host,
                        };
                    }
                    break;

                case "grpc":
                    if (!string.IsNullOrWhiteSpace(transport.ServiceName))
                    {
                        transObj["service_name"] = transport.ServiceName;
                    }
                    break;

                case "http":
                case "httpupgrade":
                    if (!string.IsNullOrWhiteSpace(transport.Path))
                    {
                        transObj["path"] = transport.Path;
                    }

                    if (!string.IsNullOrWhiteSpace(transport.Host))
                    {
                        transObj["host"] = transport.Type == "http"
                            ? new JsonArray(transport.Host)
                            : transport.Host;
                    }
                    break;
            }

            outbound["transport"] = transObj;
        }
    }

    private static JsonArray ToStringArray(IReadOnlyList<string> values)
    {
        var arr = new JsonArray();
        foreach (var v in values)
        {
            arr.Add(v);
        }

        return arr;
    }
}
