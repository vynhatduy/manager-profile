using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Automation;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Diagnostics;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed class Task54Wave3UiTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-t54-{Guid.NewGuid():N}");

    public Task54Wave3UiTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task AutomationViewModel_BatchRunner_SelectsMultiple_StreamsAndFiltersLogs()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(_tempRoot, "auto.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var profiles = new SqliteProfileRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var jobs = new SqliteScheduledJobRepository(factory);
            var settings = new SqliteAppSettingsRepository(factory);
            var nodes = new SqliteAppSettingsRemoteNodeRepository(settings);

            var p1 = await profiles.CreateAsync(new Profile { Name = "Bot One", BrowserEngine = BrowserEngineType.Chrome, UserDataDir = Path.Combine(_tempRoot, "p1"), FingerprintSeed = "s1" });
            var p2 = await profiles.CreateAsync(new Profile { Name = "Bot Two", BrowserEngine = BrowserEngineType.Chrome, UserDataDir = Path.Combine(_tempRoot, "p2"), FingerprintSeed = "s2" });

            var runner = new BatchAutomationRunner(profiles, browserLauncher: null);
            using var vm = new AutomationViewModel(
                jobs,
                groups,
                new StubScheduler(),
                nodes,
                new StubNodeClient(),
                profileRepository: profiles,
                batchRunner: runner);

            await vm.LoadAsync();
            Assert.Equal(2, vm.BatchProfileItems.Count);
            vm.SelectAllBatchProfilesCommand.Execute(null);
            vm.BatchExecutablePath = "/bin/sh";
            vm.BatchArgumentsTemplate = "-c \"echo HELLO_{profile_id}\"";
            vm.BatchAutoStartAndStop = false;
            vm.BatchMaxConcurrency = 2;

            await vm.RunBatchCommand.ExecuteAsync(null);
            Assert.Equal(2, vm.BatchProgressItems.Count);
            Assert.All(vm.BatchProgressItems, item => Assert.Equal("Thành công", item.StatusLabel));
            Assert.Contains($"HELLO_{p1.Id}", vm.BatchLiveLogText, StringComparison.Ordinal);
            Assert.Contains($"HELLO_{p2.Id}", vm.BatchLiveLogText, StringComparison.Ordinal);

            // Filter log to p1 only
            vm.SelectedBatchLogFilter = vm.BatchLogFilterOptions.Single(o => o.Value == p1.Id);
            Assert.Contains($"HELLO_{p1.Id}", vm.BatchLiveLogText, StringComparison.Ordinal);
            Assert.DoesNotContain($"HELLO_{p2.Id}", vm.BatchLiveLogText, StringComparison.Ordinal);

            vm.ClearBatchLogsCommand.Execute(null);
            Assert.Equal(string.Empty, vm.BatchLiveLogText);
        }
        finally
        {
            factory.ClearPools();
        }
    }

    [Fact]
    public async Task Settings_AndMainWindow_SupportDiagnostics_StaleLocks_AndUpdateBadge()
    {
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(_tempRoot, "diag.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var profiles = new SqliteProfileRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var tags = new SqliteTagRepository(factory);
            var proxies = new SqliteProxyRepository(factory);
            var cores = new SqliteBrowserCoreRepository(factory);
            var extensions = new SqliteExtensionRepository(factory);
            var settingsRepo = new SqliteAppSettingsRepository(factory);
            var storage = new ProfileStorageService(new ProfileStoragePathProvider(Path.Combine(_tempRoot, "profiles")), profiles, extensions);

            var pId = Guid.NewGuid();
            var pDir = await storage.CreateUserDataDirectoryAsync(pId, BrowserEngineType.Chrome);
            await profiles.CreateAsync(new Profile { Id = pId, Name = "Stale", BrowserEngine = BrowserEngineType.Chrome, UserDataDir = pDir, FingerprintSeed = "x" });
            var lockFile = Path.Combine(pDir, "SingletonCookie");
            await File.WriteAllTextAsync(lockFile, "cookie-lock");

            var crashLogPath = Path.Combine(_tempRoot, "crash.log");
            await File.WriteAllTextAsync(crashLogPath, "sample crash line");

            var diag = new DiagnosticsService(profiles, storage, browserLauncher: null, crashLogPath: crashLogPath);
            var updateInfo = new AppUpdateInfo(
                CurrentVersion: "1.0.0",
                LatestVersion: "1.3.0",
                TagName: "v1.3.0",
                ReleaseName: "v1.3.0",
                ReleaseNotes: "Notes",
                ReleasePageUrl: "https://github.com/vynhatduy/manager-profile/releases/tag/v1.3.0",
                PublishedAtUtc: DateTimeOffset.UtcNow,
                AssetName: null,
                DownloadUrl: null,
                AssetSizeBytes: 0,
                ExpectedSha256: null,
                PackageKind: null,
                IsUpdateAvailable: true);
            var updater = new StubUpdater(new AppUpdateCheckResult(
                Succeeded: true,
                UpdateInfo: updateInfo,
                IsSkipped: false,
                ErrorMessage: null,
                CheckedAtUtc: DateTimeOffset.UtcNow));

            using var dashboard = new ProfilesDashboardViewModel(
                profiles, groups, tags, proxies, cores, extensions, storage, new StubLauncher());
            using var mainVm = new MainWindowViewModel("/tmp/t.db", "Linux", settingsRepo, dashboard);

            string? copied = null;
            string? openedUrl = null;
            var settingsVm = new SettingsViewModel(
                settingsRepo,
                storage.ProfilesRootDirectory,
                Path.Combine(_tempRoot, "cores"),
                clipboardWriter: t => { copied = t; return Task.FromResult(true); },
                diagnosticsService: diag,
                updateService: updater,
                apiStatusProvider: () => "API: 127.0.0.1:19995",
                openUrlAction: u => openedUrl = u,
                onUpdateCheckCompleted: mainVm.ApplyUpdateCheckResult);

            await settingsVm.LoadAsync();
            Assert.True(settingsVm.AutoCheckUpdatesEnabled);
            await settingsVm.CheckForUpdatesCommand.ExecuteAsync(null);
            Assert.True(settingsVm.HasUpdateAvailable);
            Assert.True(mainVm.HasAvailableUpdate);
            Assert.Equal("Có bản mới v1.3.0", mainVm.UpdateBadgeText);

            settingsVm.OpenUpdateDownloadCommand.Execute(null);
            Assert.Equal("https://github.com/vynhatduy/manager-profile/releases/tag/v1.3.0", openedUrl);

            settingsVm.AutoCheckUpdatesEnabled = false;
            settingsVm.UpdateFeedUrl = "https://custom.example.test/releases/latest";
            await settingsVm.SaveAsync();
            Assert.Equal("false", await settingsRepo.GetAsync(UpdateSettings.AutoCheckEnabledSettingKey));
            Assert.Equal("https://custom.example.test/releases/latest", await settingsRepo.GetAsync(UpdateSettings.FeedUrlSettingKey));

            await settingsVm.RefreshDiagnosticsCommand.ExecuteAsync(null);
            Assert.Contains("sample crash line", settingsVm.CrashLogText, StringComparison.Ordinal);
            await settingsVm.CopyDiagnosticsReportCommand.ExecuteAsync(null);
            Assert.Contains("sample crash line", copied, StringComparison.Ordinal);

            await settingsVm.ScanAndCleanStaleLocksCommand.ExecuteAsync(null);
            Assert.False(File.Exists(lockFile));
            Assert.Contains("1 tệp khóa", settingsVm.StaleLockSummaryText, StringComparison.Ordinal);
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

    private sealed class StubUpdater(AppUpdateCheckResult result) : IAppUpdateService
    {
        public string GetCurrentVersion() => "1.0.0";
        public Task<AppUpdateCheckResult> CheckForUpdateAsync(bool ignoreSkippedVersion = false, CancellationToken ct = default) =>
            Task.FromResult(result);
        public Task<AppUpdateDownloadResult> DownloadUpdateAsync(AppUpdateInfo updateInfo, IProgress<AppUpdateDownloadProgress>? progress = null, CancellationToken ct = default) =>
            Task.FromResult(new AppUpdateDownloadResult(false, false, null, null, "Not implemented"));
        public Task<AppUpdateApplyResult> PrepareAndLaunchUpdateAsync(AppUpdateInfo updateInfo, string downloadedFilePath, CancellationToken ct = default) =>
            Task.FromResult(new AppUpdateApplyResult(false, false, string.Empty, "Not implemented"));
        public Task SkipVersionAsync(string version, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubScheduler : IAutomationSchedulerService
    {
        public event EventHandler<JobCompletedEventArgs>? JobCompleted
        {
            add { }
            remove { }
        }
        public bool IsRunning => false;
        public void Start() { }
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<JobExecutionLog> RunJobNowAsync(Guid jobId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task TickAsync(DateTimeOffset utcNow, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubNodeClient : IRemoteNodeClient
    {
        public Task<RemoteNodeHealthResult> CheckHealthAsync(RemoteNode node, CancellationToken ct = default) =>
            Task.FromResult(new RemoteNodeHealthResult(true, "ok"));
        public Task<(bool Success, string Message, IReadOnlyList<RemoteProfileSummary> Profiles, int StatusCode)> ListProfilesAsync(RemoteNode node, CancellationToken ct = default) =>
            Task.FromResult((true, "ok", (IReadOnlyList<RemoteProfileSummary>)[], 200));
        public Task<RemoteActionResult> StartProfileAsync(RemoteNode node, Guid profileId, bool headless = true, CancellationToken ct = default) =>
            Task.FromResult(new RemoteActionResult(true, "ok"));
        public Task<RemoteActionResult> StopProfileAsync(RemoteNode node, Guid profileId, CancellationToken ct = default) =>
            Task.FromResult(new RemoteActionResult(true, "ok"));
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
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(false);
        public Task StopAllAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
