using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed class Task52SecurityAndProxyUiTests
{
    [Fact]
    public async Task SettingsViewModel_ManagesApiKey_KillSwitch_CoresDir_AndCloudEncryption()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "settings.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var settingsRepo = new SqliteAppSettingsRepository(factory);

            string? updatedCoresDir = null;
            bool? updatedRequireAuth = null;
            string? updatedApiKey = null;
            string? copiedText = null;

            var vm = new SettingsViewModel(
                settingsRepo,
                Path.Combine(tempDir, "profiles"),
                Path.Combine(tempDir, "cores"),
                cloudSyncService: new StubCloudSyncService(),
                onCoresDirectoryChanged: dir => updatedCoresDir = dir,
                onApiAuthChanged: (req, key) =>
                {
                    updatedRequireAuth = req;
                    updatedApiKey = key;
                },
                clipboardWriter: text =>
                {
                    copiedText = text;
                    return Task.FromResult(true);
                });

            await vm.LoadAsync();
            Assert.True(vm.ProxyKillSwitchEnabled); // default true
            Assert.False(vm.ApiRequireAuth);
            Assert.False(vm.IsApiKeyVisible);
            Assert.Equal('•', vm.ApiKeyPasswordChar);

            // Turning on API auth without key disables Save with inline Vietnamese error.
            vm.ApiRequireAuth = true;
            Assert.True(vm.HasApiKeyError);
            Assert.False(vm.CanSave);

            // Generate key -> valid 256-bit Base64Url key, toggle visibility, copy.
            vm.GenerateApiKey();
            Assert.True(vm.ApiKey.Length >= 40);
            Assert.True(vm.IsApiKeyVisible);
            Assert.Equal('\0', vm.ApiKeyPasswordChar);
            Assert.False(vm.HasApiKeyError);
            Assert.True(vm.CanSave);

            await vm.CopyApiKeyAsync();
            Assert.Equal(vm.ApiKey, copiedText);

            vm.ToggleApiKeyVisibility();
            Assert.False(vm.IsApiKeyVisible);
            Assert.Equal('•', vm.ApiKeyPasswordChar);

            // Cloud Sync E2E encryption validation.
            vm.CloudEnabled = true;
            vm.S3Endpoint = "https://s3.example.com";
            vm.S3Bucket = "mp-bucket";
            vm.S3AccessKeyId = "ak";
            vm.S3SecretAccessKey = "sk";
            vm.CloudEnableClientEncryption = true;
            Assert.True(vm.HasCloudEncryptionPassphraseError);
            Assert.False(vm.CanSave);
            vm.CloudEncryptionPassphrase = "strong-e2e-passphrase";
            Assert.False(vm.HasCloudEncryptionPassphraseError);
            Assert.True(vm.CanSave);

            // Cores directory + Kill-switch toggle saved and callbacks invoked immediately.
            var newCoresDir = Path.Combine(tempDir, "custom-cores");
            vm.CoresDirectory = newCoresDir;
            vm.ProxyKillSwitchEnabled = false;
            await vm.SaveAsync();

            Assert.Equal(newCoresDir, updatedCoresDir);
            Assert.Equal(true, updatedRequireAuth);
            Assert.Equal(vm.ApiKey, updatedApiKey);
            Assert.Equal("false", await settingsRepo.GetAsync(SettingsViewModel.ProxyKillSwitchEnabledKey));
            Assert.Equal("true", await settingsRepo.GetAsync(SettingsViewModel.ApiRequireAuthKey));
            Assert.Equal(vm.ApiKey, await settingsRepo.GetAsync(SettingsViewModel.ApiKeyKey));
            Assert.Equal(newCoresDir, await settingsRepo.GetAsync(SettingsViewModel.CoresDirKey));
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task ProxiesViewModel_AndDashboard_SupportRotateIpUrl_AndRotateCommand()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "proxies.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var proxies = new SqliteProxyRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var tags = new SqliteTagRepository(factory);
            var profiles = new SqliteProfileRepository(factory);
            var cores = new SqliteBrowserCoreRepository(factory);
            var extensions = new SqliteExtensionRepository(factory);
            var storage = new ProfileStorageService(new ProfileStoragePathProvider(Path.Combine(tempDir, "profiles")), profiles, extensions);

            var proxy = await proxies.CreateAsync(new ProxyServer
            {
                ProxyType = ProxyType.Http,
                Host = "1.2.3.4",
                Port = 8080,
            });
            var profile = await profiles.CreateAsync(new Profile
            {
                Name = "Rotating Profile",
                BrowserEngine = BrowserEngineType.Chrome,
                ProxyId = proxy.Id,
                UserDataDir = Path.Combine(tempDir, "ud"),
                FingerprintSeed = "rot-seed",
            });

            var checker = new StubRotateChecker(proxies);
            var proxiesVm = new ProxiesViewModel(proxies, groups, profiles, checker);
            await proxiesVm.LoadAsync();

            var row = Assert.Single(proxiesVm.Proxies);
            Assert.False(row.HasRotateUrl);
            Assert.False(row.CanRotate);

            // Selecting row lets user save valid RotateIpUrl and blocks invalid URL.
            proxiesVm.SelectedProxy = row;
            proxiesVm.EditRotateIpUrl = "ftp://invalid";
            Assert.True(proxiesVm.HasEditRotateIpUrlError);
            Assert.False(proxiesVm.CanSaveRotateUrl);

            proxiesVm.EditRotateIpUrl = "https://rotate.example.com/ip?k=1";
            Assert.False(proxiesVm.HasEditRotateIpUrlError);
            Assert.True(proxiesVm.CanSaveRotateUrl);
            await proxiesVm.SaveRotateIpUrlAsync();

            Assert.True(row.HasRotateUrl);
            Assert.True(row.CanRotate);

            await proxiesVm.RotateProxyAsync(row);
            Assert.Equal("198.51.100.88", row.ExitIp);
            Assert.Equal(ProxyStatus.Online, row.Status);
            Assert.Contains("198.51.100.88", proxiesVm.FeedbackMessage, StringComparison.Ordinal);

            // Dashboard exposes HasProxyRotateUrl and RotateProxyCommand.
            var dashboard = new ProfilesDashboardViewModel(
                profiles, groups, tags, proxies, cores, extensions, storage, new StubLauncher(),
                proxyChecker: checker);
            await dashboard.LoadAsync();

            var profileRow = Assert.Single(dashboard.PagedProfiles);
            Assert.Equal(profile.Id, profileRow.Id);
            Assert.True(profileRow.HasProxyRotateUrl);
            Assert.True(profileRow.RotateProxyCommand.CanExecute(null));

            await dashboard.RotateProfileProxyAsync(profileRow);
            Assert.Contains("198.51.100.88", dashboard.FeedbackMessage, StringComparison.Ordinal);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ManagerProfileT52Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupTempDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class StubCloudSyncService : ICloudSyncService
    {
        private CloudSyncSettings _saved = new();
        public Task<CloudSyncSettings> LoadSettingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(_saved.Clone());
        public Task SaveSettingsAsync(CloudSyncSettings settings, CancellationToken cancellationToken = default)
        {
            _saved = settings.Clone();
            return Task.CompletedTask;
        }
        public Task<CloudConnectionTestResult> TestConnectionAsync(CloudSyncSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CloudConnectionTestResult(true, "ok"));
        public Task<CloudSyncOperationResult> PushProfileAsync(Guid profileId, bool forceUnlock = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CloudSyncOperationResult(true, profileId, "ok"));
        public Task<CloudSyncOperationResult> PullProfileAsync(Guid profileId, bool forceUnlock = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CloudSyncOperationResult(true, profileId, "ok"));
        public Task<CloudSyncOperationResult> ForceUnlockAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CloudSyncOperationResult(true, profileId, "ok"));
        public Task<ProfileSyncStatus> GetSyncStatusAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProfileSyncStatus(profileId, ProfileCloudSyncState.NotConfigured));
        public Task<IReadOnlyDictionary<Guid, ProfileSyncStatus>> GetSyncStatusesAsync(IEnumerable<Guid> profileIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, ProfileSyncStatus>>(new Dictionary<Guid, ProfileSyncStatus>());
        public Task ReleaseOwnedLocksAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubRotateChecker(IProxyRepository repo) : IProxyCheckerService
    {
        public Task<ProxyCheckResult> CheckAsync(ProxyServer proxy, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyCheckResult(true, 55, "198.51.100.88", "SG", "Asia/Singapore", "en-SG", null, DateTimeOffset.UtcNow));

        public async Task<ProxyCheckResult> CheckAndUpdateAsync(ProxyServer proxy, CancellationToken cancellationToken = default)
        {
            var res = await CheckAsync(proxy, cancellationToken);
            proxy.Status = ProxyStatus.Online;
            proxy.LastIp = res.ExitIp;
            proxy.CountryCode = res.CountryCode;
            proxy.Timezone = res.Timezone;
            proxy.Locale = res.Locale;
            proxy.LatencyMs = res.LatencyMs;
            proxy.LastCheckedAt = res.CheckedAt;
            await repo.UpdateAsync(proxy, cancellationToken);
            return res;
        }

        public async Task<ProxyRotateResult> RotateIpAsync(Guid proxyId, CancellationToken cancellationToken = default)
        {
            var proxy = await repo.GetByIdAsync(proxyId, cancellationToken);
            proxy!.LastRotatedAtUtc = DateTimeOffset.UtcNow;
            var check = await CheckAndUpdateAsync(proxy, cancellationToken);
            return new ProxyRotateResult(true, proxyId, "rotated", check, null, proxy.LastRotatedAtUtc.Value);
        }
    }

    private sealed class StubLauncher : IBrowserLauncher
    {
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped
        {
            add { }
            remove { }
        }
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => [];
        public IBrowserLaunchSession? GetSession(Guid profileId) => null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task StopAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
