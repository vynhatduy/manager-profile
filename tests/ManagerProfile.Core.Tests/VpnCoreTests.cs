using System.Text;
using System.Text.Json;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Vpn;

namespace ManagerProfile.Core.Tests;

public sealed class VpnCoreTests
{
    private static readonly string SamplePrivKey = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
    private static readonly string SamplePubKey = Convert.ToBase64String(Enumerable.Range(33, 32).Select(i => (byte)i).ToArray());
    private static readonly string SamplePsk = Convert.ToBase64String(Enumerable.Range(65, 32).Select(i => (byte)i).ToArray());

    private readonly VpnConfigParser _parser = new();
    private readonly SingBoxConfigGenerator _generator = new();

    [Fact]
    public void ParseSingle_WireGuardStandard_AndGenerator_ProducesValidSingBox111Endpoint()
    {
        var conf = $"""
            # Name = SG-WARP
            [Interface]
            PrivateKey = {SamplePrivKey}
            Address = 10.0.0.2/32, fd00::2/128
            DNS = 1.1.1.1, 8.8.8.8
            MTU = 1280

            [Peer]
            PublicKey = {SamplePubKey}
            PresharedKey = {SamplePsk}
            Endpoint = [2001:db8::1]:51820
            AllowedIPs = 0.0.0.0/0, ::/0
            PersistentKeepalive = 25
            Reserved = 12, 34, 56
            """;

        var result = _parser.ParseSingle(conf);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.NotNull(result.Config);
        Assert.Equal(VpnProtocolType.WireGuard, result.Config!.Protocol);
        Assert.Equal("SG-WARP", result.Config.Name);
        Assert.Equal("2001:db8::1", result.Config.ServerAddress);
        Assert.Equal(51820, result.Config.ServerPort);

        var wg = result.Config.WireGuard!;
        Assert.Equal(SamplePrivKey, wg.PrivateKey);
        Assert.Equal(["10.0.0.2/32", "fd00::2/128"], wg.Addresses);
        Assert.Equal(["1.1.1.1", "8.8.8.8"], wg.DnsServers);
        Assert.Equal(1280, wg.Mtu);
        Assert.Equal(SamplePubKey, wg.PeerPublicKey);
        Assert.Equal(SamplePsk, wg.PresharedKey);
        Assert.Equal(25, wg.PersistentKeepalive);
        Assert.Equal([12, 34, 56], wg.Reserved);

        var json = _generator.GenerateJson(result.Config, 17890);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("1.11.15", _generator.PinnedVersion);
        Assert.Equal("warn", root.GetProperty("log").GetProperty("level").GetString());

        var inbound = root.GetProperty("inbounds")[0];
        Assert.Equal("mixed", inbound.GetProperty("type").GetString());
        Assert.Equal("127.0.0.1", inbound.GetProperty("listen").GetString());
        Assert.Equal(17890, inbound.GetProperty("listen_port").GetInt32());

        var endpoint = root.GetProperty("endpoints")[0];
        Assert.Equal("wireguard", endpoint.GetProperty("type").GetString());
        Assert.False(endpoint.GetProperty("system").GetBoolean());
        Assert.Equal(1280, endpoint.GetProperty("mtu").GetInt32());
        var peer = endpoint.GetProperty("peers")[0];
        Assert.Equal("2001:db8::1", peer.GetProperty("address").GetString());
        Assert.Equal(51820, peer.GetProperty("port").GetInt32());
        Assert.Equal(SamplePsk, peer.GetProperty("pre_shared_key").GetString());
        Assert.Equal([12, 34, 56], peer.GetProperty("reserved").EnumerateArray().Select(e => e.GetInt32()).ToArray());
        Assert.Equal("vpn-out", root.GetProperty("route").GetProperty("final").GetString());
        var dns = root.GetProperty("dns");
        var servers = dns.GetProperty("servers").EnumerateArray().ToArray();
        Assert.Equal(2, servers.Length);
        Assert.Equal("direct-dns", servers[0].GetProperty("tag").GetString());
        Assert.Equal("local", servers[0].GetProperty("address").GetString());
        Assert.Equal("direct", servers[0].GetProperty("detour").GetString());
        Assert.Equal("vpn-dns", servers[1].GetProperty("tag").GetString());
        Assert.Equal("1.1.1.1", servers[1].GetProperty("address").GetString());
        Assert.Equal("vpn-out", servers[1].GetProperty("detour").GetString());
        var dnsRule = dns.GetProperty("rules")[0];
        Assert.Equal("any", dnsRule.GetProperty("outbound").GetString());
        Assert.Equal("direct-dns", dnsRule.GetProperty("server").GetString());
        Assert.Equal("vpn-dns", dns.GetProperty("final").GetString());
    }

