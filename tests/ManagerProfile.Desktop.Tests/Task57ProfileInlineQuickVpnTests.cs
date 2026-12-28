using System.Text.RegularExpressions;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Security;
using ManagerProfile.Core.Vpn;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed class Task57ProfileInlineQuickVpnTests
{
    private static readonly string SamplePrivKey = Convert.ToBase64String(Enumerable.Range(15, 32).Select(i => (byte)i).ToArray());
    private static readonly string SamplePubKey = Convert.ToBase64String(Enumerable.Range(47, 32).Select(i => (byte)i).ToArray());

    private static string SampleWgConf => $"""
        # Name = SG-Inline-WG
        [Interface]
        PrivateKey = {SamplePrivKey}
        Address = 172.16.0.2/32
        DNS = 1.1.1.1

        [Peer]
        PublicKey = {SamplePubKey}
        Endpoint = 162.159.192.1:2408
        """;

    [Fact]
    public async Task CreateDedicatedWarpVpnCommand_AlwaysProvisionsNewWarpEvenWhenLiveVpnExists_SelectsItAndNotifiesVault()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "inline-warp.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var ctx = await CreateEditorContextAsync(tempDir, factory, protector);

            // Seed an existing Live VPN in the vault — dedicated WARP must NOT reuse it.
            var existingLive = await ctx.Vpns.CreateAsync(new VpnProfile
            {
                Name = "Existing-Live-VPN",
                Protocol = VpnProtocolType.Trojan,
                RawConfigOrUri = "trojan://pw@live.example.com:443#Live",
                ServerAddress = "live.example.com",
                ServerPort = 443,
                Status = VpnStatus.Live,
            });

            var fakeWarp = new RecordingWarpProvisioner(ctx.Vpns);
            var vaultNotified = 0;
            var editor = new ProfileEditorViewModel(
                ctx.Profiles, ctx.Groups, ctx.Tags, ctx.Proxies, ctx.Cores, ctx.Extensions, ctx.Settings, ctx.Storage,
                new FingerprintGenerator(),
                vpnProfileRepository: ctx.Vpns,
                warpProvisioner: fakeWarp,
                onVpnVaultChanged: () =>
                {
                    vaultNotified++;
                    return Task.CompletedTask;
                });

            await editor.OpenForCreateAsync();
            editor.Name = "FB Account 01";
            Assert.True(editor.IsNetworkDirect);

            await editor.CreateDedicatedWarpVpnCommand.ExecuteAsync(null);

            Assert.Equal(1, fakeWarp.CallCount);
            Assert.Equal("WARP - FB Account 01", fakeWarp.LastRequestedName);
            Assert.True(editor.IsNetworkVpn);
            Assert.NotNull(editor.SelectedVpnOption?.Value);
            Assert.NotEqual(existingLive.Id, editor.SelectedVpnOption!.Value);
            Assert.Contains(editor.VpnOptions, o => o.Value == editor.SelectedVpnOption.Value);
            Assert.Equal(1, vaultNotified);
            Assert.Contains("162.159.192.6:2408", editor.VpnCheckMessage, StringComparison.Ordinal);

            // Confirm persisted config is encrypted in SQLite.
            var rawDb = await ReadRawConfigFromDbAsync(factory, editor.SelectedVpnOption.Value!.Value);
            Assert.StartsWith(ISecretProtector.EncryptedPrefix, rawDb, StringComparison.Ordinal);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task CreateInlineVpnCommand_CreatesEncryptedWireGuardAndVless_SelectsCollapsesAndRejectsInvalid()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "inline-manual.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var ctx = await CreateEditorContextAsync(tempDir, factory, protector);

            var vaultNotified = 0;
            var editor = new ProfileEditorViewModel(
                ctx.Profiles, ctx.Groups, ctx.Tags, ctx.Proxies, ctx.Cores, ctx.Extensions, ctx.Settings, ctx.Storage,
                new FingerprintGenerator(),
                vpnProfileRepository: ctx.Vpns,
                onVpnVaultChanged: () =>
                {
                    vaultNotified++;
                    return Task.CompletedTask;
                });

            await editor.OpenForCreateAsync();
            editor.Name = "Inline Profile";

            // 1. Toggle open & reject invalid config without persisting garbage.
            editor.ToggleInlineVpnCreatorCommand.Execute(null);
            Assert.True(editor.IsInlineVpnCreatorOpen);
            Assert.True(editor.IsNetworkVpn);

            editor.InlineVpnRawConfig = "invalid://not-a-valid-vpn";
            await editor.CreateInlineVpnCommand.ExecuteAsync(null);
            Assert.NotEmpty(editor.InlineVpnErrorMessage);
            Assert.Empty(await ctx.Vpns.GetAllAsync());
            Assert.True(editor.IsInlineVpnCreatorOpen);

            // 2. Create from WireGuard .conf.
            editor.InlineVpnName = "My Inline WG";
            editor.InlineVpnRawConfig = SampleWgConf;
            await editor.CreateInlineVpnCommand.ExecuteAsync(null);

            Assert.False(editor.IsInlineVpnCreatorOpen);
            Assert.Empty(editor.InlineVpnName);
            Assert.Empty(editor.InlineVpnRawConfig);
            Assert.Empty(editor.InlineVpnErrorMessage);
            Assert.Equal(1, vaultNotified);

            var wgId = editor.SelectedVpnOption?.Value;
            Assert.NotNull(wgId);
            var wgRawDb = await ReadRawConfigFromDbAsync(factory, wgId!.Value);
            Assert.StartsWith(ISecretProtector.EncryptedPrefix, wgRawDb, StringComparison.Ordinal);

            // 3. Create from vless:// URI without explicit name -> keeps URI fragment name.
            editor.ToggleInlineVpnCreatorCommand.Execute(null);
            editor.InlineVpnRawConfig = "vless://b831381d-6324-4d53-ad4f-8cda98b3f811@us.example.com:443?security=tls&sni=us.example.com#US-Inline-VLESS";
            await editor.CreateInlineVpnCommand.ExecuteAsync(null);

            Assert.False(editor.IsInlineVpnCreatorOpen);
            Assert.Equal(2, vaultNotified);
            var vlessId = editor.SelectedVpnOption?.Value;
            Assert.NotNull(vlessId);
            var savedVless = await ctx.Vpns.GetByIdAsync(vlessId!.Value);
            Assert.Equal(VpnProtocolType.Vless, savedVless!.Protocol);
            Assert.Equal("US-Inline-VLESS", savedVless.Name);
            var vlessRawDb = await ReadRawConfigFromDbAsync(factory, vlessId.Value);
            Assert.StartsWith(ISecretProtector.EncryptedPrefix, vlessRawDb, StringComparison.Ordinal);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task CreateInlineVpnCommand_MultiLineInput_TakesFirstValidAndReportsExtra()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "inline-multi.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var ctx = await CreateEditorContextAsync(tempDir, factory, protector);

            var editor = new ProfileEditorViewModel(
                ctx.Profiles, ctx.Groups, ctx.Tags, ctx.Proxies, ctx.Cores, ctx.Extensions, ctx.Settings, ctx.Storage,
                new FingerprintGenerator(),
                vpnProfileRepository: ctx.Vpns);

            await editor.OpenForCreateAsync();
            editor.ToggleInlineVpnCreatorCommand.Execute(null);
            editor.InlineVpnRawConfig = "trojan://pw1@sg.example.com:443#SG-First\ntrojan://pw2@jp.example.com:443#JP-Extra\nbroken://bad";
            await editor.CreateInlineVpnCommand.ExecuteAsync(null);

            var all = await ctx.Vpns.GetAllAsync();
            var single = Assert.Single(all);
            Assert.Equal("SG-First", single.Name);
            Assert.Equal(single.Id, editor.SelectedVpnOption?.Value);
            Assert.Contains("bỏ qua 1 mục dư và 1 dòng lỗi", editor.VpnCheckMessage, StringComparison.Ordinal);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task CreateInlineVpnCommand_WithCheckLiveEnabled_UpdatesStatusAndGeoIp()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "inline-check.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var ctx = await CreateEditorContextAsync(tempDir, factory, protector);

            var checker = new LiveVpnChecker(ctx.Vpns);
            var editor = new ProfileEditorViewModel(
                ctx.Profiles, ctx.Groups, ctx.Tags, ctx.Proxies, ctx.Cores, ctx.Extensions, ctx.Settings, ctx.Storage,
                new FingerprintGenerator(),
                vpnProfileRepository: ctx.Vpns,
                vpnChecker: checker);

            await editor.OpenForCreateAsync();
            editor.ToggleInlineVpnCreatorCommand.Execute(null);
            editor.InlineVpnCheckLiveAfterCreate = true;
            editor.InlineVpnRawConfig = SampleWgConf;
            await editor.CreateInlineVpnCommand.ExecuteAsync(null);

            Assert.Equal(1, checker.CheckCallCount);
            Assert.Equal("Asia/Singapore", editor.Timezone);
            Assert.Equal("en-SG", editor.Locale);
            Assert.Contains("Live:", editor.VpnCheckMessage, StringComparison.Ordinal);
            Assert.Contains("SG", editor.VpnCheckMessage, StringComparison.Ordinal);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task InsertInlineVpnTemplateCommand_AndImportInlineVpnConfFileAsync_PopulateFields()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "inline-tpl.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var ctx = await CreateEditorContextAsync(tempDir, factory, protector);

            var editor = new ProfileEditorViewModel(
                ctx.Profiles, ctx.Groups, ctx.Tags, ctx.Proxies, ctx.Cores, ctx.Extensions, ctx.Settings, ctx.Storage,
                new FingerprintGenerator(),
                vpnProfileRepository: ctx.Vpns);

            await editor.OpenForCreateAsync();
            editor.ToggleInlineVpnCreatorCommand.Execute(null);
            editor.SelectedInlineVpnTemplate = editor.InlineVpnTemplateOptions.First(o => o.Value.Id == "vless-reality");
            editor.InsertInlineVpnTemplateCommand.Execute(null);

            Assert.StartsWith("vless://", editor.InlineVpnRawConfig, StringComparison.OrdinalIgnoreCase);
            Assert.NotEmpty(editor.InlineVpnName);
            Assert.NotEmpty(editor.InlineVpnStatusMessage);

            // File import overwrites config and suggests filename when name is empty.
            var confPath = Path.Combine(tempDir, "warp-sg-node.conf");
            await File.WriteAllTextAsync(confPath, SampleWgConf);
            editor.InlineVpnName = string.Empty;
            await editor.ImportInlineVpnConfFileAsync(confPath);

            Assert.Equal("warp-sg-node", editor.InlineVpnName);
            Assert.Equal(SampleWgConf, editor.InlineVpnRawConfig);
            Assert.Contains("warp-sg-node.conf", editor.InlineVpnStatusMessage, StringComparison.Ordinal);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public void ProfileEditorDialog_InlineQuickVpn_HasZeroHardcodedColors_AndZeroPathIcons()
    {
        var axamlPath = FindProfileEditorDialogAxamlPath();
        var content = File.ReadAllText(axamlPath);

        Assert.DoesNotContain("<PathIcon", content, StringComparison.Ordinal);
        var colorMatch = Regex.Match(
            content,
            @"(?:Background|Foreground|BorderBrush|Fill|Stroke)\s*=\s*""#[0-9A-Fa-f]{3,8}""",
            RegexOptions.IgnoreCase);
        Assert.False(colorMatch.Success, $"Hardcoded color found in ProfileEditorDialog.axaml: {colorMatch.Value}");
        Assert.Contains("CreateDedicatedWarpVpnCommand", content, StringComparison.Ordinal);
        Assert.Contains("ToggleInlineVpnCreatorCommand", content, StringComparison.Ordinal);
        Assert.Contains("CreateInlineVpnCommand", content, StringComparison.Ordinal);
        Assert.Contains("OnPickInlineVpnConfFileClick", content, StringComparison.Ordinal);
    }

    private static async Task<EditorTestContext> CreateEditorContextAsync(
        string tempDir,
        SqliteConnectionFactory factory,
        ISecretProtector protector)
    {
        var profiles = new SqliteProfileRepository(factory);
        var groups = new SqliteGroupRepository(factory);
        var tags = new SqliteTagRepository(factory);
        var proxies = new SqliteProxyRepository(factory, protector);
        var vpns = new SqliteVpnProfileRepository(factory, protector);
        var cores = new SqliteBrowserCoreRepository(factory);
        var extensions = new SqliteExtensionRepository(factory);
        var settings = new SqliteAppSettingsRepository(factory, protector);
        var storage = new ProfileStorageService(new ProfileStorageOptions(Path.Combine(tempDir, "profiles")), profiles, extensions);
        await Task.CompletedTask;
        return new EditorTestContext(profiles, groups, tags, proxies, vpns, cores, extensions, settings, storage);
    }

    private static async Task<string> ReadRawConfigFromDbAsync(SqliteConnectionFactory factory, Guid vpnId)
    {
        await using var conn = await factory.OpenConnectionAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT RawConfigOrUri FROM VpnProfiles WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", vpnId.ToString("D"));
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    private static string FindProfileEditorDialogAxamlPath()
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(Task57ProfileInlineQuickVpnTests).Assembly.Location)!);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "ManagerProfile.Desktop", "Views", "ProfileEditorDialog.axaml");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("Could not locate ProfileEditorDialog.axaml.");
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ManagerProfileT57Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupTempDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch { }
    }

    private sealed record EditorTestContext(
        SqliteProfileRepository Profiles,
        SqliteGroupRepository Groups,
        SqliteTagRepository Tags,
        SqliteProxyRepository Proxies,
        SqliteVpnProfileRepository Vpns,
        SqliteBrowserCoreRepository Cores,
        SqliteExtensionRepository Extensions,
        SqliteAppSettingsRepository Settings,
        ProfileStorageService Storage);

    private sealed class RecordingWarpProvisioner(IVpnProfileRepository repo) : ICloudflareWarpProvisioner
    {
        public int CallCount { get; private set; }
        public string? LastRequestedName { get; private set; }

        public async Task<VpnProvisionResult> ProvisionAsync(
            string? name = null,
            string? licenseKey = null,
            Guid? providerId = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastRequestedName = name;
            var vpn = await repo.CreateAsync(new VpnProfile
            {
                Name = name ?? $"Cloudflare WARP #{CallCount:00}",
                Protocol = VpnProtocolType.WireGuard,
                RawConfigOrUri = SampleWgConf,
                ServerAddress = "162.159.192.6",
                ServerPort = 2408,
                ProviderId = providerId,
                Status = VpnStatus.Unknown,
            }, cancellationToken);
            return new VpnProvisionResult(true, vpn, $"warp-dev-{CallCount}", null);
        }
    }

    private sealed class LiveVpnChecker(IVpnProfileRepository repo) : IVpnCheckerService
    {
        public int CheckCallCount { get; private set; }

        public Task<VpnCheckResult> CheckTunnelPortAsync(int localPort, CancellationToken cancellationToken = default) =>
            Task.FromResult(new VpnCheckResult(true, 28, "203.0.113.88", "SG", "Asia/Singapore", "en-SG", null, DateTimeOffset.UtcNow));

        public Task<VpnCheckResult> CheckVpnProfileAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default) =>
            CheckTunnelPortAsync(19000, cancellationToken);

        public async Task<VpnCheckResult> CheckVpnAsync(Guid vpnProfileId, CancellationToken cancellationToken = default)
        {
            CheckCallCount++;
            var res = await CheckTunnelPortAsync(19000, cancellationToken);
            var vpn = await repo.GetByIdAsync(vpnProfileId, cancellationToken);
            if (vpn is not null)
            {
                vpn.Status = VpnStatus.Live;
                vpn.LatencyMs = res.LatencyMs;
                vpn.LastCheckedIp = res.ExitIp;
                vpn.CountryCode = res.CountryCode;
                vpn.Timezone = res.Timezone;
                vpn.Locale = res.Locale;
                await repo.UpdateAsync(vpn, cancellationToken);
            }

            return res;
        }
    }
}
