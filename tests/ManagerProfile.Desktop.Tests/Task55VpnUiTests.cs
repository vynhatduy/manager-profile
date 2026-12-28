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

public sealed class Task55VpnUiTests
{
    private static readonly string SamplePrivKey = Convert.ToBase64String(Enumerable.Range(5, 32).Select(i => (byte)i).ToArray());
    private static readonly string SamplePubKey = Convert.ToBase64String(Enumerable.Range(37, 32).Select(i => (byte)i).ToArray());

    private static string SampleWgConf => $"""
        # Name = SG-WireGuard
        [Interface]
        PrivateKey = {SamplePrivKey}
        Address = 10.0.0.2/32
        [Peer]
        PublicKey = {SamplePubKey}
        Endpoint = 203.0.113.55:51820
        """;

    [Fact]
    public async Task ProfileEditorViewModel_SwitchesBetweenDirectProxyAndVpn_AndPersistsToSqlite()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "editor-vpn.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var profiles = new SqliteProfileRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var tags = new SqliteTagRepository(factory);
            var proxies = new SqliteProxyRepository(factory, protector);
            var vpns = new SqliteVpnProfileRepository(factory, protector);
            var cores = new SqliteBrowserCoreRepository(factory);
            var extensions = new SqliteExtensionRepository(factory);
            var settings = new SqliteAppSettingsRepository(factory, protector);
            var storage = new ProfileStorageService(new ProfileStorageOptions(Path.Combine(tempDir, "profiles")), profiles, extensions);

            var proxy = await proxies.CreateAsync(new ProxyServer { ProxyType = ProxyType.Http, Host = "1.2.3.4", Port = 8080 });
            var vpn = await vpns.CreateAsync(new VpnProfile
            {
                Name = "Tokyo VLESS",
                Protocol = VpnProtocolType.Vless,
                RawConfigOrUri = "vless://b831381d-6324-4d53-ad4f-8cda98b3f811@jp.example.com:443?security=tls#Tokyo",
                ServerAddress = "jp.example.com",
                ServerPort = 443,
                CountryCode = "JP",
                Timezone = "Asia/Tokyo",
                Locale = "ja-JP",
                Status = VpnStatus.Live,
            });

            var navigatedToVault = false;
            var editor = new ProfileEditorViewModel(
                profiles, groups, tags, proxies, cores, extensions, settings, storage, new FingerprintGenerator(),
                vpnProfileRepository: vpns,
                vpnChecker: new FakeVpnChecker(vpns),
                navigateToVpnVaultAction: () => navigatedToVault = true);

            await editor.OpenForCreateAsync();
            editor.Name = "Mode Switch Profile";
            Assert.True(editor.IsNetworkDirect);

            // Switch to VPN without selecting an entry -> blocked with Vietnamese error.
            editor.IsNetworkVpn = true;
            await editor.SaveAsync();
            Assert.Contains("VPN", editor.ValidationError, StringComparison.OrdinalIgnoreCase);

            // Select VPN -> auto-fills GeoIP and saves cleanly.
            editor.SelectedVpnOption = editor.VpnOptions.First(o => o.Value == vpn.Id);
            Assert.Equal("Asia/Tokyo", editor.Timezone);
            Assert.Equal("ja-JP", editor.Locale);
            await editor.SaveAsync();

            var saved = Assert.Single(await profiles.GetAllAsync());
            Assert.Equal(ProfileNetworkMode.Vpn, saved.NetworkMode);
            Assert.Equal(vpn.Id, saved.VpnProfileId);
            Assert.Null(saved.ProxyId);

            // Re-open for edit -> VPN mode restored; switch to Proxy and save.
            await editor.OpenForEditAsync(saved.Id);
            Assert.True(editor.IsNetworkVpn);
            Assert.Equal(vpn.Id, editor.SelectedVpnOption?.Value);

            editor.IsNetworkProxy = true;
            editor.ProxyMode = ProxyInputMode.FromPool;
            editor.SelectedProxyOption = editor.ProxyOptions.First(o => o.Value == proxy.Id);
            await editor.SaveAsync();

            var asProxy = await profiles.GetByIdAsync(saved.Id);
            Assert.Equal(ProfileNetworkMode.Proxy, asProxy!.NetworkMode);
            Assert.Equal(proxy.Id, asProxy.ProxyId);
            Assert.Null(asProxy.VpnProfileId);

            // Switch back to Direct and save.
            await editor.OpenForEditAsync(saved.Id);
            editor.IsNetworkDirect = true;
            await editor.SaveAsync();

