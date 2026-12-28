using System.Text.Json;
using ManagerProfile.Core.Vpn;

namespace ManagerProfile.Core.Tests;

public sealed class VpnProvidersAndTemplatesTests
{
    [Fact]
    public void WireGuardKeyGenerator_MatchesRfc7748Section61TestVector_AndGeneratesValidBase64KeyPair()
    {
        // RFC 7748 Section 6.1 (Curve25519) Alice test vector
        var alicePrivate = Convert.FromHexString("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
        var expectedAlicePublicHex = "8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a";

        var actualAlicePublic = WireGuardKeyGenerator.ComputePublicKey(alicePrivate);
        Assert.Equal(expectedAlicePublicHex, Convert.ToHexString(actualAlicePublic).ToLowerInvariant());

        // Base64 derivation matches the same RFC 7748 vector.
        var derivedBase64 = WireGuardKeyGenerator.DerivePublicKeyBase64(Convert.ToBase64String(alicePrivate));
        Assert.Equal(44, derivedBase64.Length);
        Assert.Equal(expectedAlicePublicHex, Convert.ToHexString(Convert.FromBase64String(derivedBase64)).ToLowerInvariant());

        // Random key pair produces distinct valid 32-byte clamped keys in 44-char Base64.
        var (priv1, pub1) = WireGuardKeyGenerator.GenerateKeyPair();
        var (priv2, pub2) = WireGuardKeyGenerator.GenerateKeyPair();
        Assert.Equal(44, priv1.Length);
        Assert.Equal(44, pub1.Length);
        Assert.NotEqual(priv1, priv2);
        Assert.NotEqual(pub1, pub2);

        var rawPriv1 = Convert.FromBase64String(priv1);
        Assert.Equal(0, rawPriv1[0] & 0x07);
        Assert.Equal(0, rawPriv1[31] & 0x80);
        Assert.Equal(0x40, rawPriv1[31] & 0x40);
        Assert.Equal(pub1, WireGuardKeyGenerator.DerivePublicKeyBase64(priv1));
    }

    [Fact]
    public void VpnConfigTemplates_AllParseSuccessfully_AndGenerateValidSingBoxJson()
    {
        var parser = new VpnConfigParser();
        var generator = new SingBoxConfigGenerator(parser);

        Assert.True(VpnConfigTemplates.All.Count >= 6);
        Assert.Contains(VpnConfigTemplates.All, t => t.Id == "wireguard-standard");
        Assert.Contains(VpnConfigTemplates.All, t => t.Id == "vless-reality");
        Assert.Contains(VpnConfigTemplates.All, t => t.Id == "vless-ws-tls");
        Assert.Contains(VpnConfigTemplates.All, t => t.Id == "vmess-ws-tls");
        Assert.Contains(VpnConfigTemplates.All, t => t.Id == "trojan-tls");
        Assert.Contains(VpnConfigTemplates.All, t => t.Id == "shadowsocks-sip002");

        foreach (var template in VpnConfigTemplates.All)
        {
            var parsed = parser.ParseSingle(template.Content, template.Name);
            Assert.True(parsed.Success, $"Template '{template.Id}' failed to parse: {parsed.ErrorMessage}");
            Assert.Equal(template.Protocol, parsed.Config!.Protocol);

            var json = generator.GenerateJson(parsed.Config, 18888);
            using var doc = JsonDocument.Parse(json);
            Assert.Equal("mixed", doc.RootElement.GetProperty("inbounds")[0].GetProperty("type").GetString());
            Assert.Equal("vpn-out", doc.RootElement.GetProperty("route").GetProperty("final").GetString());
        }
    }
}
