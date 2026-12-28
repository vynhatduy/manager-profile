using System.Text.RegularExpressions;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed partial class Task58AppAutoUpdaterUiTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-t58-{Guid.NewGuid():N}");

    public Task58AppAutoUpdaterUiTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task MainWindow_Banner_Shows_NavigatesAndDownloads_Dismisses_AndSkips()
    {
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(_tempRoot, "banner.db")));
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

            var updateInfo = new AppUpdateInfo(
                CurrentVersion: "1.1.0",
                LatestVersion: "1.2.0",
                TagName: "v1.2.0",
                ReleaseName: "ManagerProfile v1.2.0",
                ReleaseNotes: "Improved speed and updater",
                ReleasePageUrl: "https://github.com/vynhatduy/manager-profile/releases/tag/v1.2.0",
                PublishedAtUtc: new DateTimeOffset(2026, 12, 28, 7, 0, 0, TimeSpan.Zero),
                AssetName: "ManagerProfile-v1.2.0-linux-x64.AppImage",
                DownloadUrl: "https://example.test/app.AppImage",
                AssetSizeBytes: 2048,
                ExpectedSha256: new string('a', 64),
                PackageKind: AppUpdatePackageKind.LinuxAppImage,
                IsUpdateAvailable: true);

            var fakeUpdater = new FakeUpdateService(
                new AppUpdateCheckResult(true, updateInfo, false, null, DateTimeOffset.UtcNow),
                Path.Combine(_tempRoot, "ManagerProfile-v1.2.0-linux-x64.AppImage"));

            using var dashboard = new ProfilesDashboardViewModel(
                profiles, groups, tags, proxies, cores, extensions, storage, new StubLauncher());
            var settingsVm = new SettingsViewModel(
                settingsRepo,
                storage.ProfilesRootDirectory,
                Path.Combine(_tempRoot, "cores"),
                updateService: fakeUpdater);
            using var mainVm = new MainWindowViewModel(
                "/tmp/t.db",
                "Linux",
                settingsRepo,
                dashboard,
                settingsViewModel: settingsVm,
                appUpdateService: fakeUpdater);

            mainVm.ApplyUpdateCheckResult(fakeUpdater.CheckResult);
            Assert.True(mainVm.HasAvailableUpdate);
            Assert.True(mainVm.IsUpdateBannerVisible);
            Assert.Equal("Đã có phiên bản mới ManagerProfile v1.2.0 (hiện tại v1.1.0)", mainVm.UpdateBannerMessage);

            // Dismiss hides banner while keeping sidebar badge visible
            mainVm.DismissUpdateBannerCommand.Execute(null);
            Assert.False(mainVm.IsUpdateBannerVisible);
            Assert.True(mainVm.HasAvailableUpdate);

            // Re-applying same version respects dismissal
            mainVm.ApplyUpdateCheckResult(fakeUpdater.CheckResult);
            Assert.False(mainVm.IsUpdateBannerVisible);

            // OpenAndDownload navigates to Settings and triggers download
            await mainVm.OpenAndDownloadUpdateCommand.ExecuteAsync(null);
            Assert.Equal(NavigationSection.Settings, mainVm.SelectedSection);
            Assert.True(settingsVm.HasDownloadedUpdate);
            Assert.Equal(100d, settingsVm.DownloadProgressPercent);

            // Skip persists version and hides both banner and badge
            await mainVm.SkipAvailableUpdateCommand.ExecuteAsync(null);
            Assert.Equal("1.2.0", fakeUpdater.SkippedVersion);
            Assert.False(mainVm.HasAvailableUpdate);
            Assert.False(mainVm.IsUpdateBannerVisible);
            Assert.False(settingsVm.HasUpdateAvailable);
        }
        finally
        {
            factory.ClearPools();
        }
    }

    [Fact]
    public async Task SettingsViewModel_Check_DownloadProgress_Cancel_RestartConfirm_AndSaveSettings()
    {
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(_tempRoot, "settings.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var settingsRepo = new SqliteAppSettingsRepository(factory);

            var updateInfo = new AppUpdateInfo(
                CurrentVersion: "1.1.0",
                LatestVersion: "1.3.0",
                TagName: "v1.3.0",
                ReleaseName: "v1.3.0",
                ReleaseNotes: "Release notes line 1",
                ReleasePageUrl: "https://example.test/v130",
                PublishedAtUtc: DateTimeOffset.UtcNow,
                AssetName: "ManagerProfile-v1.3.0-linux-x64.tar.gz",
                DownloadUrl: "https://example.test/v130.tar.gz",
                AssetSizeBytes: 10 * 1024 * 1024,
                ExpectedSha256: new string('b', 64),
                PackageKind: AppUpdatePackageKind.LinuxTarGz,
                IsUpdateAvailable: true);

            var downloadedPath = Path.Combine(_tempRoot, "updates", "1.3.0", "ManagerProfile-v1.3.0-linux-x64.tar.gz");
            var fakeUpdater = new FakeUpdateService(
                new AppUpdateCheckResult(true, updateInfo, false, null, DateTimeOffset.UtcNow),
                downloadedPath);

            var shutdownCalled = false;
            string? openedFolder = null;
            var vm = new SettingsViewModel(
                settingsRepo,
                Path.Combine(_tempRoot, "profiles"),
                Path.Combine(_tempRoot, "cores"),
                updateService: fakeUpdater,
                openFolderAction: p => openedFolder = p,
                requestAppShutdownAction: () => shutdownCalled = true,
                runningWorkloadCountProvider: () => (2, 1));

            await vm.LoadAsync();
            Assert.True(vm.AutoCheckUpdatesEnabled);
            Assert.False(vm.IncludePrereleaseUpdates);
            Assert.Equal(UpdateSettings.DefaultFeedUrl, vm.UpdateFeedUrl);

            await vm.CheckForUpdatesCommand.ExecuteAsync(null);
            Assert.True(vm.HasUpdateAvailable);
            Assert.Equal("Release notes line 1", vm.UpdateReleaseNotes);

            // Download reports progress and finishes cleanly
            await vm.DownloadUpdateCommand.ExecuteAsync(null);
            Assert.True(vm.HasDownloadedUpdate);
            Assert.Equal(downloadedPath, vm.DownloadedFilePath);
            Assert.Equal(100d, vm.DownloadProgressPercent);

            vm.OpenUpdateDownloadFolderCommand.Execute(null);
            Assert.Equal(Path.GetDirectoryName(downloadedPath), openedFolder);

            // First click warns about 2 profiles and 1 phone running
            await vm.ApplyUpdateAndRestartCommand.ExecuteAsync(null);
            Assert.True(vm.IsPendingRestartConfirm);
            Assert.Contains("2 hồ sơ trình duyệt", vm.RestartWarningText, StringComparison.Ordinal);
            Assert.Contains("1 Cloud Phone", vm.RestartWarningText, StringComparison.Ordinal);
            Assert.False(shutdownCalled);

            // Second click confirms and triggers shutdown
            await vm.ApplyUpdateAndRestartCommand.ExecuteAsync(null);
            Assert.False(vm.IsPendingRestartConfirm);
            Assert.True(shutdownCalled);
            Assert.Equal(1, fakeUpdater.ApplyCallCount);

            // Cancel download path using CancelDownloadUpdateCommand -> CancellationToken
            var cancelStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fakeUpdater.WaitForCancelSignal = cancelStarted;
            var cancelTask = vm.DownloadUpdateCommand.ExecuteAsync(null);
            await cancelStarted.Task;
            Assert.True(vm.IsDownloadingUpdate);
            vm.CancelDownloadUpdateCommand.Execute(null);
            await cancelTask;
            Assert.False(vm.HasDownloadedUpdate);
            Assert.Contains("hủy", vm.UpdateActionFeedback, StringComparison.OrdinalIgnoreCase);

            // Save update settings persists update.* keys
            vm.AutoCheckUpdatesEnabled = false;
            vm.IncludePrereleaseUpdates = true;
            vm.UpdateFeedUrl = "https://mirror.example.test/releases/latest";
            await vm.SaveAsync();
            Assert.Equal("false", await settingsRepo.GetAsync(UpdateSettings.AutoCheckEnabledSettingKey));
            Assert.Equal("true", await settingsRepo.GetAsync(UpdateSettings.IncludePrereleaseSettingKey));
            Assert.Equal("https://mirror.example.test/releases/latest", await settingsRepo.GetAsync(UpdateSettings.FeedUrlSettingKey));
        }
        finally
        {
            factory.ClearPools();
        }
    }

    [Fact]
    public void MainWindow_AndSettingsView_HaveZeroHardcodedColors_AndZeroPathIcons()
    {
        var viewsDir = FindDesktopViewsDirectory();
        var regex = HardcodedColorAttributeRegex();

        foreach (var fileName in new[] { "MainWindow.axaml", "SettingsView.axaml" })
        {
            var content = File.ReadAllText(Path.Combine(viewsDir, fileName));
            Assert.DoesNotContain("<PathIcon", content, StringComparison.Ordinal);
            var match = regex.Match(content);
            Assert.False(match.Success, $"Hardcoded color found in {fileName}: {match.Value}");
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

    private static string FindDesktopViewsDirectory()
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(Task58AppAutoUpdaterUiTests).Assembly.Location)!);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "ManagerProfile.Desktop", "Views");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/ManagerProfile.Desktop/Views.");
    }

    [GeneratedRegex(@"(?:Background|Foreground|BorderBrush|Fill|Stroke)\s*=\s*""#[0-9A-Fa-f]{3,8}""")]
    private static partial Regex HardcodedColorAttributeRegex();

    private sealed class FakeUpdateService(AppUpdateCheckResult checkResult, string downloadedFilePath) : IAppUpdateService
    {
        public AppUpdateCheckResult CheckResult { get; } = checkResult;
        public string? SkippedVersion { get; private set; }
        public int ApplyCallCount { get; private set; }
        public bool SimulateCancel { get; set; }
        public TaskCompletionSource? WaitForCancelSignal { get; set; }

        public string GetCurrentVersion() => CheckResult.UpdateInfo?.CurrentVersion ?? "1.1.0";

        public Task<AppUpdateCheckResult> CheckForUpdateAsync(bool ignoreSkippedVersion = false, CancellationToken ct = default) =>
            Task.FromResult(CheckResult);

        public async Task<AppUpdateDownloadResult> DownloadUpdateAsync(
            AppUpdateInfo updateInfo,
            IProgress<AppUpdateDownloadProgress>? progress = null,
            CancellationToken ct = default)
        {
            if (WaitForCancelSignal is not null)
            {
                var signal = WaitForCancelSignal;
                WaitForCancelSignal = null;
                progress?.Report(new AppUpdateDownloadProgress(512, updateInfo.AssetSizeBytes, 5, 1024, AppUpdateDownloadStage.Downloading));
                signal.TrySetResult();
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                }
                catch (OperationCanceledException)
                {
                    progress?.Report(new AppUpdateDownloadProgress(512, updateInfo.AssetSizeBytes, 5, 0, AppUpdateDownloadStage.Cancelled));
                    return new AppUpdateDownloadResult(false, true, null, null, "Đã hủy tải bản cập nhật.");
                }
            }

            if (SimulateCancel)
            {
                progress?.Report(new AppUpdateDownloadProgress(512, updateInfo.AssetSizeBytes, 5, 0, AppUpdateDownloadStage.Cancelled));
                return new AppUpdateDownloadResult(false, true, null, null, "Đã hủy tải bản cập nhật.");
            }

            progress?.Report(new AppUpdateDownloadProgress(1024, updateInfo.AssetSizeBytes, 50, 2_500_000, AppUpdateDownloadStage.Downloading));
            progress?.Report(new AppUpdateDownloadProgress(updateInfo.AssetSizeBytes, updateInfo.AssetSizeBytes, 100, 0, AppUpdateDownloadStage.VerifyingChecksum));
            progress?.Report(new AppUpdateDownloadProgress(updateInfo.AssetSizeBytes, updateInfo.AssetSizeBytes, 100, 0, AppUpdateDownloadStage.Ready));
            return new AppUpdateDownloadResult(true, false, downloadedFilePath, updateInfo.ExpectedSha256, null);
        }

        public Task<AppUpdateApplyResult> PrepareAndLaunchUpdateAsync(AppUpdateInfo updateInfo, string path, CancellationToken ct = default)
        {
            ApplyCallCount++;
            return Task.FromResult(new AppUpdateApplyResult(true, true, "Đã chuẩn bị cập nhật.", null));
        }

        public Task SkipVersionAsync(string version, CancellationToken ct = default)
        {
            SkippedVersion = version;
            return Task.CompletedTask;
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
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(false);
        public Task StopAllAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