            var asDirect = await profiles.GetByIdAsync(saved.Id);
            Assert.Equal(ProfileNetworkMode.Direct, asDirect!.NetworkMode);
            Assert.Null(asDirect.ProxyId);
            Assert.Null(asDirect.VpnProfileId);

            editor.OpenVpnVaultCommand.Execute(null);
            Assert.True(navigatedToVault);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task ProxiesViewModel_VpnTab_ImportsWireGuardAndUris_ChecksLive_AndDeletes()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "proxies-vpn.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var proxies = new SqliteProxyRepository(factory, protector);
            var vpns = new SqliteVpnProfileRepository(factory, protector);
            var groups = new SqliteGroupRepository(factory);
            var profiles = new SqliteProfileRepository(factory);

            var confPath = Path.Combine(tempDir, "my-node.conf");
            await File.WriteAllTextAsync(confPath, SampleWgConf);

            var vm = new ProxiesViewModel(
                proxies, groups, profiles, new StubProxyChecker(),
                vpnRepository: vpns,
                vpnChecker: new FakeVpnChecker(vpns),
                vpnParser: new VpnConfigParser(),
                vpnConfigFilePicker: () => Task.FromResult<string?>(confPath));

            await vm.LoadAsync();
            vm.SelectTabCommand.Execute(ProxyVaultTab.Vpns);
            Assert.True(vm.IsVpnsTabActive);
            Assert.True(vm.HasNoVpns);

            // Import WireGuard from .conf picker.
            vm.OpenAddVpnCommand.Execute(null);
            await vm.PickWireGuardConfFileCommand.ExecuteAsync(null);
            await vm.SaveOrImportVpnCommand.ExecuteAsync(null);
            Assert.Equal(1, vm.VpnTotalCount);
            Assert.Equal("WG", vm.Vpns[0].ProtocolBadge);

            // Bulk import URI + invalid line.
            vm.OpenAddVpnCommand.Execute(null);
            vm.VpnRawInput = "trojan://pass@sg.example.com:443#SG-Trojan\nbroken://bad";
            await vm.SaveOrImportVpnCommand.ExecuteAsync(null);
            Assert.Equal(2, vm.VpnTotalCount);
            Assert.NotEmpty(vm.VpnImportErrorDetails);

            // Batch Check Live updates counts to Live.
            await vm.CheckAllVpnsCommand.ExecuteAsync(null);
            Assert.Equal(2, vm.VpnLiveCount);
            Assert.All(vm.Vpns, row => Assert.True(row.IsLive));

            // Delete one VPN.
            await vm.DeleteVpnAsync(vm.Vpns[0]);
            Assert.Equal(1, vm.VpnTotalCount);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ManagerProfileT55Tests", Guid.NewGuid().ToString("N"));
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

    private sealed class FakeVpnChecker(IVpnProfileRepository repo) : IVpnCheckerService
    {
        public Task<VpnCheckResult> CheckTunnelPortAsync(int localPort, CancellationToken cancellationToken = default) =>
            Task.FromResult(new VpnCheckResult(true, 35, "198.51.100.77", "JP", "Asia/Tokyo", "ja-JP", null, DateTimeOffset.UtcNow));

        public Task<VpnCheckResult> CheckVpnProfileAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default) =>
            CheckTunnelPortAsync(19000, cancellationToken);

        public async Task<VpnCheckResult> CheckVpnAsync(Guid vpnProfileId, CancellationToken cancellationToken = default)
        {
            var vpn = await repo.GetByIdAsync(vpnProfileId, cancellationToken);
            var res = await CheckTunnelPortAsync(19000, cancellationToken);
            if (vpn is not null)
            {
                vpn.Status = VpnStatus.Live;
                vpn.LastCheckedIp = res.ExitIp;
                vpn.CountryCode = res.CountryCode;
                vpn.Timezone = res.Timezone;
                vpn.Locale = res.Locale;
                vpn.LatencyMs = res.LatencyMs;
                await repo.UpdateAsync(vpn, cancellationToken);
            }

            return res;
        }
    }

    private sealed class StubProxyChecker : IProxyCheckerService
    {
        public Task<ProxyCheckResult> CheckAsync(ProxyServer proxy, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyCheckResult(true, 50, "1.1.1.1", "US", "America/New_York", "en-US", null, DateTimeOffset.UtcNow));
        public Task<ProxyCheckResult> CheckAndUpdateAsync(ProxyServer proxy, CancellationToken cancellationToken = default) =>
            CheckAsync(proxy, cancellationToken);
    }
}
