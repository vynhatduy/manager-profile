using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Vpn;

/// <summary>
/// Pure .NET 8 BCL parser for WireGuard <c>.conf</c> files and <c>vless://</c>, <c>vmess://</c>,
/// <c>trojan://</c>, <c>ss://</c> (SIP002 &amp; legacy) URIs.
/// </summary>
public sealed class VpnConfigParser : IVpnConfigParser
{
    public static readonly VpnConfigParser Instance = new();

    public VpnParseResult ParseSingle(string rawConfigOrUri, string? fallbackName = null)
    {
        if (string.IsNullOrWhiteSpace(rawConfigOrUri))
        {
            return Fail("Nội dung cấu hình VPN đang trống.");
        }

        var trimmed = StripBom(rawConfigOrUri).Trim();
        if (LooksLikeWireGuardConf(trimmed))
        {
            return ParseWireGuard(trimmed, fallbackName);
        }

        // Prevent multi-line URI pastes from being swallowed into the first URI's #fragment or raw payload.
        if (trimmed.Contains('\n', StringComparison.Ordinal) || trimmed.Contains('\r', StringComparison.Ordinal))
        {
            return Fail("Liên kết VPN đơn lẻ không được chứa nhiều dòng. Hãy tách từng dòng hoặc dùng nhập hàng loạt.");
        }

        if (trimmed.StartsWith("vless://", StringComparison.OrdinalIgnoreCase))
        {
            return ParseVless(trimmed, fallbackName);
        }

        if (trimmed.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase))
        {
            return ParseVmess(trimmed, fallbackName);
        }

