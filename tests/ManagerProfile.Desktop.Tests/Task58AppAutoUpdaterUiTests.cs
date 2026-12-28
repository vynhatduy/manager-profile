using System.Text.RegularExpressions;
using System.Xml.Linq;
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
    public async Task BannerDownload_StartsImmediatelyWithoutTabSwitch_DeduplicatesDownloads_AndTracksBottomBarStates()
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

            var totalBytes = 10L * 1024 * 1024;
            var updateInfo = CreateUpdateInfo("1.1.0", "1.2.0", totalBytes, AppUpdatePackageKind.LinuxAppImage);
            var downloadedPath = Path.Combine(_tempRoot, "ManagerProfile-v1.2.0-linux-x64.AppImage");
            var fakeUpdater = new FakeUpdateService(
                new AppUpdateCheckResult(true, updateInfo, false, null, DateTimeOffset.UtcNow),
                downloadedPath)
            {
                ManualProgressGate = true,
            };

            var shutdownCount = 0;
            var updateState = new AppUpdateStateViewModel(
                fakeUpdater,
                requestAppShutdownAction: () => shutdownCount++)
            {
                AutoApplyAfterDownload = false,
            };
            using var dashboard = new ProfilesDashboardViewModel(
                profiles, groups, tags, proxies, cores, extensions, storage, new StubLauncher());
            var settingsVm = new SettingsViewModel(
                settingsRepo,
                storage.ProfilesRootDirectory,
                Path.Combine(_tempRoot, "cores"),
                updateService: fakeUpdater,
                updateState: updateState);
            using var mainVm = new MainWindowViewModel(
                "/tmp/t.db",
                "Linux",
                settingsRepo,
                dashboard,
                settingsViewModel: settingsVm,
                updateState: updateState);

            Assert.Same(mainVm.UpdateState, settingsVm.UpdateState);
            Assert.False(updateState.IsBottomBarVisible);
            Assert.Equal("v1.1.0", mainVm.AppVersionBadge);
            mainVm.ApplyStartupStatus(11, isDarkTheme: false, apiUrl: "http://127.0.0.1:19995", apiPort: 19995, apiError: null);
            Assert.Contains("ManagerProfile v1.1.0", mainVm.StatusMessage, StringComparison.Ordinal);

            mainVm.ApplyUpdateCheckResult(fakeUpdater.CheckResult);
            Assert.True(mainVm.HasAvailableUpdate);
            Assert.True(mainVm.IsUpdateBannerVisible);
            Assert.Equal("Đã có phiên bản mới ManagerProfile v1.2.0 (hiện tại v1.1.0)", mainVm.UpdateBannerMessage);
            Assert.Equal("Có bản mới v1.2.0", mainVm.UpdateBadgeText);

            // Start download directly from banner: stays on Profiles tab, hides top banner, shows bottom bar.
            var downloadTask1 = mainVm.OpenAndDownloadUpdateCommand.ExecuteAsync(null);
            await fakeUpdater.DownloadEntered.Task;
            Assert.Equal(NavigationSection.Profiles, mainVm.SelectedSection);
            Assert.False(mainVm.IsUpdateBannerVisible);
            Assert.True(updateState.IsBottomBarVisible);
            Assert.True(updateState.IsDownloading);
            Assert.True(updateState.CanCancelDownload);
            Assert.Contains("Đang tải bản cập nhật v1.2.0", updateState.BottomBarMessage, StringComparison.Ordinal);

            // Concurrent click from SettingsView must NOT start a second download.
            var downloadTask2 = settingsVm.DownloadUpdateCommand.ExecuteAsync(null);
            Assert.Equal(1, fakeUpdater.DownloadCallCount);

            // Report indeterminate download when TotalBytes <= 0.
            fakeUpdater.EmitProgress(new AppUpdateDownloadProgress(512 * 1024, 0, 0, 1_500_000, AppUpdateDownloadStage.Downloading));
            Assert.True(updateState.IsProgressIndeterminate);
            Assert.Contains("MB", updateState.DownloadMetricsText, StringComparison.Ordinal);

            // Report determinate download metrics.
            fakeUpdater.EmitProgress(new AppUpdateDownloadProgress(totalBytes / 2, totalBytes, 50, 2_500_000, AppUpdateDownloadStage.Downloading));
            Assert.False(updateState.IsProgressIndeterminate);
            Assert.Equal(50d, settingsVm.DownloadProgressPercent);
            Assert.Contains("50%", updateState.DownloadMetricsText, StringComparison.Ordinal);
            Assert.Contains("5.0 / 10.0 MB", updateState.DownloadMetricsText, StringComparison.Ordinal);
            Assert.Contains("MB/s", updateState.DownloadMetricsText, StringComparison.Ordinal);

            // VerifyingChecksum disables Cancel and forces indeterminate ProgressBar.
            fakeUpdater.EmitProgress(new AppUpdateDownloadProgress(totalBytes, totalBytes, 100, 0, AppUpdateDownloadStage.VerifyingChecksum));
            Assert.True(updateState.IsVerifyingChecksum);
            Assert.True(updateState.IsProgressIndeterminate);
            Assert.False(updateState.CanCancelDownload);
            Assert.Contains("SHA-256", updateState.BottomBarMessage, StringComparison.Ordinal);

            // Complete -> Ready hides "Tải bản cập nhật", exposes Restart CTA across bottom bar, Settings & Sidebar pill.
            fakeUpdater.CompleteDownload(new AppUpdateDownloadResult(true, false, downloadedPath, updateInfo.ExpectedSha256, null));
            await Task.WhenAll(downloadTask1, downloadTask2);
            Assert.True(updateState.IsReadyToRestart);
            Assert.True(updateState.CanAutoApply);
            Assert.False(updateState.CanStartDownload);
            Assert.True(settingsVm.HasDownloadedUpdate);
            Assert.Equal(100d, updateState.DownloadProgressPercent);
            Assert.Equal("Khởi động lại & Cập nhật", updateState.RestartButtonText);
            Assert.Equal("Khởi động lại v1.2.0", mainVm.UpdateBadgeText);
            Assert.Contains("sẵn sàng khởi động lại để cập nhật", updateState.BottomBarMessage, StringComparison.Ordinal);

            // "Để sau" hides bottom bar while preserving Ready state in SettingsView.
            updateState.DeferBottomBarCommand.Execute(null);
            Assert.False(updateState.IsBottomBarVisible);
            Assert.True(updateState.IsReadyToRestart);
            Assert.True(settingsVm.HasDownloadedUpdate);

            // Clicking sidebar pill when Ready invokes ApplyUpdateAndRestartAsync directly.
            await mainVm.OpenUpdatesCommand.ExecuteAsync(null);
            Assert.Equal(1, fakeUpdater.ApplyCallCount);
            Assert.Equal(1, shutdownCount);

            // Skip hides badge & banner and persists version.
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
    public async Task AutoApplyAfterDownload_AppliesImmediatelyWhenIdle_ConfirmsWhenBusy_AndPersistsSetting()
    {
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(_tempRoot, "autoapply.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var settingsRepo = new SqliteAppSettingsRepository(factory);

            var updateInfo = CreateUpdateInfo("1.1.0", "1.3.0", 5 * 1024 * 1024, AppUpdatePackageKind.LinuxTarGz);
            var downloadedPath = Path.Combine(_tempRoot, "updates", "1.3.0", "ManagerProfile-v1.3.0-linux-x64.tar.gz");

            // 1. Default AutoApplyAfterDownload == true with 0 running sessions -> auto-applies immediately.
            var idleUpdater = new FakeUpdateService(
                new AppUpdateCheckResult(true, updateInfo, false, null, DateTimeOffset.UtcNow),
                downloadedPath);
            var idleShutdown = 0;
            var idleState = new AppUpdateStateViewModel(
                idleUpdater,
                requestAppShutdownAction: () => idleShutdown++,
                runningWorkloadCountProvider: () => (0, 0));
            Assert.True(idleState.AutoApplyAfterDownload);
            idleState.ApplyCheckResult(idleUpdater.CheckResult);
            await idleState.DownloadUpdateAsync();
            Assert.Equal(1, idleUpdater.ApplyCallCount);
            Assert.Equal(1, idleShutdown);

            // 2. With active sessions -> does NOT auto-shutdown; raises confirmation warning instead.
            var busyUpdater = new FakeUpdateService(
                new AppUpdateCheckResult(true, updateInfo, false, null, DateTimeOffset.UtcNow),
                downloadedPath);
            var busyShutdown = 0;
            var busyState = new AppUpdateStateViewModel(
                busyUpdater,
                requestAppShutdownAction: () => busyShutdown++,
                runningWorkloadCountProvider: () => (2, 1));
            var vm = new SettingsViewModel(
                settingsRepo,
                Path.Combine(_tempRoot, "profiles"),
                Path.Combine(_tempRoot, "cores"),
                updateService: busyUpdater,
                updateState: busyState);

            await vm.LoadAsync();
            Assert.True(vm.AutoCheckUpdatesEnabled);
            Assert.True(vm.AutoApplyAfterDownload);
            Assert.False(vm.IncludePrereleaseUpdates);
            Assert.Equal(UpdateSettings.DefaultFeedUrl, vm.UpdateFeedUrl);

            await vm.CheckForUpdatesCommand.ExecuteAsync(null);
            await vm.DownloadUpdateCommand.ExecuteAsync(null);
            Assert.True(busyState.IsPendingRestartConfirm);
            Assert.Contains("2 hồ sơ trình duyệt", busyState.RestartWarningText, StringComparison.Ordinal);
            Assert.Contains("1 Cloud Phone", busyState.RestartWarningText, StringComparison.Ordinal);
            Assert.Equal(0, busyShutdown);

            // Confirm -> double-click guard keeps IsRestarting=true and ApplyCallCount==1.
            busyUpdater.HoldApply = true;
            var applyTask1 = busyState.ApplyUpdateAndRestartCommand.ExecuteAsync(null);
            await busyUpdater.ApplyEntered.Task;
            Assert.True(busyState.IsRestarting);
            Assert.False(busyState.CanClickRestart);
            Assert.Equal("Đang khởi động lại...", busyState.RestartButtonText);

            var applyTask2 = busyState.ApplyUpdateAndRestartCommand.ExecuteAsync(null);
            busyUpdater.CompleteApply(new AppUpdateApplyResult(true, true, "Đang khởi động lại để cập nhật.", null));
            await Task.WhenAll(applyTask1, applyTask2);
            Assert.Equal(1, busyUpdater.ApplyCallCount);
            Assert.Equal(1, busyShutdown);

            // 3. Manual install fallback (RequiresAppShutdown == false) keeps app open and exposes folder button.
            string? openedFolder = null;
            var manualUpdater = new FakeUpdateService(
                new AppUpdateCheckResult(true, updateInfo, false, null, DateTimeOffset.UtcNow),
                downloadedPath)
            {
                ApplyResultOverride = new AppUpdateApplyResult(true, false, "Thư mục chỉ đọc — hãy mở thư mục tải về.", null),
            };
            var manualShutdown = 0;
            var manualState = new AppUpdateStateViewModel(
                updateService: manualUpdater,
                openFolderAction: p => openedFolder = p,
                requestAppShutdownAction: () => manualShutdown++,
                runningWorkloadCountProvider: () => (0, 0))
            {
                AutoApplyAfterDownload = false,
            };
            manualState.ApplyCheckResult(manualUpdater.CheckResult);
            await manualState.DownloadUpdateCommand.ExecuteAsync(null);
            await manualState.ApplyUpdateAndRestartCommand.ExecuteAsync(null);
            Assert.Equal(0, manualShutdown);
            Assert.False(manualState.IsRestarting);
            Assert.True(manualState.RequiresManualInstall);
            Assert.Contains("Thư mục chỉ đọc", manualState.BottomBarMessage, StringComparison.Ordinal);
            manualState.OpenDownloadFolderCommand.Execute(null);
            Assert.Equal(Path.GetDirectoryName(downloadedPath), openedFolder);

            // 4. Persist update.* keys including update.auto_apply_after_download.
            vm.AutoCheckUpdatesEnabled = false;
            vm.AutoApplyAfterDownload = false;
            vm.IncludePrereleaseUpdates = true;
            vm.UpdateFeedUrl = "https://mirror.example.test/releases/latest";
            await vm.SaveAsync();
            Assert.Equal("false", await settingsRepo.GetAsync(UpdateSettings.AutoCheckEnabledSettingKey));
            Assert.Equal("false", await settingsRepo.GetAsync(UpdateSettings.AutoApplyAfterDownloadSettingKey));
            Assert.Equal("true", await settingsRepo.GetAsync(UpdateSettings.IncludePrereleaseSettingKey));
            Assert.Equal("https://mirror.example.test/releases/latest", await settingsRepo.GetAsync(UpdateSettings.FeedUrlSettingKey));
        }
        finally
        {
            factory.ClearPools();
        }
    }

    [Fact]
    public async Task FailedAndCancelledDownloads_ShowVietnameseReason_AllowRetry_AndDismissCleanly()
    {
        var updateInfo = CreateUpdateInfo("1.1.0", "1.4.0", 4 * 1024 * 1024, AppUpdatePackageKind.LinuxTarGz);
        var downloadedPath = Path.Combine(_tempRoot, "updates", "1.4.0", "pkg.tar.gz");
        var fakeUpdater = new FakeUpdateService(
            new AppUpdateCheckResult(true, updateInfo, false, null, DateTimeOffset.UtcNow),
            downloadedPath)
        {
            NextDownloadResult = new AppUpdateDownloadResult(false, false, null, null, "Xác minh SHA-256 thất bại, tệp tải về không toàn vẹn."),
        };

        var state = new AppUpdateStateViewModel(fakeUpdater)
        {
            AutoApplyAfterDownload = false,
        };
        state.ApplyCheckResult(fakeUpdater.CheckResult);

        // 1. Failure shows exact Vietnamese error and enables Retry / Close.
        await state.StartDownloadFromBannerAsync();
        Assert.True(state.IsBottomBarVisible);
        Assert.True(state.IsFailedOrCancelled);
        Assert.True(state.IsBottomError);
        Assert.Equal("Xác minh SHA-256 thất bại, tệp tải về không toàn vẹn.", state.BottomBarMessage);

        // 2. Retry succeeds and transitions straight to Ready.
        fakeUpdater.NextDownloadResult = null;
        await state.RetryDownloadCommand.ExecuteAsync(null);
        Assert.True(state.IsReadyToRestart);
        Assert.True(state.IsBottomSuccess);

        // 3. Cancel during in-flight download shows Cancelled state and Dismiss hides bar.
        var cancelUpdater = new FakeUpdateService(
            new AppUpdateCheckResult(true, updateInfo, false, null, DateTimeOffset.UtcNow),
            downloadedPath)
        {
            WaitForCancel = true,
        };
        var cancelState = new AppUpdateStateViewModel(cancelUpdater);
        cancelState.ApplyCheckResult(cancelUpdater.CheckResult);
        var cancelTask = cancelState.StartDownloadFromBannerAsync();
        await cancelUpdater.DownloadEntered.Task;
        cancelState.CancelDownloadUpdateCommand.Execute(null);
        await cancelTask;
        Assert.True(cancelState.IsFailedOrCancelled);
        Assert.Contains("hủy", cancelState.BottomBarMessage, StringComparison.OrdinalIgnoreCase);

        cancelState.DismissBottomBarCommand.Execute(null);
        Assert.False(cancelState.IsBottomBarVisible);
    }

    [Fact]
    public async Task SettingsViewModel_SectionNavigation_IsMutuallyExclusive_AndOpenUpdatesRoutesToUpdatesTab()
    {
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(_tempRoot, "subnav.db")));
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

            var updateInfo = CreateUpdateInfo("1.1.0", "1.5.0", 4 * 1024 * 1024, AppUpdatePackageKind.LinuxTarGz);
            var downloadedPath = Path.Combine(_tempRoot, "updates", "1.5.0", "pkg.tar.gz");
            var fakeUpdater = new FakeUpdateService(
                new AppUpdateCheckResult(true, updateInfo, false, null, DateTimeOffset.UtcNow),
                downloadedPath);
            var shutdownCount = 0;
            var updateState = new AppUpdateStateViewModel(
                fakeUpdater,
                requestAppShutdownAction: () => shutdownCount++)
            {
                AutoApplyAfterDownload = false,
            };

            using var dashboard = new ProfilesDashboardViewModel(
                profiles, groups, tags, proxies, cores, extensions, storage, new StubLauncher());
            var settingsVm = new SettingsViewModel(
                settingsRepo,
                storage.ProfilesRootDirectory,
                Path.Combine(_tempRoot, "cores"),
                updateService: fakeUpdater,
                updateState: updateState);
            using var mainVm = new MainWindowViewModel(
                "/tmp/subnav.db",
                "Linux",
                settingsRepo,
                dashboard,
                settingsViewModel: settingsVm,
                updateState: updateState);

            // Default tab is General.
            Assert.Equal(SettingsSection.General, settingsVm.SelectedSection);
            AssertOnlySectionActive(settingsVm, SettingsSection.General);

            // Every section is reachable and boolean flags are strictly mutually exclusive.
            foreach (var section in Enum.GetValues<SettingsSection>())
            {
                settingsVm.SelectSectionCommand.Execute(section);
                Assert.Equal(section, settingsVm.SelectedSection);
                AssertOnlySectionActive(settingsVm, section);
            }

            // Reset to General, then navigate via MainWindowViewModel.OpenUpdatesCommand -> opens Updates directly.
            settingsVm.SelectSectionCommand.Execute(SettingsSection.General);
            mainVm.ApplyUpdateCheckResult(fakeUpdater.CheckResult);
            await mainVm.OpenUpdatesCommand.ExecuteAsync(null);
            Assert.Equal(NavigationSection.Settings, mainVm.SelectedSection);
            Assert.False(mainVm.ShowPageHeader);
            Assert.Same(settingsVm, mainVm.CurrentPage);
            Assert.Equal(SettingsSection.Updates, settingsVm.SelectedSection);
            AssertOnlySectionActive(settingsVm, SettingsSection.Updates);

            // Reloading settings must preserve the currently selected section.
            await settingsVm.LoadAsync();
            Assert.Equal(SettingsSection.Updates, settingsVm.SelectedSection);

            // When update is ready to restart, OpenUpdatesCommand still triggers ApplyUpdateAndRestartAsync directly.
            await updateState.DownloadUpdateAsync();
            Assert.True(updateState.IsReadyToRestart);
            mainVm.NavigateProfilesCommand.Execute(null);
            await mainVm.OpenUpdatesCommand.ExecuteAsync(null);
            Assert.Equal(NavigationSection.Profiles, mainVm.SelectedSection);
            Assert.Equal(1, fakeUpdater.ApplyCallCount);
            Assert.Equal(1, shutdownCount);
        }
        finally
        {
            factory.ClearPools();
        }
    }

    [Fact]
    public void MainWindow_AndSettingsView_EnforceSingleColumnSubNav_ZeroHardcodedColors_AndZeroPathIcons()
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

        var mainXml = File.ReadAllText(Path.Combine(viewsDir, "MainWindow.axaml"));
        Assert.Contains("UpdateState.IsBottomBarVisible", mainXml, StringComparison.Ordinal);
        Assert.Contains("UpdateState.ApplyUpdateAndRestartCommand", mainXml, StringComparison.Ordinal);
        Assert.Contains("UpdateState.DeferBottomBarCommand", mainXml, StringComparison.Ordinal);
        Assert.Contains("UpdateState.RetryDownloadCommand", mainXml, StringComparison.Ordinal);
        Assert.Contains("UpdateState.OpenDownloadFolderCommand", mainXml, StringComparison.Ordinal);

        var settingsXml = File.ReadAllText(Path.Combine(viewsDir, "SettingsView.axaml"));
        Assert.Contains("AutoApplyAfterDownload", settingsXml, StringComparison.Ordinal);
        Assert.DoesNotContain("MaxWidth=", settingsXml, StringComparison.Ordinal);

        var doc = XDocument.Parse(settingsXml);
        var rootGrid = doc.Root!.Elements().Single(e => e.Name.LocalName == "Grid");
        Assert.Equal("Auto,Auto,*,Auto", rootGrid.Attribute("RowDefinitions")?.Value);
        Assert.Null(rootGrid.Attribute("ColumnDefinitions"));
        Assert.Equal("Stretch", rootGrid.Attribute("HorizontalAlignment")?.Value);

        // Horizontal sub-navigation bar in Row 1 with all 5 SettingsSection tabs.
        var subNavBorder = rootGrid.Elements()
            .Single(e => e.Name.LocalName == "Border" && e.Attribute("Grid.Row")?.Value == "1");
        var wrapPanel = subNavBorder.Elements().Single(e => e.Name.LocalName == "WrapPanel");
        var tabParams = wrapPanel.Elements()
            .Where(e => e.Name.LocalName == "Button")
            .Select(b => b.Attribute("CommandParameter")?.Value)
            .ToList();
        Assert.Equal(5, tabParams.Count);
        foreach (var sectionName in Enum.GetNames<SettingsSection>())
        {
            Assert.Contains($"{{x:Static vm:SettingsSection.{sectionName}}}", tabParams);
        }

        // Row 2 ScrollViewer stretches full-width with single-column direct child (no outer *,* card grid).
        var contentGrid = rootGrid.Elements()
            .Single(e => e.Name.LocalName == "Grid" && e.Attribute("Grid.Row")?.Value == "2");
        var scrollViewer = contentGrid.Elements().Single(e => e.Name.LocalName == "ScrollViewer");
        Assert.Equal("Disabled", scrollViewer.Attribute("HorizontalScrollBarVisibility")?.Value);
        Assert.Equal("Auto", scrollViewer.Attribute("VerticalScrollBarVisibility")?.Value);
        Assert.Equal("Stretch", scrollViewer.Attribute("HorizontalAlignment")?.Value);
        Assert.Equal("Stretch", scrollViewer.Attribute("VerticalAlignment")?.Value);

        var sectionHost = scrollViewer.Elements().Single();
        Assert.Equal("StackPanel", sectionHost.Name.LocalName);
        Assert.Equal("Stretch", sectionHost.Attribute("HorizontalAlignment")?.Value);
        Assert.DoesNotContain(sectionHost.Elements(), e => e.Name.LocalName == "Grid" && e.Attribute("ColumnDefinitions")?.Value == "*,*");

        var sectionPanels = sectionHost.Elements().Where(e => e.Name.LocalName == "StackPanel").ToList();
        Assert.Equal(5, sectionPanels.Count);
        Assert.All(sectionPanels, panel => Assert.Equal("Stretch", panel.Attribute("HorizontalAlignment")?.Value));
        foreach (var flag in new[] { "IsGeneralSelected", "IsCloudSyncSelected", "IsMaintenanceSelected", "IsUpdatesSelected", "IsDiagnosticsSelected" })
        {
            Assert.Contains(sectionPanels, p => p.Attribute("IsVisible")?.Value == $"{{Binding {flag}}}");
        }

        // Sticky Save footer in Row 3.
        var footer = rootGrid.Elements()
            .Single(e => e.Name.LocalName == "Border" && e.Attribute("Grid.Row")?.Value == "3");
        Assert.Contains("SaveCommand", footer.ToString(), StringComparison.Ordinal);

        // Multi-line Release Notes and Crash Log boxes have expanded vertical space.
        var releaseNotesBox = doc.Descendants()
            .Single(e => e.Name.LocalName == "TextBox" && e.Attribute("Text")?.Value == "{Binding UpdateReleaseNotes}");
        Assert.True(int.Parse(releaseNotesBox.Attribute("MinHeight")!.Value) >= 200);

        var crashLogBox = doc.Descendants()
            .Single(e => e.Name.LocalName == "TextBox" && e.Attribute("Text")?.Value == "{Binding CrashLogText}");
        Assert.True(int.Parse(crashLogBox.Attribute("MinHeight")!.Value) >= 280);
    }

    private static void AssertOnlySectionActive(SettingsViewModel vm, SettingsSection expected)
    {
        var flags = new (SettingsSection Section, bool IsActive)[]
        {
            (SettingsSection.General, vm.IsGeneralSelected),
            (SettingsSection.CloudSync, vm.IsCloudSyncSelected),
            (SettingsSection.Maintenance, vm.IsMaintenanceSelected),
            (SettingsSection.Updates, vm.IsUpdatesSelected),
            (SettingsSection.Diagnostics, vm.IsDiagnosticsSelected),
        };
        Assert.Single(flags, f => f.IsActive);
        Assert.True(flags.Single(f => f.Section == expected).IsActive);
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

    private static AppUpdateInfo CreateUpdateInfo(string current, string latest, long size, AppUpdatePackageKind kind) =>
        new(
            CurrentVersion: current,
            LatestVersion: latest,
            TagName: $"v{latest}",
            ReleaseName: $"ManagerProfile v{latest}",
            ReleaseNotes: "Release notes line 1",
            ReleasePageUrl: $"https://github.com/vynhatduy/manager-profile/releases/tag/v{latest}",
            PublishedAtUtc: new DateTimeOffset(2026, 12, 28, 7, 0, 0, TimeSpan.Zero),
            AssetName: $"ManagerProfile-v{latest}-linux-x64.pkg",
            DownloadUrl: $"https://example.test/v{latest}.pkg",
            AssetSizeBytes: size,
            ExpectedSha256: new string('a', 64),
            PackageKind: kind,
            IsUpdateAvailable: true);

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
        private IProgress<AppUpdateDownloadProgress>? _activeProgress;
        private TaskCompletionSource<AppUpdateDownloadResult>? _downloadTcs;
        private TaskCompletionSource<AppUpdateApplyResult>? _applyTcs;

        public AppUpdateCheckResult CheckResult { get; } = checkResult;
        public string? SkippedVersion { get; private set; }
        public int DownloadCallCount { get; private set; }
        public int ApplyCallCount { get; private set; }
        public bool ManualProgressGate { get; set; }
        public bool WaitForCancel { get; set; }
        public bool HoldApply { get; set; }
        public AppUpdateDownloadResult? NextDownloadResult { get; set; }
        public AppUpdateApplyResult? ApplyResultOverride { get; set; }

        public TaskCompletionSource DownloadEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ApplyEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string GetCurrentVersion() => CheckResult.UpdateInfo?.CurrentVersion ?? "1.1.0";

        public Task<AppUpdateCheckResult> CheckForUpdateAsync(bool ignoreSkippedVersion = false, CancellationToken ct = default) =>
            Task.FromResult(CheckResult);

        public void EmitProgress(AppUpdateDownloadProgress progress) => _activeProgress?.Report(progress);

        public void CompleteDownload(AppUpdateDownloadResult result) => _downloadTcs?.TrySetResult(result);

        public void CompleteApply(AppUpdateApplyResult result) => _applyTcs?.TrySetResult(result);

        public async Task<AppUpdateDownloadResult> DownloadUpdateAsync(
            AppUpdateInfo updateInfo,
            IProgress<AppUpdateDownloadProgress>? progress = null,
            CancellationToken ct = default)
        {
            DownloadCallCount++;
            _activeProgress = progress;

            if (ManualProgressGate)
            {
                _downloadTcs = new TaskCompletionSource<AppUpdateDownloadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                DownloadEntered.TrySetResult();
                return await _downloadTcs.Task;
            }

            if (WaitForCancel)
            {
                progress?.Report(new AppUpdateDownloadProgress(512, updateInfo.AssetSizeBytes, 5, 1024, AppUpdateDownloadStage.Downloading));
                DownloadEntered.TrySetResult();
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

            if (NextDownloadResult is not null)
            {
                progress?.Report(new AppUpdateDownloadProgress(512, updateInfo.AssetSizeBytes, 10, 0, AppUpdateDownloadStage.Failed));
                return NextDownloadResult;
            }

            progress?.Report(new AppUpdateDownloadProgress(1024, updateInfo.AssetSizeBytes, 50, 2_500_000, AppUpdateDownloadStage.Downloading));
            progress?.Report(new AppUpdateDownloadProgress(updateInfo.AssetSizeBytes, updateInfo.AssetSizeBytes, 100, 0, AppUpdateDownloadStage.VerifyingChecksum));
            progress?.Report(new AppUpdateDownloadProgress(updateInfo.AssetSizeBytes, updateInfo.AssetSizeBytes, 100, 0, AppUpdateDownloadStage.Ready));
            return new AppUpdateDownloadResult(true, false, downloadedFilePath, updateInfo.ExpectedSha256, null);
        }

        public async Task<AppUpdateApplyResult> PrepareAndLaunchUpdateAsync(AppUpdateInfo updateInfo, string path, CancellationToken ct = default)
        {
            ApplyCallCount++;
            if (HoldApply)
            {
                _applyTcs = new TaskCompletionSource<AppUpdateApplyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                ApplyEntered.TrySetResult();
                return await _applyTcs.Task;
            }

            return ApplyResultOverride ?? new AppUpdateApplyResult(true, true, "Đã chuẩn bị cập nhật.", null);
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