    [Fact]
    public void ParseSingle_WireGuardBase64Reserved_AndMissingFields_HandledProperly()
    {
        var confBase64Reserved = $"""
            [Interface]
            PrivateKey = {SamplePrivKey}
            Address = 172.16.0.2/32

            [Peer]
            PublicKey = {SamplePubKey}
            Endpoint = engage.cloudflareclient.com:2408
            Reserved = {Convert.ToBase64String([1, 2, 3])}
            """;

        var ok = _parser.ParseSingle(confBase64Reserved, "WARP-B64");
        Assert.True(ok.Success, ok.ErrorMessage);
        Assert.Equal([1, 2, 3], ok.Config!.WireGuard!.Reserved);
        Assert.Equal(["0.0.0.0/0", "::/0"], ok.Config.WireGuard.AllowedIps);

        Assert.False(_parser.ParseSingle("[Interface]\nPrivateKey = " + SamplePrivKey).Success);
        Assert.False(_parser.ParseSingle($"[Interface]\nAddress = 10.0.0.2/32\n[Peer]\nPublicKey = {SamplePubKey}\nEndpoint = 1.2.3.4:51820").Success);
        Assert.False(_parser.ParseSingle($"[Interface]\nPrivateKey = {SamplePrivKey}\n[Peer]\nPublicKey = {SamplePubKey}\nEndpoint = 1.2.3.4:51820").Success);
        Assert.False(_parser.ParseSingle($"[Interface]\nPrivateKey = {SamplePrivKey}\nAddress = 10.0.0.2/32\n[Peer]\nEndpoint = 1.2.3.4:51820").Success);
        Assert.False(_parser.ParseSingle($"[Interface]\nPrivateKey = {SamplePrivKey}\nAddress = 10.0.0.2/32\n[Peer]\nPublicKey = {SamplePubKey}").Success);
    }