        if (trimmed.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase))
        {
            return ParseTrojan(trimmed, fallbackName);
        }

        if (trimmed.StartsWith("ss://", StringComparison.OrdinalIgnoreCase))
        {
            return ParseShadowsocks(trimmed, fallbackName);
        }

        return Fail("Định dạng cấu hình VPN không được hỗ trợ. Chỉ chấp nhận WireGuard (.conf), vless://, vmess://, trojan:// hoặc ss://.");
    }

    public VpnBulkParseResult ParseBulk(string input, string? fallbackName = null)
    {
        var valid = new List<ParsedVpnConfig>();
        var errors = new List<VpnParseError>();

        if (string.IsNullOrWhiteSpace(input))
        {
            return new VpnBulkParseResult(valid, errors);
        }

        var lines = StripBom(input).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var i = 0;
        while (i < lines.Length)
        {
            var rawLine = lines[i];
            var trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed) || IsCommentOnlyLine(trimmed))
            {
                i++;
                continue;
            }

            if (IsWireGuardSectionHeader(trimmed, out _))
            {
                var startLine = i + 1;
                var block = new List<string>();
                while (i < lines.Length)
                {
                    var candidate = lines[i].Trim();
                    if (block.Count > 0 &&
                        !IsCommentOnlyLine(candidate) &&
                        candidate.Contains("://", StringComparison.Ordinal))
                    {
                        break;
                    }

                    // Support pasting multiple WireGuard configs back-to-back separated by a second [Interface].
                    if (block.Count > 0 &&
                        string.Equals(candidate, "[Interface]", StringComparison.OrdinalIgnoreCase) &&
                        block.Any(l => string.Equals(l.Trim(), "[Peer]", StringComparison.OrdinalIgnoreCase)))
                    {
                        break;
                    }

                    block.Add(lines[i]);
                    i++;
                }

                var blockText = string.Join('\n', block).Trim();
                var parsed = ParseWireGuard(blockText, fallbackName);
                if (parsed.Success && parsed.Config is not null)
                {
                    valid.Add(parsed.Config);
                }
                else
                {
                    errors.Add(new VpnParseError(startLine, "[Interface] ...", parsed.ErrorMessage ?? "Cấu hình WireGuard không hợp lệ."));
                }

                continue;
            }

            var lineResult = ParseSingle(trimmed, fallbackName);
            if (lineResult.Success && lineResult.Config is not null)
            {
                valid.Add(lineResult.Config);
            }
            else
            {
                var snippet = trimmed.Length > 60 ? trimmed[..60] + "..." : trimmed;
                errors.Add(new VpnParseError(i + 1, snippet, lineResult.ErrorMessage ?? "Dòng cấu hình VPN không hợp lệ."));
            }

            i++;
        }

        return new VpnBulkParseResult(valid, errors);
    }

    public static VpnProfile ToVpnProfile(ParsedVpnConfig parsed, string? nameOverride = null, string? notes = null)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        var finalName = string.IsNullOrWhiteSpace(nameOverride) ? parsed.Name : nameOverride.Trim();
        return new VpnProfile
        {
            Name = finalName,
            Protocol = parsed.Protocol,
            RawConfigOrUri = parsed.RawConfigOrUri,
            ServerAddress = parsed.ServerAddress,
            ServerPort = parsed.ServerPort,
            Status = VpnStatus.Unknown,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
        };
    }

    private static VpnParseResult ParseWireGuard(string rawConf, string? fallbackName)
    {
        var interfaceMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var peerMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? currentSection = null;
        string? commentName = null;
        var hasInterface = false;
        var hasPeer = false;

        foreach (var rawLine in rawConf.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            if (IsCommentOnlyLine(line))
            {
                if (commentName is null)
                {
                    var body = line.TrimStart('#', ';', ' ');
                    if (body.StartsWith("Name", StringComparison.OrdinalIgnoreCase))
                    {
                        var sep = body.IndexOfAny(['=', ':']);
                        if (sep > 0)
                        {
                            var candidate = body[(sep + 1)..].Trim();
                            if (!string.IsNullOrWhiteSpace(candidate))
                            {
                                commentName = candidate;
                            }
                        }
                    }
                }

                continue;
            }

            var uncommented = StripInlineComment(line).Trim();
            if (string.IsNullOrEmpty(uncommented))
            {
                continue;
            }

            if (IsWireGuardSectionHeader(uncommented, out var sectionName))
            {
                currentSection = sectionName;
                if (string.Equals(sectionName, "Interface", StringComparison.OrdinalIgnoreCase))
                {
                    hasInterface = true;
                }
                else if (string.Equals(sectionName, "Peer", StringComparison.OrdinalIgnoreCase))
                {
                    hasPeer = true;
                }

                continue;
            }

            var eqIdx = uncommented.IndexOf('=');
            if (eqIdx <= 0)
            {
                return Fail($"Dòng cấu hình WireGuard không hợp lệ: '{uncommented}'.");
            }

            var key = uncommented[..eqIdx].Trim();
            var value = uncommented[(eqIdx + 1)..].Trim();

            if (string.Equals(currentSection, "Interface", StringComparison.OrdinalIgnoreCase))
            {
                interfaceMap[key] = value;
            }
            else if (string.Equals(currentSection, "Peer", StringComparison.OrdinalIgnoreCase))
            {
                peerMap[key] = value;
            }
        }

        if (!hasInterface)
        {
            return Fail("Cấu hình WireGuard thiếu mục [Interface].");
        }

        if (!hasPeer)
        {
            return Fail("Cấu hình WireGuard thiếu mục [Peer].");
        }

        if (!interfaceMap.TryGetValue("PrivateKey", out var privateKey) || !IsValidWireGuardKey(privateKey))
        {
            return Fail("WireGuard thiếu hoặc sai định dạng PrivateKey (cần khóa Base64 32 byte).");
        }

        if (!interfaceMap.TryGetValue("Address", out var rawAddress) || string.IsNullOrWhiteSpace(rawAddress))
        {
            return Fail("WireGuard thiếu trường Address trong mục [Interface].");
        }

        var addresses = SplitCommaList(rawAddress);
        if (addresses.Count == 0 || addresses.Any(a => !IsValidIpOrCidr(a)))
        {
            return Fail("WireGuard có trường Address không hợp lệ (cần IPv4/IPv6 CIDR).");
        }

        var dnsServers = interfaceMap.TryGetValue("DNS", out var rawDns)
            ? SplitCommaList(rawDns).Where(d => IPAddress.TryParse(d, out _)).ToArray()
            : [];

        int? mtu = null;
        if (interfaceMap.TryGetValue("MTU", out var rawMtu) && !string.IsNullOrWhiteSpace(rawMtu))
        {
            if (!int.TryParse(rawMtu, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMtu) ||
                parsedMtu < 576 || parsedMtu > 9000)
            {
                return Fail($"WireGuard MTU không hợp lệ: '{rawMtu}' (chấp nhận 576–9000).");
            }

            mtu = parsedMtu;
        }

        int? listenPort = null;
        if (interfaceMap.TryGetValue("ListenPort", out var rawListenPort) && !string.IsNullOrWhiteSpace(rawListenPort))
        {
            if (!int.TryParse(rawListenPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedListenPort) ||
                parsedListenPort < 0 || parsedListenPort > 65535)
            {
                return Fail($"WireGuard ListenPort không hợp lệ: '{rawListenPort}'.");
            }

            listenPort = parsedListenPort;
        }

        if (!peerMap.TryGetValue("PublicKey", out var publicKey) || !IsValidWireGuardKey(publicKey))
        {
            return Fail("WireGuard thiếu hoặc sai định dạng PublicKey trong mục [Peer] (cần khóa Base64 32 byte).");
        }

        string? presharedKey = null;
        if (peerMap.TryGetValue("PresharedKey", out var rawPsk) && !string.IsNullOrWhiteSpace(rawPsk))
        {
            if (!IsValidWireGuardKey(rawPsk))
            {
                return Fail("WireGuard PresharedKey không đúng định dạng khóa Base64 32 byte.");
            }

            presharedKey = rawPsk.Trim();
        }

        if (!peerMap.TryGetValue("Endpoint", out var rawEndpoint) ||
            !TryParseHostPort(rawEndpoint, out var endpointHost, out var endpointPort))
        {
            return Fail("WireGuard thiếu hoặc sai định dạng Endpoint trong mục [Peer] (VD: host:51820 hoặc [::1]:51820).");
        }

        var allowedIps = peerMap.TryGetValue("AllowedIPs", out var rawAllowed) && !string.IsNullOrWhiteSpace(rawAllowed)
            ? SplitCommaList(rawAllowed)
            : ["0.0.0.0/0", "::/0"];

        if (allowedIps.Count == 0 || allowedIps.Any(a => !IsValidIpOrCidr(a)))
        {
            return Fail("WireGuard có trường AllowedIPs không hợp lệ.");
        }

        int? persistentKeepalive = null;
        if (peerMap.TryGetValue("PersistentKeepalive", out var rawKeepalive) && !string.IsNullOrWhiteSpace(rawKeepalive))
        {
            if (!int.TryParse(rawKeepalive, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedKeepalive) ||
                parsedKeepalive < 0 || parsedKeepalive > 65535)
            {
                return Fail($"WireGuard PersistentKeepalive không hợp lệ: '{rawKeepalive}'.");
            }

            persistentKeepalive = parsedKeepalive;
        }

        IReadOnlyList<int>? reserved = null;
        var rawReserved = peerMap.TryGetValue("Reserved", out var peerReserved)
            ? peerReserved
            : interfaceMap.TryGetValue("Reserved", out var ifaceReserved)
                ? ifaceReserved
                : null;
        if (!string.IsNullOrWhiteSpace(rawReserved))
        {
            if (!TryParseWireGuardReserved(rawReserved, out var parsedReserved))
            {
                return Fail("WireGuard Reserved không hợp lệ (cần đúng 3 byte dạng '0, 0, 0' hoặc Base64 3 byte).");
            }

            reserved = parsedReserved;
        }

        var name = FirstNonEmpty(fallbackName, commentName, $"WireGuard {endpointHost}:{endpointPort}");
        var wg = new WireGuardVpnConfig(
            PrivateKey: privateKey.Trim(),
            Addresses: addresses,
            DnsServers: dnsServers,
            Mtu: mtu,
            PeerPublicKey: publicKey.Trim(),
            PresharedKey: presharedKey,
            EndpointHost: endpointHost,
            EndpointPort: endpointPort,
            AllowedIps: allowedIps,
            PersistentKeepalive: persistentKeepalive,
            Reserved: reserved,
            ListenPort: listenPort);

        return new VpnParseResult(
            Success: true,
            Config: new ParsedVpnConfig(
                Protocol: VpnProtocolType.WireGuard,
                Name: name,
                ServerAddress: endpointHost,
                ServerPort: endpointPort,
                RawConfigOrUri: rawConf,
                WireGuard: wg),
            ErrorMessage: null);
    }

    private static VpnParseResult ParseVless(string rawUri, string? fallbackName)
    {
        if (!Uri.TryCreate(rawUri, UriKind.Absolute, out var uri))
        {
            return Fail("Liên kết vless:// không đúng cú pháp URI.");
        }

        var uuid = Uri.UnescapeDataString(uri.UserInfo ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(uuid) || !Guid.TryParse(uuid, out _))
        {
            return Fail("Liên kết vless:// thiếu hoặc sai định dạng UUID.");
        }

        var host = NormalizeUriHost(uri.Host);
        if (string.IsNullOrWhiteSpace(host) || uri.Port is < 1 or > 65535)
        {
            return Fail("Liên kết vless:// thiếu host hoặc port không hợp lệ (1–65535).");
        }

        var query = ParseQueryString(uri.Query);
        var security = GetQuery(query, "security")?.ToLowerInvariant() ?? "none";
        var isReality = string.Equals(security, "reality", StringComparison.Ordinal);
        var isTls = isReality || string.Equals(security, "tls", StringComparison.Ordinal);

        var pbk = GetQuery(query, "pbk");
        if (isReality && string.IsNullOrWhiteSpace(pbk))
        {
            return Fail("Liên kết vless:// dùng Reality nhưng thiếu tham số pbk (public key).");
        }

        var sni = FirstNonEmptyNullable(GetQuery(query, "sni"), GetQuery(query, "peer"), IsIpAddress(host) ? null : host);
        var fp = GetQuery(query, "fp");
        if (isReality && string.IsNullOrWhiteSpace(fp))
        {
            fp = "chrome";
        }

        var alpnRaw = GetQuery(query, "alpn");
        var alpn = string.IsNullOrWhiteSpace(alpnRaw) ? null : SplitCommaList(alpnRaw);
        var allowInsecure = ParseBoolParam(GetQuery(query, "allowInsecure") ?? GetQuery(query, "insecure"));

        var tls = isTls
            ? new VpnTlsConfig(
                Enabled: true,
                ServerName: sni,
                Fingerprint: fp,
                Alpn: alpn,
                AllowInsecure: allowInsecure,
                RealityPublicKey: isReality ? pbk : null,
                RealityShortId: isReality ? GetQuery(query, "sid") : null,
                RealitySpiderX: isReality ? GetQuery(query, "spx") : null)
            : null;

        var transport = BuildTransport(
            typeRaw: GetQuery(query, "type"),
            path: GetQuery(query, "path"),
            host: GetQuery(query, "host"),
            serviceName: GetQuery(query, "serviceName"),
            authority: GetQuery(query, "authority"));

        var flow = GetQuery(query, "flow");
        var fragmentName = DecodeFragment(uri.Fragment);
        var name = FirstNonEmpty(fragmentName, fallbackName, $"VLESS {host}:{uri.Port}");

        return new VpnParseResult(
            Success: true,
            Config: new ParsedVpnConfig(
                Protocol: VpnProtocolType.Vless,
                Name: name,
                ServerAddress: host,
                ServerPort: uri.Port,
                RawConfigOrUri: rawUri,
                Vless: new VlessVpnConfig(uuid, host, uri.Port, flow, tls, transport)),
            ErrorMessage: null);
    }

    private static VpnParseResult ParseVmess(string rawUri, string? fallbackName)
    {
        var encoded = rawUri["vmess://".Length..].Trim();
        var hashIdx = encoded.IndexOf('#');
        string? fragmentName = null;
        if (hashIdx >= 0)
        {
            fragmentName = DecodeFragment(encoded[hashIdx..]);
            encoded = encoded[..hashIdx].Trim();
        }

        if (string.IsNullOrWhiteSpace(encoded))
        {
            return Fail("Liên kết vmess:// trống phần payload Base64.");
        }

        string json;
        try
        {
            var bytes = DecodeBase64Flexible(encoded);
            json = Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return Fail("Liên kết vmess:// không giải mã được Base64.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch
        {
            return Fail("Payload JSON của liên kết vmess:// không hợp lệ.");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Fail("Payload JSON của liên kết vmess:// phải là đối tượng.");
            }

            var host = ReadJsonString(root, "add");
            if (string.IsNullOrWhiteSpace(host))
            {
                return Fail("Liên kết vmess:// thiếu trường 'add' (server address).");
            }

            if (!TryReadJsonInt(root, "port", out var port) || port is < 1 or > 65535)
            {
                return Fail("Liên kết vmess:// thiếu hoặc sai trường 'port' (1–65535).");
            }

            var uuid = ReadJsonString(root, "id");
            if (string.IsNullOrWhiteSpace(uuid) || !Guid.TryParse(uuid, out _))
            {
                return Fail("Liên kết vmess:// thiếu hoặc sai định dạng UUID ('id').");
            }

            var alterId = TryReadJsonInt(root, "aid", out var parsedAid) && parsedAid >= 0 ? parsedAid : 0;
            var security = FirstNonEmpty(ReadJsonString(root, "scy"), "auto");
            var net = ReadJsonString(root, "net")?.ToLowerInvariant();
            var wsHost = ReadJsonString(root, "host");
            var path = ReadJsonString(root, "path");
            var serviceName = FirstNonEmptyNullable(ReadJsonString(root, "serviceName"), net == "grpc" ? path : null);
            var tlsRaw = ReadJsonString(root, "tls");
            var isTls = string.Equals(tlsRaw, "tls", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tlsRaw, "true", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tlsRaw, "1", StringComparison.OrdinalIgnoreCase);

            var sni = FirstNonEmptyNullable(ReadJsonString(root, "sni"), wsHost, IsIpAddress(host) ? null : host);
            var fp = ReadJsonString(root, "fp");
            var alpnRaw = ReadJsonString(root, "alpn");
            var alpn = string.IsNullOrWhiteSpace(alpnRaw) ? null : SplitCommaList(alpnRaw);
            var allowInsecure = ParseBoolParam(ReadJsonString(root, "allowInsecure"));

            var tls = isTls
                ? new VpnTlsConfig(
                    Enabled: true,
                    ServerName: sni,
                    Fingerprint: fp,
                    Alpn: alpn,
                    AllowInsecure: allowInsecure)
                : null;

            var transport = BuildTransport(
                typeRaw: net,
                path: net == "grpc" ? null : path,
                host: wsHost,
                serviceName: serviceName,
                authority: ReadJsonString(root, "authority"));

            var ps = ReadJsonString(root, "ps");
            var name = FirstNonEmpty(ps, fragmentName, fallbackName, $"VMess {host}:{port}");

            return new VpnParseResult(
                Success: true,
                Config: new ParsedVpnConfig(
                    Protocol: VpnProtocolType.Vmess,
                    Name: name,
                    ServerAddress: host,
                    ServerPort: port,
                    RawConfigOrUri: rawUri,
                    Vmess: new VmessVpnConfig(uuid, host, port, alterId, security, tls, transport)),
                ErrorMessage: null);
        }
    }

    private static VpnParseResult ParseTrojan(string rawUri, string? fallbackName)
    {
        if (!Uri.TryCreate(rawUri, UriKind.Absolute, out var uri))
        {
            return Fail("Liên kết trojan:// không đúng cú pháp URI.");
        }

        var password = Uri.UnescapeDataString(uri.UserInfo ?? string.Empty);
        if (string.IsNullOrWhiteSpace(password))
        {
            return Fail("Liên kết trojan:// thiếu mật khẩu.");
        }

        var host = NormalizeUriHost(uri.Host);
        if (string.IsNullOrWhiteSpace(host) || uri.Port is < 1 or > 65535)
        {
            return Fail("Liên kết trojan:// thiếu host hoặc port không hợp lệ (1–65535).");
        }

        var query = ParseQueryString(uri.Query);
        var security = GetQuery(query, "security")?.ToLowerInvariant() ?? "tls";
        var isTls = !string.Equals(security, "none", StringComparison.Ordinal);
        var sni = FirstNonEmptyNullable(GetQuery(query, "sni"), GetQuery(query, "peer"), IsIpAddress(host) ? null : host);
        var fp = GetQuery(query, "fp");
        var alpnRaw = GetQuery(query, "alpn");
        var alpn = string.IsNullOrWhiteSpace(alpnRaw) ? null : SplitCommaList(alpnRaw);
        var allowInsecure = ParseBoolParam(GetQuery(query, "allowInsecure") ?? GetQuery(query, "insecure"));

        var tls = isTls
            ? new VpnTlsConfig(
                Enabled: true,
                ServerName: sni,
                Fingerprint: fp,
                Alpn: alpn,
                AllowInsecure: allowInsecure)
            : null;

        var transport = BuildTransport(
            typeRaw: GetQuery(query, "type"),
            path: GetQuery(query, "path"),
            host: GetQuery(query, "host"),
            serviceName: GetQuery(query, "serviceName"),
            authority: GetQuery(query, "authority"));

        var fragmentName = DecodeFragment(uri.Fragment);
        var name = FirstNonEmpty(fragmentName, fallbackName, $"Trojan {host}:{uri.Port}");

        return new VpnParseResult(
            Success: true,
            Config: new ParsedVpnConfig(
                Protocol: VpnProtocolType.Trojan,
                Name: name,
                ServerAddress: host,
                ServerPort: uri.Port,
                RawConfigOrUri: rawUri,
                Trojan: new TrojanVpnConfig(password, host, uri.Port, tls, transport)),
            ErrorMessage: null);
    }

    private static VpnParseResult ParseShadowsocks(string rawUri, string? fallbackName)
    {
        var remainder = rawUri["ss://".Length..].Trim();
        string? fragmentName = null;
        var hashIdx = remainder.IndexOf('#');
        if (hashIdx >= 0)
        {
            fragmentName = DecodeFragment(remainder[hashIdx..]);
            remainder = remainder[..hashIdx];
        }

        // Drop optional SIP002 query params (?plugin=...)
        var queryIdx = remainder.IndexOf('?');
        if (queryIdx >= 0)
        {
            remainder = remainder[..queryIdx];
        }

        remainder = remainder.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(remainder))
        {
            return Fail("Liên kết ss:// không có thông tin máy chủ.");
        }

        string userInfoDecoded;
        string hostPortPart;
        var atIdx = remainder.LastIndexOf('@');
        if (atIdx >= 0)
        {
            // SIP002: base64(method:password)@host:port (or unencoded method:password@host:port)
            var rawUserInfo = remainder[..atIdx];
            hostPortPart = remainder[(atIdx + 1)..];
            if (rawUserInfo.Contains(':', StringComparison.Ordinal))
            {
                userInfoDecoded = Uri.UnescapeDataString(rawUserInfo);
            }
            else
            {
                try
                {
                    userInfoDecoded = Encoding.UTF8.GetString(DecodeBase64Flexible(Uri.UnescapeDataString(rawUserInfo)));
                }
                catch
                {
                    return Fail("Liên kết ss:// (SIP002) không giải mã được method:password Base64.");
                }
            }
        }
        else
        {
            // Legacy: base64(method:password@host:port)
            string legacyDecoded;
            try
            {
                legacyDecoded = Encoding.UTF8.GetString(DecodeBase64Flexible(Uri.UnescapeDataString(remainder)));
            }
            catch
            {
                return Fail("Liên kết ss:// (legacy) không giải mã được Base64.");
            }

            var legacyAtIdx = legacyDecoded.LastIndexOf('@');
            if (legacyAtIdx <= 0 || legacyAtIdx >= legacyDecoded.Length - 1)
            {
                return Fail("Liên kết ss:// (legacy) thiếu ký tự '@' phân tách xác thực và host:port.");
            }

            userInfoDecoded = legacyDecoded[..legacyAtIdx];
            hostPortPart = legacyDecoded[(legacyAtIdx + 1)..];
        }

        var colonIdx = userInfoDecoded.IndexOf(':');
        if (colonIdx <= 0 || colonIdx >= userInfoDecoded.Length - 1)
        {
            return Fail("Liên kết ss:// thiếu method hoặc password.");
        }

        var method = userInfoDecoded[..colonIdx].Trim();
        var password = userInfoDecoded[(colonIdx + 1)..];
        if (string.IsNullOrWhiteSpace(method) || string.IsNullOrWhiteSpace(password))
        {
            return Fail("Liên kết ss:// thiếu method hoặc password.");
        }

        if (!TryParseHostPort(hostPortPart, out var host, out var port))
        {
            return Fail("Liên kết ss:// thiếu hoặc sai định dạng host:port.");
        }

        var name = FirstNonEmpty(fragmentName, fallbackName, $"SS {host}:{port}");

        return new VpnParseResult(
            Success: true,
            Config: new ParsedVpnConfig(
                Protocol: VpnProtocolType.Shadowsocks,
                Name: name,
                ServerAddress: host,
                ServerPort: port,
                RawConfigOrUri: rawUri,
                Shadowsocks: new ShadowsocksVpnConfig(method, password, host, port)),
            ErrorMessage: null);
    }

    private static VpnTransportConfig? BuildTransport(
        string? typeRaw,
        string? path,
        string? host,
        string? serviceName,
        string? authority)
    {
        var type = typeRaw?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(type) || type is "tcp" or "raw" or "none")
        {
            return null;
        }

        if (type == "h2")
        {
            type = "http";
        }

        if (type is not ("ws" or "grpc" or "http" or "httpupgrade"))
        {
            return null;
        }

        return new VpnTransportConfig(
            Type: type,
            Path: string.IsNullOrWhiteSpace(path) ? null : path.Trim(),
            Host: string.IsNullOrWhiteSpace(host) ? null : host.Trim(),
            ServiceName: string.IsNullOrWhiteSpace(serviceName) ? null : serviceName.Trim(),
            Authority: string.IsNullOrWhiteSpace(authority) ? null : authority.Trim());
    }

    public static bool TryParseHostPort(string raw, out string host, out int port)
    {
        host = string.Empty;
        port = 0;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('['))
        {
            var closeBracket = trimmed.IndexOf(']');
            if (closeBracket <= 1 || closeBracket + 2 >= trimmed.Length || trimmed[closeBracket + 1] != ':')
            {
                return false;
            }

            host = trimmed[1..closeBracket].Trim();
            var portSpan = trimmed.AsSpan(closeBracket + 2);
            return !string.IsNullOrWhiteSpace(host)
                   && int.TryParse(portSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out port)
                   && port is >= 1 and <= 65535;
        }

        var lastColon = trimmed.LastIndexOf(':');
        if (lastColon <= 0 || lastColon >= trimmed.Length - 1)
        {
            return false;
        }

        // Unbracketed IPv6 without port has multiple colons; reject ambiguous endpoint.
        if (trimmed.IndexOf(':') != lastColon)
        {
            return false;
        }

        host = trimmed[..lastColon].Trim();
        var portPart = trimmed.AsSpan(lastColon + 1);
        return !string.IsNullOrWhiteSpace(host)
               && int.TryParse(portPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out port)
               && port is >= 1 and <= 65535;
    }

    private static bool TryParseWireGuardReserved(string raw, out IReadOnlyList<int> result)
    {
        result = [];
        var trimmed = raw.Trim().TrimStart('[').TrimEnd(']').Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        if (trimmed.Contains(',', StringComparison.Ordinal))
        {
            var parts = SplitCommaList(trimmed);
            if (parts.Count != 3)
            {
                return false;
            }

            var bytes = new int[3];
            for (var i = 0; i < 3; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) || b is < 0 or > 255)
                {
                    return false;
                }

                bytes[i] = b;
            }

            result = bytes;
            return true;
        }

        try
        {
            var decoded = DecodeBase64Flexible(trimmed);
            if (decoded.Length != 3)
            {
                return false;
            }

            result = [decoded[0], decoded[1], decoded[2]];
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsValidWireGuardKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        try
        {
            var bytes = Convert.FromBase64String(key.Trim());
            return bytes.Length == 32;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsValidIpOrCidr(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var slashIdx = value.IndexOf('/');
        if (slashIdx < 0)
        {
            return IPAddress.TryParse(value, out _);
        }

        var ipPart = value[..slashIdx];
        var prefixPart = value[(slashIdx + 1)..];
        if (!IPAddress.TryParse(ipPart, out var ip) ||
            !int.TryParse(prefixPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var prefix))
        {
            return false;
        }

        var maxPrefix = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 128 : 32;
        return prefix >= 0 && prefix <= maxPrefix;
    }

    private static bool IsIpAddress(string host) =>
        IPAddress.TryParse(host, out _);

    private static string NormalizeUriHost(string host) =>
        host.Trim().TrimStart('[').TrimEnd(']');

    private static bool LooksLikeWireGuardConf(string text) =>
        text.Contains("[Interface]", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("[Peer]", StringComparison.OrdinalIgnoreCase);

    private static bool IsWireGuardSectionHeader(string line, out string name)
    {
        name = string.Empty;
        if (line.Length >= 3 && line[0] == '[' && line[^1] == ']')
        {
            name = line[1..^1].Trim();
            return name.Length > 0;
        }

        return false;
    }

    private static bool IsCommentOnlyLine(string trimmed) =>
        trimmed.StartsWith('#') || trimmed.StartsWith(';');

    private static string StripInlineComment(string line)
    {
        var hashIdx = line.IndexOf('#');
        var semiIdx = line.IndexOf(';');
        var cut = -1;
        if (hashIdx >= 0 && semiIdx >= 0) cut = Math.Min(hashIdx, semiIdx);
        else if (hashIdx >= 0) cut = hashIdx;
        else if (semiIdx >= 0) cut = semiIdx;
        return cut >= 0 ? line[..cut] : line;
    }

    private static string StripBom(string text) =>
        text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;

    private static Dictionary<string, string> ParseQueryString(string query)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query))
        {
            return map;
        }

        var trimmed = query.TrimStart('?');
        foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eqIdx = pair.IndexOf('=');
            if (eqIdx <= 0)
            {
                continue;
            }

            var key = Uri.UnescapeDataString(pair[..eqIdx].Replace('+', ' '));
            var value = Uri.UnescapeDataString(pair[(eqIdx + 1)..].Replace('+', ' '));
            map[key] = value;
        }

        return map;
    }

    private static string? GetQuery(IReadOnlyDictionary<string, string> query, string key) =>
        query.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val) ? val.Trim() : null;

    private static string? DecodeFragment(string fragment)
    {
        if (string.IsNullOrWhiteSpace(fragment))
        {
            return null;
        }

        var clean = fragment.TrimStart('#');
        if (string.IsNullOrWhiteSpace(clean))
        {
            return null;
        }

        try
        {
            return Uri.UnescapeDataString(clean).Trim();
        }
        catch
        {
            return clean.Trim();
        }
    }

    private static byte[] DecodeBase64Flexible(string input)
    {
        var clean = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (char.IsWhiteSpace(ch))
            {
                continue;
            }

            clean.Append(ch switch
            {
                '-' => '+',
                '_' => '/',
                _ => ch,
            });
        }

        var normalized = clean.ToString();
        var rem = normalized.Length % 4;
        if (rem == 2) normalized += "==";
        else if (rem == 3) normalized += "=";
        else if (rem == 1) throw new FormatException("Invalid Base64 length.");

        return Convert.FromBase64String(normalized);
    }

    private static IReadOnlyList<string> SplitCommaList(string raw) =>
        raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToArray();

    private static bool ParseBoolParam(string? value) =>
        string.Equals(value, "1", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase);

    private static string? ReadJsonString(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var prop))
        {
            return null;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(prop.GetString()) ? null : prop.GetString()!.Trim(),
            JsonValueKind.Number => prop.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    private static bool TryReadJsonInt(JsonElement obj, string propName, out int result)
    {
        result = 0;
        if (!obj.TryGetProperty(propName, out var prop))
        {
            return false;
        }

        if (prop.ValueKind == JsonValueKind.Number)
        {
            return prop.TryGetInt32(out result);
        }

        if (prop.ValueKind == JsonValueKind.String)
        {
            return int.TryParse(prop.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
        }

        return false;
    }

    private static string FirstNonEmpty(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c))
            {
                return c.Trim();
            }
        }

        return "VPN";
    }

    private static string? FirstNonEmptyNullable(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c))
            {
                return c.Trim();
            }
        }

        return null;
    }

    private static VpnParseResult Fail(string message) =>
        new(Success: false, Config: null, ErrorMessage: message);
}
