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

    [Fact]
    public async Task ProxiesViewModel_CheckVpn_ShowsDownloadingStatus_AndDisplaysErrorMessageWithoutFalseDead()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "proxies-vpn-errors.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var proxies = new SqliteProxyRepository(factory, protector);
            var vpns = new SqliteVpnProfileRepository(factory, protector);
            var groups = new SqliteGroupRepository(factory);
            var profiles = new SqliteProfileRepository(factory);

            var vpn = await vpns.CreateAsync(VpnConfigParser.ToVpnProfile(
                VpnConfigParser.Instance.ParseSingle(SampleWgConf, "WARP-Test").Config!));

            var checker = new ConfigurableVpnChecker(vpns);
            var engine = new FakeSingBoxEngine(isReady: false);

            var vm = new ProxiesViewModel(
                proxies, groups, profiles, new StubProxyChecker(),
                vpnRepository: vpns,
                vpnChecker: checker,
                singBoxEngineManager: engine);

            var feedbackHistory = new List<string>();
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ProxiesViewModel.VpnFeedbackMessage))
                {
                    feedbackHistory.Add(vm.VpnFeedbackMessage);
                }
            };

            await vm.LoadAsync();
            var row = Assert.Single(vm.Vpns);
            Assert.Equal(vpn.Id, row.Id);

            // 1. Missing sing-box -> shows downloading notice; download failure preserves Unknown and surfaces exact ErrorMessage.
            const string downloadError = "Tải hoặc giải nén sing-box thất bại: HTTP 503.";
            checker.NextResult = new VpnCheckResult(false, null, null, null, null, null, downloadError, DateTimeOffset.UtcNow);
            checker.UpdateStatusOnFailure = false;

            await vm.CheckSingleVpnAsync(row);
            Assert.Contains("Đang tải lõi sing-box v1.11.15...", feedbackHistory);
            Assert.Contains(downloadError, vm.VpnFeedbackMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("Dead", vm.VpnFeedbackMessage, StringComparison.Ordinal);
            Assert.Equal(VpnStatus.Unknown, row.Status);
            Assert.Equal(downloadError, row.StatusTooltip);

            // 2. Binary ready, VPN unreachable -> marks Dead and surfaces ErrorMessage in both status bar and tooltip.
            engine.IsReady = true;
            const string handshakeError = "Handshake timeout.";
            checker.NextResult = new VpnCheckResult(false, null, null, null, null, null, handshakeError, DateTimeOffset.UtcNow);
            checker.UpdateStatusOnFailure = true;

            await vm.CheckSingleVpnAsync(row);
            Assert.Contains("Dead", vm.VpnFeedbackMessage, StringComparison.Ordinal);
            Assert.Contains(handshakeError, vm.VpnFeedbackMessage, StringComparison.Ordinal);
            Assert.Equal(VpnStatus.Dead, row.Status);
            Assert.Equal(handshakeError, row.StatusTooltip);

            // 3. Batch check surfaces failure ErrorMessage instead of hiding it.
            await vm.CheckAllVpnsCommand.ExecuteAsync(null);
            Assert.Contains(handshakeError, vm.VpnFeedbackMessage, StringComparison.Ordinal);
            Assert.Equal(handshakeError, row.StatusTooltip);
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

    private sealed class ConfigurableVpnChecker(IVpnProfileRepository repo) : IVpnCheckerService
    {
        public VpnCheckResult NextResult { get; set; } =
            new(false, null, null, null, null, null, "error", DateTimeOffset.UtcNow);
        public bool UpdateStatusOnFailure { get; set; }

        public Task<VpnCheckResult> CheckTunnelPortAsync(int localPort, CancellationToken cancellationToken = default) =>
            Task.FromResult(NextResult);

        public Task<VpnCheckResult> CheckVpnProfileAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default) =>
            Task.FromResult(NextResult);

        public async Task<VpnCheckResult> CheckVpnAsync(Guid vpnProfileId, CancellationToken cancellationToken = default)
        {
            if (NextResult.IsOnline || UpdateStatusOnFailure)
            {
                var vpn = await repo.GetByIdAsync(vpnProfileId, cancellationToken);
                if (vpn is not null)
                {
                    vpn.Status = NextResult.IsOnline ? VpnStatus.Live : VpnStatus.Dead;
                    await repo.UpdateAsync(vpn, cancellationToken);
                }
            }

            return NextResult;
        }
    }

    private sealed class FakeSingBoxEngine(bool isReady) : ISingBoxEngineManager
    {
        public bool IsReady { get; set; } = isReady;
        public string PinnedVersion => VpnSafetySettings.PinnedSingBoxVersion;
        public string GetCurrentRuntimeId() => "linux-x64";

        public Task<VpnBinaryStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(IsReady
                ? new VpnBinaryStatus(true, "/tmp/sing-box", "managed", PinnedVersion, false, "ready")
                : new VpnBinaryStatus(false, null, null, PinnedVersion, true, "missing"));

        public Task<VpnBinaryInstallResult> EnsureInstalledAsync(
            IProgress<VpnBinaryDownloadProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new VpnBinaryInstallResult(IsReady, IsReady ? "/tmp/sing-box" : null, false, IsReady ? "ready" : "missing"));
    }

    private sealed class StubProxyChecker : IProxyCheckerService
    {
        public Task<ProxyCheckResult> CheckAsync(ProxyServer proxy, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyCheckResult(true, 50, "1.1.1.1", "US", "America/New_York", "en-US", null, DateTimeOffset.UtcNow));
        public Task<ProxyCheckResult> CheckAndUpdateAsync(ProxyServer proxy, CancellationToken cancellationToken = default) =>
            CheckAsync(proxy, cancellationToken);
    }
}
