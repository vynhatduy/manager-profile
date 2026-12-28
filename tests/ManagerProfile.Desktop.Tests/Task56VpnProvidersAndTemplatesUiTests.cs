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

public sealed class Task56VpnProvidersAndTemplatesUiTests
{
    [Fact]
    public async Task ProxiesViewModel_InsertsTemplates_CreatesWarpOneClick_AndManagesProviders()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "vpn-ui-v11.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var proxies = new SqliteProxyRepository(factory, protector);
            var vpns = new SqliteVpnProfileRepository(factory, protector);
            var providers = new SqliteVpnProviderRepository(factory, protector);
            var groups = new SqliteGroupRepository(factory);
            var profiles = new SqliteProfileRepository(factory);

            var fakeWarp = new FakeWarpProvisioner(vpns);
            var fakeSync = new FakeProviderSyncService(providers, vpns);

            var vm = new ProxiesViewModel(
                proxies, groups, profiles, new StubProxyChecker(),
                vpnRepository: vpns,
                vpnProviderRepository: providers,
                warpProvisioner: fakeWarp,
                vpnProviderSyncService: fakeSync);

            await vm.LoadAsync();
            vm.SelectTabCommand.Execute(ProxyVaultTab.Vpns);

            // 1. Insert template in Add VPN editor.
            vm.OpenAddVpnCommand.Execute(null);
            vm.SelectedVpnTemplate = vm.VpnTemplateOptions.First(o => o.Value.Id == "vless-reality");
            vm.InsertSelectedVpnTemplateCommand.Execute(null);
            Assert.StartsWith("vless://", vm.VpnRawInput, StringComparison.OrdinalIgnoreCase);

            await vm.SaveOrImportVpnCommand.ExecuteAsync(null);
            Assert.Equal(1, vm.VpnTotalCount);

            // 2. 1-click Cloudflare WARP provisioning.
            await vm.ProvisionCloudflareWarpOneClickCommand.ExecuteAsync(null);
            Assert.Equal(2, vm.VpnTotalCount);
            Assert.Contains("Cloudflare WARP", vm.VpnFeedbackMessage, StringComparison.Ordinal);

            // 3. Add and sync Subscription provider.
            vm.ToggleVpnProvidersPanelCommand.Execute(null);
            Assert.True(vm.IsVpnProvidersPanelOpen);
            vm.NewProviderName = "Sub Test";
            vm.NewProviderSubscriptionUrl = "https://sub.example.com/list";
            await vm.AddVpnProviderCommand.ExecuteAsync(null);
            Assert.Single(vm.VpnProviders);

            await vm.SyncVpnProviderAsync(vm.VpnProviders[0]);
            Assert.Equal(3, vm.VpnTotalCount);
            Assert.Equal(1, vm.VpnProviders[0].SyncedCount);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task ProfileEditorViewModel_AutoConfigureVpnOneClick_SelectsVpnAndShowsSource()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "editor-oneclick.db")));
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

            var auto = new FakeVpnAutoConfigurator(vpns);
            var editor = new ProfileEditorViewModel(
                profiles, groups, tags, proxies, cores, extensions, settings, storage, new FingerprintGenerator(),
                vpnProfileRepository: vpns,
                vpnAutoConfigurator: auto);

            await editor.OpenForCreateAsync();
            editor.Name = "OneClick Profile";
            Assert.True(editor.IsNetworkDirect);

            await editor.AutoConfigureVpnOneClickCommand.ExecuteAsync(null);
            Assert.True(editor.IsNetworkVpn);
            Assert.NotNull(editor.SelectedVpnOption?.Value);
            Assert.Contains("Cloudflare WARP", editor.VpnCheckMessage, StringComparison.Ordinal);

            await editor.SaveAsync();
            var saved = Assert.Single(await profiles.GetAllAsync());
            Assert.Equal(ProfileNetworkMode.Vpn, saved.NetworkMode);
            Assert.Equal(editor.SelectedVpnOption!.Value, saved.VpnProfileId);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ManagerProfileT56Tests", Guid.NewGuid().ToString("N"));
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

    private sealed class FakeWarpProvisioner(IVpnProfileRepository repo) : ICloudflareWarpProvisioner
    {
        public async Task<VpnProvisionResult> ProvisionAsync(
            string? name = null, string? licenseKey = null, Guid? providerId = null, CancellationToken cancellationToken = default)
        {
            var vpn = await repo.CreateAsync(new VpnProfile
            {
                Name = name ?? "Cloudflare WARP #01",
                Protocol = VpnProtocolType.WireGuard,
                RawConfigOrUri = VpnConfigTemplates.All[0].Content,
                ServerAddress = "engage.cloudflareclient.com",
                ServerPort = 2408,
                ProviderId = providerId,
                Status = VpnStatus.Live,
            }, cancellationToken);
            return new VpnProvisionResult(true, vpn, "warp-id-1", null);
        }
    }

    private sealed class FakeProviderSyncService(IVpnProviderRepository providers, IVpnProfileRepository vpns) : IVpnProviderSyncService
    {
        public async Task<VpnProviderSyncResult> SyncProviderAsync(Guid providerId, CancellationToken cancellationToken = default)
        {
            await vpns.CreateAsync(new VpnProfile
            {
                Name = "Synced-Node-1",
                Protocol = VpnProtocolType.Trojan,
                RawConfigOrUri = "trojan://p@s.example.com:443#Synced-Node-1",
                ServerAddress = "s.example.com",
                ServerPort = 443,
                ProviderId = providerId,
                ExternalId = "ext-1",
            }, cancellationToken);

            var prov = await providers.GetByIdAsync(providerId, cancellationToken);
            if (prov is not null)
            {
                prov.SyncedCount = 1;
                prov.LastSyncedAtUtc = DateTimeOffset.UtcNow;
                prov.LastSyncStatus = "OK";
                await providers.UpdateAsync(prov, cancellationToken);
            }

            return new VpnProviderSyncResult(true, providerId, 1, 0, 0, [], "Đã đồng bộ 1 máy chủ.");
        }

        public Task<VpnProviderSyncResult> ImportProtonVpnFileAsync(string filePath, string? providerName = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<VpnProviderSyncResult> ImportProtonVpnStreamAsync(Stream stream, string fileName, string? providerName = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeVpnAutoConfigurator(IVpnProfileRepository vpns) : IVpnAutoConfigurator
    {
        public async Task<VpnAutoConfigureResult> AutoConfigureForProfileAsync(
            bool preferExistingLive = true, bool runLiveCheck = true, CancellationToken cancellationToken = default)
        {
            var vpn = await vpns.CreateAsync(new VpnProfile
            {
                Name = "Cloudflare WARP #01",
                Protocol = VpnProtocolType.WireGuard,
                RawConfigOrUri = VpnConfigTemplates.All[0].Content,
                ServerAddress = "engage.cloudflareclient.com",
                ServerPort = 2408,
                Status = VpnStatus.Live,
            }, cancellationToken);
            return new VpnAutoConfigureResult(true, vpn, true, "Đã tự tạo mới qua Cloudflare WARP: Cloudflare WARP #01", null, null);
        }
    }

    private sealed class StubProxyChecker : IProxyCheckerService
    {
        public Task<ProxyCheckResult> CheckAsync(ProxyServer proxy, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyCheckResult(true, 40, "1.1.1.1", "US", "America/New_York", "en-US", null, DateTimeOffset.UtcNow));
        public Task<ProxyCheckResult> CheckAndUpdateAsync(ProxyServer proxy, CancellationToken cancellationToken = default) =>
            CheckAsync(proxy, cancellationToken);
    }
}
