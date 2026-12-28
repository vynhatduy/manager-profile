using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Profiles;
using ManagerProfile.Infrastructure.Proxies;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed class Task53BulkOpsTrashAndCacheUiTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-t53-{Guid.NewGuid():N}");

    public Task53BulkOpsTrashAndCacheUiTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task Dashboard_TrashTab_Restore_EmptyTrash_CacheClean_AutoAssign_BulkTransfer_AndCookies()
    {
        var dbPath = Path.Combine(_tempRoot, "dash.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var profiles = new SqliteProfileRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var tags = new SqliteTagRepository(factory);
            var proxies = new SqliteProxyRepository(factory);
            var cores = new SqliteBrowserCoreRepository(factory);
            var extensions = new SqliteExtensionRepository(factory);
            var settings = new SqliteAppSettingsRepository(factory);
            var storage = new ProfileStorageService(
                new ProfileStoragePathProvider(Path.Combine(_tempRoot, "profiles")),
                profiles,
                extensions);
            var fpGen = new FingerprintGenerator();
            var launcher = new StubLauncher();
            var bulkTransfer = new ProfileBulkTransferService(profiles, groups, tags, proxies, storage, fpGen, cores);
            var cacheCleaner = new ProfileCacheCleanerService(profiles, storage, launcher);
            var autoAssign = new ProxyAutoAssignService(profiles, proxies);

            var proxy = await proxies.CreateAsync(new ProxyServer
            {
                ProxyType = ProxyType.Http,
                Host = "198.51.100.1",
                Port = 8080,
                Status = ProxyStatus.Online,
            });

            var p1Id = Guid.NewGuid();
            var p1Dir = await storage.CreateUserDataDirectoryAsync(p1Id, BrowserEngineType.Chrome);
            var p1 = await profiles.CreateAsync(new Profile
            {
                Id = p1Id,
                Name = "Alpha Shop",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = p1Dir,
                FingerprintSeed = "seed-a",
            });
            var cacheFile = Path.Combine(p1Dir, "Default", "Cache", "blob.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
            await File.WriteAllBytesAsync(cacheFile, new byte[4096]);

            var importCsvPath = Path.Combine(_tempRoot, "import.csv");
            await File.WriteAllTextAsync(importCsvPath, "profile_name,browser,os,group,notes\nBeta Shop,edge,linux,Imported,hello");
            var exportJsonPath = Path.Combine(_tempRoot, "export.json");
            var cookieInPath = Path.Combine(_tempRoot, "cookies-in.json");
            await File.WriteAllTextAsync(cookieInPath, "[{\"domain\":\".example.com\",\"name\":\"sid\",\"value\":\"abc\"}]");
            var cookieOutPath = Path.Combine(_tempRoot, "cookies-out.json");
            var cookieBatchDir = Path.Combine(_tempRoot, "cookies-batch");

            var dashboard = new ProfilesDashboardViewModel(
                profiles,
                groups,
                tags,
                proxies,
                cores,
                extensions,
                storage,
                launcher,
                settingsRepository: settings,
                fingerprintGenerator: fpGen,
                bulkTransfer: bulkTransfer,
                cacheCleaner: cacheCleaner,
                proxyAutoAssign: autoAssign,
                bulkImportFilePicker: () => Task.FromResult<string?>(importCsvPath),
                bulkExportFilePicker: (_, _) => Task.FromResult<string?>(exportJsonPath),
                cookieOpenFilePicker: () => Task.FromResult<string?>(cookieInPath),
                cookieSaveFilePicker: _ => Task.FromResult<string?>(cookieOutPath),
                folderPicker: () => Task.FromResult<string?>(cookieBatchDir));

            await dashboard.LoadAsync();
            Assert.Equal(1, dashboard.TotalCount);
            Assert.Equal("Thùng rác (0)", dashboard.TrashTabLabel);

            // 1. Import CSV
            await dashboard.ImportProfilesCommand.ExecuteAsync(null);
            Assert.Equal(2, dashboard.TotalCount);
            Assert.Contains("1/1", dashboard.FeedbackMessage, StringComparison.Ordinal);

            // 2. Single-row Cache Clean
            var alphaRow = dashboard.FilteredProfiles.Single(r => r.Id == p1.Id);
            await dashboard.CleanProfileCacheAsync(alphaRow);
            Assert.False(File.Exists(cacheFile));
            Assert.Contains("4.0 KB", dashboard.FeedbackMessage, StringComparison.Ordinal);

            // 3. Single-row Cookie Import & Export (blocked when running)
            await dashboard.ImportProfileCookiesAsync(alphaRow);
            Assert.Contains("1 cookie", dashboard.FeedbackMessage, StringComparison.Ordinal);
            await dashboard.ExportProfileCookiesAsync(alphaRow);
            Assert.True(File.Exists(cookieOutPath));

            launcher.SetRunning(alphaRow.Id, true);
            alphaRow.Status = ProfileStatus.Running;
            await dashboard.ImportProfileCookiesAsync(alphaRow);
            Assert.Contains("Vui lòng dừng", dashboard.FeedbackMessage, StringComparison.Ordinal);
            launcher.SetRunning(alphaRow.Id, false);
            alphaRow.Status = ProfileStatus.Stopped;

            // 4. Bulk Export Cookies to folder (<safe_name>_<shortId>.json)
            alphaRow.IsSelected = true;
            await dashboard.ExportSelectedCookiesBatchCommand.ExecuteAsync(null);
            var expectedFile = Path.Combine(cookieBatchDir, SafeFileNameHelper.BuildCookieFileName(alphaRow.Name, alphaRow.Id, ".json"));
            Assert.True(File.Exists(expectedFile));

            // 5. Bulk Export JSON with Cookies
            await dashboard.ExportProfilesJsonWithCookiesCommand.ExecuteAsync(null);
            Assert.True(File.Exists(exportJsonPath));
            var jsonText = await File.ReadAllTextAsync(exportJsonPath);
            Assert.Contains("Alpha Shop", jsonText, StringComparison.Ordinal);
            Assert.Contains("abc", jsonText, StringComparison.Ordinal);

            // 6. Auto-Assign Proxy (UnusedOnly)
            await dashboard.AutoAssignUnusedProxiesCommand.ExecuteAsync(null);
            Assert.Equal(proxy.Id, (await profiles.GetByIdAsync(p1.Id))!.ProxyId);

            // 7. Trash tab: Soft delete -> switch tab -> Restore -> Soft delete -> Empty Trash
            alphaRow = dashboard.FilteredProfiles.Single(r => r.Id == p1.Id);
            dashboard.RequestDeleteSingle(alphaRow);
            await dashboard.ConfirmDeleteSelectedCommand.ExecuteAsync(null);
            Assert.Equal(1, dashboard.TotalCount);
            Assert.Equal(1, dashboard.TrashCount);
            Assert.Equal("Thùng rác (1)", dashboard.TrashTabLabel);
            Assert.True(Directory.Exists(p1Dir));

            dashboard.SelectQuickTab(DashboardQuickTab.Trash);
            Assert.True(dashboard.IsTabTrash);
            var trashedRow = Assert.Single(dashboard.FilteredProfiles);
            Assert.True(trashedRow.IsTrashed);
            Assert.False(trashedRow.ToggleCommand.CanExecute(null));
            Assert.True(trashedRow.RestoreCommand.CanExecute(null));
            await dashboard.RestoreProfileAsync(trashedRow);
            Assert.Equal(0, dashboard.TrashCount);
            Assert.Equal(2, dashboard.TotalCount);

            dashboard.SelectQuickTab(DashboardQuickTab.All);
            dashboard.RequestDeleteSingle(dashboard.FilteredProfiles.Single(r => r.Id == p1.Id));
            await dashboard.ConfirmDeleteSelectedCommand.ExecuteAsync(null);
            dashboard.SelectQuickTab(DashboardQuickTab.Trash);
            dashboard.RequestEmptyTrashCommand.Execute(null);
            await dashboard.ConfirmDeleteSelectedCommand.ExecuteAsync(null);
            Assert.Equal(0, dashboard.TrashCount);
            Assert.True(dashboard.ShowEmptyTrashState);
            Assert.False(Directory.Exists(p1Dir));
        }
        finally
        {
            factory.ClearPools();
        }
    }

    [Fact]
    public async Task Settings_AndProxies_SupportTrashRetention_GlobalCacheClean_AndAutoAssign()
    {
        var dbPath = Path.Combine(_tempRoot, "settings-proxies.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var settingsRepo = new SqliteAppSettingsRepository(factory);
            var profiles = new SqliteProfileRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var proxies = new SqliteProxyRepository(factory);
            var extensions = new SqliteExtensionRepository(factory);
            var storage = new ProfileStorageService(
                new ProfileStoragePathProvider(Path.Combine(_tempRoot, "sp-profiles")),
                profiles,
                extensions);
            var cacheCleaner = new ProfileCacheCleanerService(profiles, storage);
            var autoAssign = new ProxyAutoAssignService(profiles, proxies);

            var pId = Guid.NewGuid();
            var pDir = await storage.CreateUserDataDirectoryAsync(pId, BrowserEngineType.Chrome);
            await profiles.CreateAsync(new Profile
            {
                Id = pId,
                Name = "CleanMe",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = pDir,
                FingerprintSeed = "c1",
            });
            var gpuCache = Path.Combine(pDir, "Default", "GPUCache", "data_0");
            Directory.CreateDirectory(Path.GetDirectoryName(gpuCache)!);
            await File.WriteAllBytesAsync(gpuCache, new byte[2048]);

            var settingsVm = new SettingsViewModel(
                settingsRepo,
                storage.ProfilesRootDirectory,
                Path.Combine(_tempRoot, "cores"),
                cacheCleaner: cacheCleaner);
            await settingsVm.LoadAsync();
            Assert.Equal(30, settingsVm.TrashRetentionDays);
            settingsVm.TrashRetentionDays = 7;
            await settingsVm.SaveAsync();
            Assert.Equal("7", await settingsRepo.GetAsync(TrashSettings.RetentionDaysSettingKey));

            await settingsVm.CleanAllCachesCommand.ExecuteAsync(null);
            Assert.False(File.Exists(gpuCache));
            Assert.Contains("2.0 KB", settingsVm.CacheCleanFeedback, StringComparison.Ordinal);

            await proxies.CreateAsync(new ProxyServer
            {
                ProxyType = ProxyType.Http,
                Host = "203.0.113.20",
                Port = 8080,
                Status = ProxyStatus.Online,
            });
            var proxiesVm = new ProxiesViewModel(
                proxies, groups, profiles, new DummyProxyChecker(), proxyAutoAssign: autoAssign);
            await proxiesVm.LoadAsync();
            await proxiesVm.AutoAssignCommand.ExecuteAsync(null);
            Assert.Contains("đã gắn 1", proxiesVm.FeedbackMessage, StringComparison.Ordinal);
        }
        finally
        {
            factory.ClearPools();
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class DummyProxyChecker : IProxyCheckerService
    {
        public Task<ProxyCheckResult> CheckAsync(ProxyServer proxy, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<ProxyCheckResult> CheckAndUpdateAsync(ProxyServer proxy, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubLauncher : IBrowserLauncher
    {
        private readonly HashSet<Guid> _running = [];
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped
        {
            add { }
            remove { }
        }
        public void SetRunning(Guid id, bool running)
        {
            if (running) _running.Add(id);
            else _running.Remove(id);
        }
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => [];
        public IBrowserLaunchSession? GetSession(Guid profileId) =>
            _running.Contains(profileId) ? new FakeSession(profileId) : null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_running.Remove(profileId));
        public Task StopAllAsync(CancellationToken cancellationToken = default)
        {
            _running.Clear();
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private sealed class FakeSession(Guid id) : IBrowserLaunchSession
        {
            public Guid ProfileId { get; } = id;
            public BrowserEngineType EngineType => BrowserEngineType.Chrome;
            public int ProcessId => 100;
            public int RemoteDebuggingPort => 9222;
            public string WebSocketDebuggerUrl => "ws://127.0.0.1:9222/fake";
            public int? LocalProxyPort => null;
            public string UserDataDir => string.Empty;
            public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
            public bool IsRunning => true;
            public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