    [Fact]
    public void ParseSingle_VlessTlsAndReality_AndGenerator_MatchesSingBoxSchema()
    {
        var uuid = "b831381d-6324-4d53-ad4f-8cda98b3f811";
        var realityUri = $"vless://{uuid}@vpn.example.com:443?security=reality&sni=www.microsoft.com&fp=chrome&pbk=pubKey123&sid=1a2b3c&type=tcp&flow=xtls-rprx-vision#US%20Reality";
        var res = _parser.ParseSingle(realityUri);
        Assert.True(res.Success, res.ErrorMessage);
        Assert.Equal(VpnProtocolType.Vless, res.Config!.Protocol);
        Assert.Equal("US Reality", res.Config.Name);
        Assert.Equal("xtls-rprx-vision", res.Config.Vless!.Flow);

        var json = _generator.GenerateJson(res.Config, 18080);
        using var doc = JsonDocument.Parse(json);
        var ob = doc.RootElement.GetProperty("outbounds")[0];
        Assert.Equal("vless", ob.GetProperty("type").GetString());
        Assert.Equal(uuid, ob.GetProperty("uuid").GetString());
        Assert.Equal("xtls-rprx-vision", ob.GetProperty("flow").GetString());
        Assert.True(ob.GetProperty("tls").GetProperty("reality").GetProperty("enabled").GetBoolean());
        Assert.Equal("pubKey123", ob.GetProperty("tls").GetProperty("reality").GetProperty("public_key").GetString());
        Assert.Equal("1a2b3c", ob.GetProperty("tls").GetProperty("reality").GetProperty("short_id").GetString());
        Assert.Equal("chrome", ob.GetProperty("tls").GetProperty("utls").GetProperty("fingerprint").GetString());

        var wsUri = $"vless://{uuid}@cdn.example.com:443?security=tls&sni=cdn.example.com&type=ws&path=%2Fws&host=ws.example.com#WS-TLS";
        var wsRes = _parser.ParseSingle(wsUri);
        Assert.True(wsRes.Success, wsRes.ErrorMessage);
        using var wsDoc = JsonDocument.Parse(_generator.GenerateJson(wsRes.Config!, 18081));
        var wsOb = wsDoc.RootElement.GetProperty("outbounds")[0];
        Assert.Equal("ws", wsOb.GetProperty("transport").GetProperty("type").GetString());
        Assert.Equal("/ws", wsOb.GetProperty("transport").GetProperty("path").GetString());
        Assert.Equal("ws.example.com", wsOb.GetProperty("transport").GetProperty("headers").GetProperty("Host").GetString());

        // Missing pbk for Reality fails with Vietnamese error.
        var badReality = _parser.ParseSingle($"vless://{uuid}@vpn.example.com:443?security=reality&sni=example.com");
        Assert.False(badReality.Success);
        Assert.Contains("pbk", badReality.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseSingle_VmessBase64Json_AndGenerator_WorksForWsAndGrpc()
    {
        var payload = """
            {"v":"2","ps":"JP-VMess","add":"jp.example.com","port":"443","id":"11111111-2222-3333-4444-555555555555","aid":"0","scy":"aes-128-gcm","net":"grpc","type":"none","host":"grpc.example.com","path":"my-grpc-svc","tls":"tls","sni":"jp.example.com"}
            """;
        var uri = "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)).TrimEnd('=');

        var res = _parser.ParseSingle(uri);
        Assert.True(res.Success, res.ErrorMessage);
        Assert.Equal(VpnProtocolType.Vmess, res.Config!.Protocol);
        Assert.Equal("JP-VMess", res.Config.Name);
        Assert.Equal(443, res.Config.ServerPort);

        using var doc = JsonDocument.Parse(_generator.GenerateJson(res.Config, 19001));
        var ob = doc.RootElement.GetProperty("outbounds")[0];
        Assert.Equal("vmess", ob.GetProperty("type").GetString());
        Assert.Equal("aes-128-gcm", ob.GetProperty("security").GetString());
        Assert.Equal("grpc", ob.GetProperty("transport").GetProperty("type").GetString());
        Assert.Equal("my-grpc-svc", ob.GetProperty("transport").GetProperty("service_name").GetString());
        Assert.True(ob.GetProperty("tls").GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public void ParseSingle_Trojan_AndGenerator_DefaultsToTls()
    {
        var uri = "trojan://super%3Asecret@sg.example.com:8443?sni=sni.example.com&type=ws&path=%2Ftj#Trojan-SG";
        var res = _parser.ParseSingle(uri);
        Assert.True(res.Success, res.ErrorMessage);
        Assert.Equal(VpnProtocolType.Trojan, res.Config!.Protocol);
        Assert.Equal("super:secret", res.Config.Trojan!.Password);
        Assert.Equal("Trojan-SG", res.Config.Name);

        using var doc = JsonDocument.Parse(_generator.GenerateJson(res.Config, 19002));
        var ob = doc.RootElement.GetProperty("outbounds")[0];
        Assert.Equal("trojan", ob.GetProperty("type").GetString());
        Assert.Equal("super:secret", ob.GetProperty("password").GetString());
        Assert.True(ob.GetProperty("tls").GetProperty("enabled").GetBoolean());
        Assert.Equal("sni.example.com", ob.GetProperty("tls").GetProperty("server_name").GetString());
        Assert.Equal("/tj", ob.GetProperty("transport").GetProperty("path").GetString());
    }

    [Fact]
    public void ParseSingle_ShadowsocksSip002AndLegacy_AndGenerator_Works()
    {
        var sip002UserInfo = Convert.ToBase64String(Encoding.UTF8.GetBytes("2022-blake3-aes-128-gcm:p@ss:word"))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var sip002 = $"ss://{sip002UserInfo}@[::1]:8388/#SS-SIP002";

        var r1 = _parser.ParseSingle(sip002);
        Assert.True(r1.Success, r1.ErrorMessage);
        Assert.Equal(VpnProtocolType.Shadowsocks, r1.Config!.Protocol);
        Assert.Equal("2022-blake3-aes-128-gcm", r1.Config.Shadowsocks!.Method);
        Assert.Equal("p@ss:word", r1.Config.Shadowsocks.Password);
        Assert.Equal("::1", r1.Config.ServerAddress);
        Assert.Equal(8388, r1.Config.ServerPort);
        Assert.Equal("SS-SIP002", r1.Config.Name);

        var legacyPayload = Convert.ToBase64String(Encoding.UTF8.GetBytes("chacha20-ietf-poly1305:mysecret@1.2.3.4:9443"));
        var legacy = $"ss://{legacyPayload}#SS-Legacy";
        var r2 = _parser.ParseSingle(legacy);
        Assert.True(r2.Success, r2.ErrorMessage);
        Assert.Equal("chacha20-ietf-poly1305", r2.Config!.Shadowsocks!.Method);
        Assert.Equal("mysecret", r2.Config.Shadowsocks.Password);
        Assert.Equal("1.2.3.4", r2.Config.ServerAddress);
        Assert.Equal(9443, r2.Config.ServerPort);

        using var doc = JsonDocument.Parse(_generator.GenerateJson(r2.Config, 19003));
        var ob = doc.RootElement.GetProperty("outbounds")[0];
        Assert.Equal("shadowsocks", ob.GetProperty("type").GetString());
        Assert.Equal("chacha20-ietf-poly1305", ob.GetProperty("method").GetString());
        Assert.Equal("mysecret", ob.GetProperty("password").GetString());
    }

    [Fact]
    public void ParseBulk_MixedWireGuardAndUris_ReportsValidAndErrorsWithLineNumbers()
    {
        var input = $"""
            # Mixed import
            [Interface]
            PrivateKey = {SamplePrivKey}
            Address = 10.0.0.2/32
            [Peer]
            PublicKey = {SamplePubKey}
            Endpoint = wg.example.com:51820

            invalid://broken-line
            trojan://pass123@tj.example.com:443#TJ-1
            vless://bad-uuid@vless.example.com:443#Bad
            """;

        var bulk = _parser.ParseBulk(input);
        Assert.Equal(2, bulk.ValidConfigs.Count);
        Assert.Equal(VpnProtocolType.WireGuard, bulk.ValidConfigs[0].Protocol);
        Assert.Equal(VpnProtocolType.Trojan, bulk.ValidConfigs[1].Protocol);
        Assert.Equal(2, bulk.Errors.Count);
        Assert.Contains("invalid://", bulk.Errors[0].RawLine, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("UUID", bulk.Errors[1].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateJson_IncludesValidSingBox111DnsBlock_ForDomainEndpointsAndAllProtocols()
    {
        // 1. WireGuard with DNS + domain endpoint -> direct-dns (local/direct), vpn-dns (1.1.1.1/vpn-out), outbound:"any" + domain rule -> direct-dns.
        var wgDomainConf = $"""
            [Interface]
            PrivateKey = {SamplePrivKey}
            Address = 172.16.0.2/32
            DNS = 1.1.1.1

            [Peer]
            PublicKey = {SamplePubKey}
            Endpoint = engage.cloudflareclient.com:2408
            """;
        var wgDomain = _parser.ParseSingle(wgDomainConf).Config!;
        using (var doc = JsonDocument.Parse(_generator.GenerateJson(wgDomain, 19010)))
        {
            var dns = doc.RootElement.GetProperty("dns");
            var servers = dns.GetProperty("servers").EnumerateArray().ToArray();
            Assert.Equal(2, servers.Length);
            Assert.Equal("direct-dns", servers[0].GetProperty("tag").GetString());
            Assert.Equal("local", servers[0].GetProperty("address").GetString());
            Assert.Equal("direct", servers[0].GetProperty("detour").GetString());
            Assert.Equal("vpn-dns", servers[1].GetProperty("tag").GetString());
            Assert.Equal("1.1.1.1", servers[1].GetProperty("address").GetString());
            Assert.Equal("vpn-out", servers[1].GetProperty("detour").GetString());
            Assert.Equal("vpn-dns", dns.GetProperty("final").GetString());

            var rules = dns.GetProperty("rules").EnumerateArray().ToArray();
            Assert.Equal(2, rules.Length);
            Assert.Equal("any", rules[0].GetProperty("outbound").GetString());
            Assert.Equal("direct-dns", rules[0].GetProperty("server").GetString());
            Assert.Equal("engage.cloudflareclient.com", rules[1].GetProperty("domain")[0].GetString());
            Assert.Equal("direct-dns", rules[1].GetProperty("server").GetString());
        }

        // 2. WireGuard with IPv4 endpoint + DNS -> outbound:"any" rule only (no redundant domain rule).
        var wgIpConf = $"""
            [Interface]
            PrivateKey = {SamplePrivKey}
            Address = 172.16.0.2/32
            DNS = 1.1.1.1

            [Peer]
            PublicKey = {SamplePubKey}
            Endpoint = 162.159.192.6:2408
            """;
        using (var doc = JsonDocument.Parse(_generator.GenerateJson(_parser.ParseSingle(wgIpConf).Config!, 19011)))
        {
            var dns = doc.RootElement.GetProperty("dns");
            var rules = dns.GetProperty("rules").EnumerateArray().ToArray();
            Assert.Single(rules);
            Assert.Equal("any", rules[0].GetProperty("outbound").GetString());
            Assert.Equal("direct-dns", rules[0].GetProperty("server").GetString());
            Assert.Equal("vpn-dns", dns.GetProperty("final").GetString());
        }

        // 3. Domain-based proxy protocols -> direct-dns (local/direct) + outbound:"any" -> direct-dns.
        string[] proxySamples =
        [
            "vless://b831381d-6324-4d53-ad4f-8cda98b3f811@vpn.example.com:443?security=tls#VL",
            "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"v":"2","ps":"VM","add":"vm.example.com","port":"443","id":"11111111-2222-3333-4444-555555555555","aid":"0","net":"tcp"}""")),
            "trojan://secret@tj.example.com:443?sni=tj.example.com#TJ",
            $"ss://{Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-128-gcm:pass@ss.example.com:8388"))}#SS",
        ];

        foreach (var raw in proxySamples)
        {
            var parsed = _parser.ParseSingle(raw);
            Assert.True(parsed.Success, parsed.ErrorMessage);
            using var doc = JsonDocument.Parse(_generator.GenerateJson(parsed.Config!, 19012));
            var dns = doc.RootElement.GetProperty("dns");
            var servers = dns.GetProperty("servers").EnumerateArray().ToArray();
            Assert.Single(servers);
            Assert.Equal("direct-dns", servers[0].GetProperty("tag").GetString());
            Assert.Equal("local", servers[0].GetProperty("address").GetString());
            Assert.Equal("direct", servers[0].GetProperty("detour").GetString());
            var rules = dns.GetProperty("rules").EnumerateArray().ToArray();
            Assert.Single(rules);
            Assert.Equal("any", rules[0].GetProperty("outbound").GetString());
            Assert.Equal("direct-dns", rules[0].GetProperty("server").GetString());
            Assert.Equal("direct-dns", dns.GetProperty("final").GetString());
        }
    }

    [Fact]
    public void GenerateJson_WireGuardDefaults_AndTimeouts_MatchSingBox111Spec()
    {
        var wg = new WireGuardVpnConfig(
            PrivateKey: SamplePrivKey,
            Addresses: ["172.16.0.2", "2606:4700:110:8bd5::2"],
            DnsServers: [],
            Mtu: null,
            PeerPublicKey: SamplePubKey,
            PresharedKey: null,
            EndpointHost: "engage.cloudflareclient.com",
            EndpointPort: 2408,
            AllowedIps: [],
            Reserved: [1, 2, 3]);
        var config = new ParsedVpnConfig(VpnProtocolType.WireGuard, "WARP-Defaults", wg.EndpointHost, wg.EndpointPort, string.Empty, WireGuard: wg);

        using var doc = JsonDocument.Parse(_generator.GenerateJson(config, 19013));
        var endpoint = doc.RootElement.GetProperty("endpoints")[0];
        Assert.Equal("wireguard", endpoint.GetProperty("type").GetString());
        Assert.Equal("vpn-out", endpoint.GetProperty("tag").GetString());
        Assert.False(endpoint.GetProperty("system").GetBoolean());
        Assert.Equal(1280, endpoint.GetProperty("mtu").GetInt32());
        Assert.Equal(
            ["172.16.0.2/32", "2606:4700:110:8bd5::2/128"],
            endpoint.GetProperty("address").EnumerateArray().Select(e => e.GetString()!).ToArray());

        var peer = endpoint.GetProperty("peers")[0];
        Assert.Equal(
            ["0.0.0.0/0", "::/0"],
            peer.GetProperty("allowed_ips").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal([1, 2, 3], peer.GetProperty("reserved").EnumerateArray().Select(e => e.GetInt32()).ToArray());

        var dns = doc.RootElement.GetProperty("dns");
        var servers = dns.GetProperty("servers").EnumerateArray().ToArray();
        Assert.Equal("direct-dns", servers[0].GetProperty("tag").GetString());
        Assert.Equal("local", servers[0].GetProperty("address").GetString());
        Assert.Equal("direct", servers[0].GetProperty("detour").GetString());
        Assert.Equal("vpn-dns", servers[1].GetProperty("tag").GetString());
        Assert.Equal("1.1.1.1", servers[1].GetProperty("address").GetString());
        Assert.Equal("vpn-out", servers[1].GetProperty("detour").GetString());
        Assert.Equal("vpn-dns", dns.GetProperty("final").GetString());

        var rules = dns.GetProperty("rules").EnumerateArray().ToArray();
        Assert.Equal("any", rules[0].GetProperty("outbound").GetString());
        Assert.Equal("direct-dns", rules[0].GetProperty("server").GetString());
        Assert.Equal("engage.cloudflareclient.com", rules[1].GetProperty("domain")[0].GetString());
        Assert.Equal("direct-dns", rules[1].GetProperty("server").GetString());

        Assert.Equal(TimeSpan.FromSeconds(12), VpnSafetySettings.DefaultVpnKillSwitchTimeout);
        Assert.Equal(TimeSpan.FromSeconds(12), VpnSafetySettings.DefaultVpnCheckTimeout);
    }

    [Fact]
    public void ParseSingle_RejectsMultiLineUri_InsteadOfSwallowingIntoFragment()
    {
        var multiLineUri = "trojan://pw1@sg.example.com:443#SG-First\ntrojan://pw2@jp.example.com:443#JP-Second";
        var result = _parser.ParseSingle(multiLineUri);
        Assert.False(result.Success);
        Assert.Contains("nhiều dòng", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }
}
