using System.Text.RegularExpressions;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;
using ManagerProfile.Desktop.Controls;
using ManagerProfile.Desktop.Services;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Phones;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed partial class Task51CloudPhoneUiTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [Fact]
    public async Task CloudPhonesViewModel_QuickCreate_Filter_Paginate_Lifecycle_AndStage2Providers()
    {
        await using var env = await PhoneUiTestEnv.CreateAsync();
        var vm = env.CreateCloudPhonesViewModel();
        await vm.LoadAsync();
        Assert.True(vm.IsEmpty);
        Assert.Equal(6, vm.Providers.Count);

        // Quick create Android prefers RedroidDocker when enabled; iOS stays on Simulated.
        await vm.QuickCreateAndroidCommand.ExecuteAsync(null);
        await vm.QuickCreateIosCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.TotalCount);
        Assert.False(vm.IsEmpty);
        Assert.All(vm.PagedRows, r => Assert.True(Guid.TryParse(r.Name, out _)));
        Assert.Equal(BuiltInPhoneProviders.RedroidDockerId, vm.PagedRows.First(r => r.OsType == PhoneOsType.Android).Model.ProviderId);
        Assert.Equal(BuiltInPhoneProviders.SimulatedId, vm.PagedRows.First(r => r.OsType == PhoneOsType.iOS).Model.ProviderId);

        // Create a Simulated Android row for lifecycle assertions in headless Docker (no Docker daemon).
        await env.PhoneManager.CreateAsync(new CreatePhoneProfileRequest
        {
            Name = "Sim Android Lifecycle",
            OsType = PhoneOsType.Android,
            ProviderId = BuiltInPhoneProviders.SimulatedId,
        });
        await vm.LoadAsync();

        // OS filtering.
        vm.FilterOsAndroidCommand.Execute(null);
        Assert.Equal(2, vm.PagedRows.Count);
        Assert.All(vm.PagedRows, r => Assert.Equal(PhoneOsType.Android, r.OsType));

        vm.FilterOsIosCommand.Execute(null);
        Assert.Single(vm.PagedRows);
        Assert.Equal(PhoneOsType.iOS, vm.PagedRows[0].OsType);

        vm.FilterOsAllCommand.Execute(null);
        Assert.Equal(3, vm.PagedRows.Count);

        // Start Simulated Android -> raises ScreenRequested, updates RunningCount & telemetry summary.
        PhoneProfile? openedScreenPhone = null;
        vm.ScreenRequested += (_, p) => openedScreenPhone = p;
        var target = vm.PagedRows.First(r => r.Name == "Sim Android Lifecycle");
        await vm.StartPhoneCommand.ExecuteAsync(target);
        Assert.True(target.IsRunning);
        Assert.Equal(1, vm.RunningCount);
        Assert.NotNull(openedScreenPhone);
        Assert.Equal(target.Id, openedScreenPhone!.Id);
        Assert.Contains("Pin", target.TelemetrySummary, StringComparison.Ordinal);

        // Status filter: Running only.
        vm.SelectedStatusFilter = vm.StatusFilters.First(f => f.Value == PhoneStatus.Running);
        Assert.Single(vm.PagedRows);
        vm.SelectedStatusFilter = vm.StatusFilters[0];

        // Reboot keeps running.
        await vm.RebootPhoneCommand.ExecuteAsync(target);
        Assert.True(target.IsRunning);

        // Stop closes screen event.
        Guid? stoppedId = null;
        vm.PhoneStopped += (_, id) => stoppedId = id;
        await vm.StopPhoneCommand.ExecuteAsync(target);
        Assert.False(target.IsRunning);
        Assert.Equal(0, vm.RunningCount);
        Assert.Equal(target.Id, stoppedId);

        // Bulk delete selected.
        target.IsSelected = true;
        await vm.DeleteSelectedCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.TotalCount);

        // Stage 2 stub provider test connection returns Vietnamese message cleanly.
        var adbProvider = vm.Providers.First(p => p.ProviderType == PhoneProviderType.LocalAdbBox);
        await vm.TestProviderCommand.ExecuteAsync(adbProvider);
        Assert.False(adbProvider.TestSucceeded);
        Assert.Equal(BuiltInPhoneProviders.Stage2NotEnabledMessage, adbProvider.TestResultMessage);
    }

    [Fact]
    public async Task PhoneEditorViewModel_OsSwitch_Presets_Validation_AndPersist()
    {
        await using var env = await PhoneUiTestEnv.CreateAsync();
        var editor = new PhoneEditorViewModel(
            env.PhoneManager,
            env.SpecGenerator,
            env.Proxies,
            env.Groups,
            env.Tags,
            appCatalogService: new PhoneAppCatalogService());

        await editor.OpenForCreateAsync(PhoneOsType.Android);
        Assert.True(editor.IsOpen);
        Assert.True(Guid.TryParse(editor.Name, out _));
        Assert.True(editor.IsAndroid);
        Assert.True(LuhnHelper.IsValidImei(editor.Imei));
        Assert.True(string.IsNullOrEmpty(editor.Udid));
        Assert.True(editor.CanSave);
        Assert.True(editor.IsRamBalanced);
        Assert.True(editor.BootstrapAppItems.Count >= 9);

        // Select RAM mode UltraLowRam & pick Chrome + APKPure + Facebook + TikTok with specific versions.
        editor.SelectRamUltraLowCommand.Execute(null);
        Assert.True(editor.IsRamUltraLow);
        editor.SelectRamStandardCommand.Execute(null);
        Assert.True(editor.IsRamStandard);
        editor.SelectRamBalancedCommand.Execute(null);
        Assert.True(editor.IsRamBalanced);

        var chromeItem = editor.BootstrapAppItems.First(i => i.AppId == "chrome");
        var fbItem = editor.BootstrapAppItems.First(i => i.AppId == "facebook");
        chromeItem.IsSelected = true;
        chromeItem.SelectedVersion = chromeItem.Versions[1]; // 2nd latest version
        fbItem.IsSelected = true;
        fbItem.SelectedVersion = fbItem.Versions[2]; // 3rd latest version

        // Switch Android -> iOS regenerates spec cleanly without cross-OS leaks.
        editor.SelectOsIosCommand.Execute(null);
        Assert.True(editor.IsIos);
        Assert.True(string.IsNullOrEmpty(editor.Imei));
        Assert.True(string.IsNullOrEmpty(editor.AndroidId));
        Assert.False(string.IsNullOrWhiteSpace(editor.Udid));
        Assert.True(Guid.TryParse(editor.Idfa, out _));
        Assert.True(editor.CanSave);

        // Pick specific preset from MobileDevicePresetCatalog.
        var iphone15ProMax = editor.AvailablePresets.First(p => p.ModelIdentifier == "iPhone16,2");
        editor.SelectedPreset = iphone15ProMax;
        Assert.Equal("iPhone16,2", editor.ModelIdentifier);
        Assert.True(editor.CanSave);

        // Validation catches invalid GPS, MCC, name.
        editor.Name = "   ";
        editor.LatitudeText = "95.5";
        editor.Mcc = "12";
        Assert.True(editor.HasNameError);
        Assert.True(editor.HasLatitudeError);
        Assert.True(editor.HasMccError);
        Assert.False(editor.CanSave);

        // Restore valid values and save to SQLite.
        editor.Name = "QA iPhone 15 PM";
        editor.LatitudeText = "10.8231";
        editor.LongitudeText = "106.6297";
        editor.Mcc = "452";
        editor.Mnc = "04";
        Assert.True(editor.CanSave);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.False(editor.IsOpen);

        var savedList = await env.PhoneManager.ListAsync();
        var saved = Assert.Single(savedList);
        Assert.Equal("QA iPhone 15 PM", saved.Name);
        Assert.Equal(PhoneOsType.iOS, saved.OsType);
        Assert.Null(saved.DeviceSpec.Imei);
        Assert.Equal("iPhone16,2", saved.DeviceSpec.ModelIdentifier);
        Assert.Equal(PhoneRamOptimizationMode.Balanced, saved.RamMode);
        Assert.Equal(2, saved.BootstrapApps.Count);
        Assert.Equal(chromeItem.Versions[1].VersionName, saved.BootstrapApps.First(a => a.AppId == "chrome").VersionName);
        Assert.Equal(fbItem.Versions[2].VersionName, saved.BootstrapApps.First(a => a.AppId == "facebook").VersionName);

        // Re-open in Edit mode restores RAM mode & selected app versions cleanly.
        await editor.OpenForEditAsync(saved);
        Assert.True(editor.IsRamBalanced);
        Assert.True(editor.BootstrapAppItems.First(i => i.AppId == "chrome").IsSelected);
        Assert.Equal(chromeItem.Versions[1].VersionName, editor.BootstrapAppItems.First(i => i.AppId == "chrome").SelectedVersion!.VersionName);
        Assert.True(editor.BootstrapAppItems.First(i => i.AppId == "facebook").IsSelected);
        Assert.Equal(fbItem.Versions[2].VersionName, editor.BootstrapAppItems.First(i => i.AppId == "facebook").SelectedVersion!.VersionName);

        // Edit mode validates Android IMEI Luhn check cleanly.
        await editor.OpenForCreateAsync(PhoneOsType.Android);
        var originalImei = editor.Imei;
        editor.Imei = "123456789012345"; // fails Luhn
        Assert.True(editor.HasSpecConsistencyError);
        Assert.False(editor.CanSave);
        editor.Imei = originalImei;
        Assert.True(editor.CanSave);
        await editor.OpenForCreateAsync(PhoneOsType.Android);

        // Verify direct-download vs local-only badges, shared folder detection, and basic preset selection.
        var openFolderCalled = false;
        var tempApkRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"ui-apk-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(tempApkRoot, "downloads", "apks", "com.android.chrome"));
        try
        {
            var fakeChromeApk = new byte[64 * 1024];
            fakeChromeApk[0] = 0x50; fakeChromeApk[1] = 0x4B; fakeChromeApk[2] = 0x03; fakeChromeApk[3] = 0x04;
            await File.WriteAllBytesAsync(Path.Combine(tempApkRoot, "downloads", "apks", "com.android.chrome", "chrome.apk"), fakeChromeApk);

            using var dummyHttp = new HttpClient();
            var pkgMgr = new PhoneAppPackageManager(new ProfileStoragePathProvider(tempApkRoot), dummyHttp);
            var editorWithStore = new PhoneEditorViewModel(
                env.PhoneManager,
                env.SpecGenerator,
                env.Proxies,
                env.Groups,
                env.Tags,
                dispatchToUi: action => action(),
                appCatalogService: new PhoneAppCatalogService(),
                appPackageManager: pkgMgr,
                openSharedApkFolder: () => openFolderCalled = true);
            await editorWithStore.OpenForCreateAsync(PhoneOsType.Android);

            var chromeRow = editorWithStore.BootstrapAppItems.First(i => i.AppId == "chrome");
            Assert.True(chromeRow.FoundInSharedStore);
            Assert.Equal("Có sẵn trong kho", chromeRow.AvailabilityBadgeText);

            var fbRow = editorWithStore.BootstrapAppItems.First(i => i.AppId == "facebook");
            Assert.False(fbRow.FoundInSharedStore);
            Assert.True(fbRow.NeedsLocalApk);
            Assert.Equal("Cần .apk cục bộ", fbRow.AvailabilityBadgeText);

            var fdroidRow = editorWithStore.BootstrapAppItems.First(i => i.AppId == "fdroid");
            Assert.True(fdroidRow.IsDirectDownloadAvailable);
            Assert.Equal("Tải trực tiếp", fdroidRow.AvailabilityBadgeText);

            editorWithStore.SelectBasicBootstrapAppsCommand.Execute(null);
            Assert.True(editorWithStore.BootstrapAppItems.First(i => i.AppId == "cromite").IsSelected);
            Assert.True(editorWithStore.BootstrapAppItems.First(i => i.AppId == "aurora-store").IsSelected);
            Assert.True(editorWithStore.BootstrapAppItems.First(i => i.AppId == "fdroid").IsSelected);
            Assert.False(editorWithStore.BootstrapAppItems.First(i => i.AppId == "chrome").IsSelected);

            editorWithStore.OpenSharedApkFolderCommand.Execute(null);
            Assert.True(openFolderCalled);
        }
        finally
        {
            if (Directory.Exists(tempApkRoot)) Directory.Delete(tempApkRoot, recursive: true);
        }
    }

    [Fact]
    public async Task CloudPhonesViewModel_ShowsBootstrapFailureBanner_AndRetriesPendingApps()
    {
        await using var env = await PhoneUiTestEnv.CreateAsync();
        var phone = await env.PhoneManager.CreateAsync(new CreatePhoneProfileRequest
        {
            Name = "Banner Test Phone",
            OsType = PhoneOsType.Android,
            ProviderId = BuiltInPhoneProviders.SimulatedId,
            BootstrapApps = [new("chrome", "com.android.chrome", "Google Chrome", "131.0", 131, "")],
        });

        var failSummary = new PhoneBootstrapInstallSummary(
            phone.Id,
            1,
            0,
            1,
            [new PhoneBootstrapInstallItemResult("chrome", "com.android.chrome", "Google Chrome", "131.0", false, "Không có nguồn tải trực tiếp")]);
        var okSummary = new PhoneBootstrapInstallSummary(
            phone.Id,
            1,
            1,
            0,
            [new PhoneBootstrapInstallItemResult("chrome", "com.android.chrome", "Google Chrome", "131.0", true)]);

        var fakeMgr = new BootstrapBannerPhoneManager(env.PhoneManager, failSummary, okSummary);
        var vm = new CloudPhonesViewModel(fakeMgr, env.SpecGenerator, env.Proxies, env.Groups, env.Tags, a => a());
        await vm.LoadAsync();
        var row = Assert.Single(vm.PagedRows);

        await vm.StartPhoneCommand.ExecuteAsync(row);
        Assert.True(vm.HasBootstrapBanner);
        Assert.True(vm.BootstrapBannerIsError);
        Assert.True(vm.CanRetryBootstrapFromBanner);
        Assert.Contains("Google Chrome", vm.BootstrapBannerMessage, StringComparison.Ordinal);
        Assert.Contains("Đã cài xong 0/1", vm.StatusMessage, StringComparison.Ordinal);

        await vm.RetryBootstrapAppsCommand.ExecuteAsync(null);
        Assert.True(vm.HasBootstrapBanner);
        Assert.False(vm.BootstrapBannerIsError);
        Assert.True(vm.IsBootstrapBannerSuccess);
        Assert.Contains("Đã cài xong 1/1", vm.BootstrapBannerMessage, StringComparison.Ordinal);
    }

    private sealed class BootstrapBannerPhoneManager(
        IPhoneManagerService inner,
        PhoneBootstrapInstallSummary initialSummary,
        PhoneBootstrapInstallSummary retrySummary) : IPhoneManagerService
    {
        private PhoneBootstrapInstallSummary? _last;
        public event EventHandler<PhoneBootstrapProgressEventArgs>? BootstrapProgressChanged { add { } remove { } }
        public Task<IReadOnlyList<(PhoneProviderConfig Config, PhoneProviderCapabilities Capabilities)>> GetProvidersAsync(CancellationToken ct = default) => inner.GetProvidersAsync(ct);
        public Task<PhoneProviderTestResult> TestProviderConnectionAsync(Guid providerId, CancellationToken ct = default) => inner.TestProviderConnectionAsync(providerId, ct);
        public Task<IReadOnlyList<PhoneProfile>> ListAsync(PhoneQueryFilter? filter = null, CancellationToken ct = default) => inner.ListAsync(filter, ct);
        public Task<PhoneProfile?> GetByIdAsync(Guid id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);
        public Task<PhoneProfile> CreateAsync(CreatePhoneProfileRequest request, CancellationToken ct = default) => inner.CreateAsync(request, ct);
        public Task<PhoneProfile> UpdateAsync(Guid id, UpdatePhoneProfileRequest request, CancellationToken ct = default) => inner.UpdateAsync(id, request, ct);
        public Task<PhoneProfile> CloneAsync(Guid id, string? newName = null, CancellationToken ct = default) => inner.CloneAsync(id, newName, ct);
        public Task<bool> DeleteAsync(Guid id, bool force = false, CancellationToken ct = default) => inner.DeleteAsync(id, force, ct);
        public async Task<PhoneRuntimeSession> StartAsync(Guid id, CancellationToken ct = default)
        {
            var s = await inner.StartAsync(id, ct);
            _last = initialSummary;
            return s;
        }
        public PhoneBootstrapInstallSummary? GetLastBootstrapSummary(Guid id) => _last;
        public Task<PhoneBootstrapInstallSummary> RetryBootstrapAppsAsync(Guid id, CancellationToken ct = default)
        {
            _last = retrySummary;
            return Task.FromResult(retrySummary);
        }
        public Task<bool> StopAsync(Guid id, CancellationToken ct = default) => inner.StopAsync(id, ct);
        public Task<PhoneRuntimeSession> RebootAsync(Guid id, CancellationToken ct = default) => inner.RebootAsync(id, ct);
        public PhoneRuntimeSession? GetSession(Guid id) => inner.GetSession(id);
        public Task<PhoneTelemetry?> GetTelemetryAsync(Guid id, CancellationToken ct = default) => inner.GetTelemetryAsync(id, ct);
        public Task<IReadOnlyList<InstalledPhoneApp>> ListAppsAsync(Guid id, CancellationToken ct = default) => inner.ListAppsAsync(id, ct);
        public Task<InstalledPhoneApp> InstallAppAsync(Guid id, PhoneInstallAppRequest request, CancellationToken ct = default) => inner.InstallAppAsync(id, request, ct);
        public Task<bool> UninstallAppAsync(Guid id, string packageId, CancellationToken ct = default) => inner.UninstallAppAsync(id, packageId, ct);
        public Task SendInputAsync(Guid id, PhoneInputCommand command, CancellationToken ct = default) => inner.SendInputAsync(id, command, ct);
        public Task<PhoneScreenCaptureResult> CaptureScreenAsync(Guid id, CancellationToken ct = default) => inner.CaptureScreenAsync(id, ct);
        public Task<IReadOnlyList<PhoneEventLogEntry>> GetEventLogAsync(Guid id, CancellationToken ct = default) => inner.GetEventLogAsync(id, ct);
        public Task StopAllAsync(CancellationToken ct = default) => inner.StopAllAsync(ct);
    }

    [Fact]
    public async Task VirtualPhoneScreenViewModel_Png_Inputs_Rotate_Telemetry_Apps_AndEventLog()
    {
        await using var env = await PhoneUiTestEnv.CreateAsync();
        var phone = await env.PhoneManager.CreateAsync(new CreatePhoneProfileRequest
        {
            Name = "Virtual Screen Test",
            OsType = PhoneOsType.Android,
            Seed = 777,
        });
        await env.PhoneManager.StartAsync(phone.Id);

        byte[]? savedPng = null;
        string? savedName = null;
        using var screenVm = new VirtualPhoneScreenViewModel(
            phone,
            env.PhoneManager,
            pngFileSaver: (bytes, fileName) =>
            {
                savedPng = bytes;
                savedName = fileName;
                return Task.FromResult(true);
            },
            enableAutoPolling: false);

        await screenVm.RefreshScreenAndStateAsync();
        Assert.True(screenVm.IsRunning);
        Assert.True(screenVm.ScreenPngBytes.AsSpan(0, 8).SequenceEqual(PngSignature));
        Assert.True(screenVm.ScreenHeight > screenVm.ScreenWidth);
        Assert.NotEqual("—", screenVm.CpuText);
        Assert.NotEqual("—", screenVm.RamText);
        Assert.Contains(screenVm.Apps, a => a.PackageId == "com.android.settings" && a.IsSystemApp);

        // Tap, Swipe, Text, KeyEvent + Rotate.
        await screenVm.SendTapAsync(400, 900);
        await screenVm.SendSwipeAsync(500, 1600, 500, 400);
        screenVm.InputText = "cloud phone test";
        await screenVm.SendTextCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, screenVm.InputText);
        await screenVm.KeyHomeCommand.ExecuteAsync(null);
        await screenVm.RotateScreenCommand.ExecuteAsync(null);

        Assert.Equal(PhoneScreenOrientation.Landscape, screenVm.Orientation);
        Assert.True(screenVm.ScreenWidth > screenVm.ScreenHeight);
        Assert.Contains(screenVm.EventLog, e => e.Message.Contains("cloud phone test", StringComparison.Ordinal));
        Assert.Contains(screenVm.EventLog, e => e.Message.Contains("Landscape", StringComparison.Ordinal));

        // Save PNG delegate.
        await screenVm.SaveScreenshotCommand.ExecuteAsync(null);
        Assert.NotNull(savedPng);
        Assert.EndsWith(".png", savedName!, StringComparison.OrdinalIgnoreCase);

        // Install & uninstall user app; block uninstalling system app.
        screenVm.NewAppPackageId = "invalid package";
        screenVm.NewAppDisplayName = "Bad";
        await screenVm.InstallAppCommand.ExecuteAsync(null);
        Assert.True(screenVm.HasInstallAppError);

        screenVm.NewAppPackageId = "com.example.shop";
        screenVm.NewAppDisplayName = "Shop";
        screenVm.NewAppVersion = "2.0.0";
        await screenVm.InstallAppCommand.ExecuteAsync(null);
        Assert.False(screenVm.HasInstallAppError);
        var installed = screenVm.Apps.First(a => a.PackageId == "com.example.shop");

        var systemApp = screenVm.Apps.First(a => a.IsSystemApp);
        await screenVm.UninstallAppAsync(systemApp);
        Assert.True(screenVm.HasInstallAppError);

        await screenVm.UninstallAppAsync(installed);
        Assert.DoesNotContain(screenVm.Apps, a => a.PackageId == "com.example.shop");
    }

    [Fact]
    public async Task NewCloudPhoneViews_AndIcons_FollowAllRepoGuards()
    {
        await using var env = await PhoneUiTestEnv.CreateAsync();
        var cloudPhonesVm = env.CreateCloudPhonesViewModel();
        await cloudPhonesVm.QuickCreateAndroidCommand.ExecuteAsync(null);

        // Verify OsAndroid & OsIos are filled solid glyphs matching OsWindows/OsMacOs/OsLinux.
        Assert.True(AppIcon.IsFilledByDefault(AppIconCatalog.OsAndroid));
        Assert.True(AppIcon.IsFilledByDefault(AppIconCatalog.OsIos));
        Assert.False(AppIcon.IsFilledByDefault(AppIconCatalog.NavCloudPhones));
        Assert.False(AppIcon.IsFilledByDefault(AppIconCatalog.RotateScreen));

        // Verify MainWindowViewModel navigation & phone stats text.
        Assert.Equal(1, cloudPhonesVm.TotalCount);
        Assert.Equal("0/1", $"{cloudPhonesVm.RunningCount}/{cloudPhonesVm.TotalCount}");

        // Verify zero PathIcon & zero hardcoded hex colors in all new AXAML views.
        var desktopDir = FindDesktopDirectory();
        var newViews = new[]
        {
            "CloudPhonesView.axaml",
            "PhoneEditorDrawer.axaml",
            "VirtualPhoneScreenWindow.axaml",
        };
        var colorAttrRegex = HardcodedColorAttributeRegex();

        foreach (var viewName in newViews)
        {
            var path = Path.Combine(desktopDir, "Views", viewName);
            Assert.True(File.Exists(path), $"Missing view file: {viewName}");
            var content = File.ReadAllText(path);
            Assert.DoesNotContain("<PathIcon", content, StringComparison.Ordinal);
            Assert.False(colorAttrRegex.IsMatch(content), $"Hardcoded color found in {viewName}");
            Assert.Contains("x:DataType=", content, StringComparison.Ordinal);
        }

        // Verify Editor lists RedroidDocker as ready for Android and hides it for iOS.
        await env.PhoneManager.CreateAsync(new CreatePhoneProfileRequest { Name = "tmp", OsType = PhoneOsType.Android });
        var editorCheck = new PhoneEditorViewModel(env.PhoneManager, env.SpecGenerator, env.Proxies, env.Groups, env.Tags);
        await editorCheck.OpenForCreateAsync(PhoneOsType.Android);
        Assert.Contains(editorCheck.AvailableProviders, p => p.Value == BuiltInPhoneProviders.RedroidDockerId && p.Label.Contains("Sẵn sàng", StringComparison.Ordinal));
        editorCheck.SelectOsIosCommand.Execute(null);
        Assert.DoesNotContain(editorCheck.AvailableProviders, p => p.Value == BuiltInPhoneProviders.RedroidDockerId);

        // Save Redroid settings via CloudPhonesViewModel.
        var redroidItem = cloudPhonesVm.Providers.First(p => p.ProviderType == PhoneProviderType.RedroidDocker);
        Assert.True(redroidItem.IsRedroid);
        Assert.True(redroidItem.IsReady);
        redroidItem.RedroidImageName = "redroid/redroid:13.0.0-latest";
        redroidItem.RedroidGpuMode = "host";
        await cloudPhonesVm.SaveProviderSettingsCommand.ExecuteAsync(redroidItem);
        Assert.True(redroidItem.HasSaveStatus);
        var persistedRedroid = await env.PhoneProviders.GetByIdAsync(BuiltInPhoneProviders.RedroidDockerId);
        var parsedRedroidSettings = RedroidProviderSettings.FromJson(persistedRedroid!.CredentialsJson);
        Assert.Equal("redroid/redroid:13.0.0-latest", parsedRedroidSettings.ImageName);
        Assert.Equal("host", parsedRedroidSettings.GpuMode);

        // Validate polling interval & non-overlapping guard on VirtualPhoneScreenViewModel.
        var slowCapture = new SlowCapturePhoneManager(env.PhoneManager);
        var redroidPhone = new PhoneProfile
        {
            Id = Guid.NewGuid(),
            Name = "Slow Redroid",
            OsType = PhoneOsType.Android,
            ProviderId = BuiltInPhoneProviders.RedroidDockerId,
            DeviceSpec = env.SpecGenerator.Generate(PhoneOsType.Android, seed: 5),
        };
        using var redroidScreenVm = new VirtualPhoneScreenViewModel(
            redroidPhone,
            slowCapture,
            enableAutoPolling: false,
            apkFilePicker: () => Task.FromResult<string?>("/tmp/test-app.apk"));
        Assert.True(redroidScreenVm.IsRedroidProvider);
        Assert.Equal(TimeSpan.FromMilliseconds(400), redroidScreenVm.PollingInterval);

        var t1 = redroidScreenVm.RefreshScreenAndStateAsync();
        var t2 = redroidScreenVm.RefreshScreenAndStateAsync();
        await Task.WhenAll(t1, t2);
        Assert.Equal(1, slowCapture.MaxConcurrentCaptures);

        await redroidScreenVm.BrowseApkCommand.ExecuteAsync(null);
        Assert.Equal("/tmp/test-app.apk", redroidScreenVm.ApkFilePath);

        // Verify TabItem style keeps Telemetry / Ứng dụng / Nhật ký on a single row.
        var screenWindowXaml = File.ReadAllText(Path.Combine(desktopDir, "Views", "VirtualPhoneScreenWindow.axaml"));
        Assert.Contains("Selector=\"TabItem\"", screenWindowXaml, StringComparison.Ordinal);
        Assert.Contains("FontSize\" Value=\"13\"", screenWindowXaml, StringComparison.Ordinal);
        Assert.Contains("Mở Scrcpy (60 FPS)", screenWindowXaml, StringComparison.Ordinal);

        // Verify OpenScreenAsync uses ScrcpyLauncher when adb:// & available, and falls back to internal window when missing.
        var fakeScrcpy = new FakeScrcpyLauncher(available: true);
        var adbPhone = new PhoneProfile
        {
            Id = Guid.NewGuid(),
            Name = "ADB Phone",
            OsType = PhoneOsType.Android,
            ProviderId = BuiltInPhoneProviders.RedroidDockerId,
            DeviceSpec = env.SpecGenerator.Generate(PhoneOsType.Android, seed: 8),
        };
        var scrcpyMgr = new SlowCapturePhoneManager(env.PhoneManager);
        var scrcpyVm = new CloudPhonesViewModel(scrcpyMgr, env.SpecGenerator, env.Proxies, env.Groups, env.Tags, providerRepository: env.PhoneProviders, scrcpyLauncher: fakeScrcpy);
        await scrcpyVm.LoadAsync();
        var fallbackOpened = false;
        scrcpyVm.ScreenRequested += (_, _) => fallbackOpened = true;
        var adbRow = new PhoneRowViewModel(adbPhone, "Android Docker (Redroid)", true, "—", "—", "Direct", 1) { Status = PhoneStatus.Running };
        await scrcpyVm.OpenScreenCommand.ExecuteAsync(adbRow);
        Assert.True(fakeScrcpy.OpenCalled);
        Assert.False(fallbackOpened);

        var missingScrcpy = new FakeScrcpyLauncher(available: false);
        var fallbackVm = new CloudPhonesViewModel(scrcpyMgr, env.SpecGenerator, env.Proxies, env.Groups, env.Tags, providerRepository: env.PhoneProviders, scrcpyLauncher: missingScrcpy);
        await fallbackVm.LoadAsync();
        fallbackVm.ScreenRequested += (_, _) => fallbackOpened = true;
        await fallbackVm.OpenScreenCommand.ExecuteAsync(adbRow);
        Assert.True(fallbackOpened);
        Assert.Contains("sudo apt install -y adb scrcpy", fallbackVm.StatusMessage, StringComparison.Ordinal);

        // Validate new InputValidationHelper validators.
        Assert.NotEmpty(InputValidationHelper.ValidateLatitude("91", out _));
        Assert.Empty(InputValidationHelper.ValidateLatitude("10.8231", out var lat));
        Assert.Equal(10.8231, lat, 4);
        Assert.NotEmpty(InputValidationHelper.ValidateLongitude("-181", out _));
        Assert.NotEmpty(InputValidationHelper.ValidateMcc("45"));
        Assert.Empty(InputValidationHelper.ValidateMcc("452"));
        Assert.NotEmpty(InputValidationHelper.ValidateMnc("1"));
        Assert.Empty(InputValidationHelper.ValidateMnc("04"));
        Assert.NotEmpty(InputValidationHelper.ValidatePackageId("nospace"));
        Assert.Empty(InputValidationHelper.ValidatePackageId("com.example.app"));
    }

    private static string FindDesktopDirectory()
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(Task51CloudPhoneUiTests).Assembly.Location)!);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "ManagerProfile.Desktop");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/ManagerProfile.Desktop.");
    }

    [GeneratedRegex(@"(?:Background|Foreground|BorderBrush|Fill|Stroke)\s*=\s*""#[0-9A-Fa-f]{3,8}""")]
    private static partial Regex HardcodedColorAttributeRegex();

    private sealed class FakeScrcpyLauncher(bool available) : IScrcpyLauncher
    {
        public bool OpenCalled { get; private set; }
        public Task<ScrcpyAvailabilityResult> CheckAvailabilityAsync(string? adbBinary = null, string? scrcpyBinary = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScrcpyAvailabilityResult(available, available ? "adb" : null, available ? "scrcpy" : null, available ? "1.25" : null, "sudo apt install -y adb scrcpy"));
        public Task<ScrcpySession> OpenAsync(PhoneProfile profile, string adbEndpoint, ScrcpyLaunchOptions? options = null, CancellationToken cancellationToken = default)
        {
            OpenCalled = true;
            return Task.FromResult(new ScrcpySession(profile.Id, adbEndpoint, 1234, DateTimeOffset.UtcNow));
        }
        public bool IsRunning(Guid phoneId) => OpenCalled;
        public Task CloseAsync(Guid phoneId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class SlowCapturePhoneManager(IPhoneManagerService inner) : IPhoneManagerService
    {
        private int _inFlight;
        public int MaxConcurrentCaptures { get; private set; }

        public async Task<PhoneScreenCaptureResult> CaptureScreenAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var now = Interlocked.Increment(ref _inFlight);
            if (now > MaxConcurrentCaptures) MaxConcurrentCaptures = now;
            try
            {
                await Task.Delay(50, cancellationToken);
                return new PhoneScreenCaptureResult(PngSignature, 1080, 2340, PhoneScreenOrientation.Portrait, DateTimeOffset.UtcNow);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        public Task<PhoneTelemetry?> GetTelemetryAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<PhoneTelemetry?>(new PhoneTelemetry(10, 1000, 4096, 90, true, "WiFi", 5, 10));
        public Task<IReadOnlyList<InstalledPhoneApp>> ListAppsAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<InstalledPhoneApp>>([]);
        public Task<IReadOnlyList<PhoneEventLogEntry>> GetEventLogAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PhoneEventLogEntry>>([]);
        public PhoneRuntimeSession? GetSession(Guid id) =>
            new(id, PhoneProviderType.RedroidDocker, PhoneStatus.Running, "adb://127.0.0.1:15555", null, DateTimeOffset.UtcNow);

        public event EventHandler<PhoneBootstrapProgressEventArgs>? BootstrapProgressChanged { add { } remove { } }
        public Task<IReadOnlyList<(PhoneProviderConfig Config, PhoneProviderCapabilities Capabilities)>> GetProvidersAsync(CancellationToken ct = default) => inner.GetProvidersAsync(ct);
        public Task<PhoneProviderTestResult> TestProviderConnectionAsync(Guid providerId, CancellationToken ct = default) => inner.TestProviderConnectionAsync(providerId, ct);
        public Task<IReadOnlyList<PhoneProfile>> ListAsync(PhoneQueryFilter? filter = null, CancellationToken ct = default) => inner.ListAsync(filter, ct);
        public Task<PhoneProfile?> GetByIdAsync(Guid id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);
        public Task<PhoneProfile> CreateAsync(CreatePhoneProfileRequest request, CancellationToken ct = default) => inner.CreateAsync(request, ct);
        public Task<PhoneProfile> UpdateAsync(Guid id, UpdatePhoneProfileRequest request, CancellationToken ct = default) => inner.UpdateAsync(id, request, ct);
        public Task<PhoneProfile> CloneAsync(Guid id, string? newName = null, CancellationToken ct = default) => inner.CloneAsync(id, newName, ct);
        public Task<bool> DeleteAsync(Guid id, bool force = false, CancellationToken ct = default) => inner.DeleteAsync(id, force, ct);
        public Task<PhoneRuntimeSession> StartAsync(Guid id, CancellationToken ct = default) => inner.StartAsync(id, ct);
        public PhoneBootstrapInstallSummary? GetLastBootstrapSummary(Guid id) => inner.GetLastBootstrapSummary(id);
        public Task<PhoneBootstrapInstallSummary> RetryBootstrapAppsAsync(Guid id, CancellationToken ct = default) => inner.RetryBootstrapAppsAsync(id, ct);
        public Task<bool> StopAsync(Guid id, CancellationToken ct = default) => inner.StopAsync(id, ct);
        public Task<PhoneRuntimeSession> RebootAsync(Guid id, CancellationToken ct = default) => inner.RebootAsync(id, ct);
        public Task<InstalledPhoneApp> InstallAppAsync(Guid id, PhoneInstallAppRequest request, CancellationToken ct = default) => inner.InstallAppAsync(id, request, ct);
        public Task<bool> UninstallAppAsync(Guid id, string packageId, CancellationToken ct = default) => inner.UninstallAppAsync(id, packageId, ct);
        public Task SendInputAsync(Guid id, PhoneInputCommand command, CancellationToken ct = default) => inner.SendInputAsync(id, command, ct);
        public Task StopAllAsync(CancellationToken ct = default) => inner.StopAllAsync(ct);
    }

    private sealed class PhoneUiTestEnv : IAsyncDisposable
    {
        private readonly string _tempDir;
        private readonly SqliteConnectionFactory _factory;

        public SqliteProxyRepository Proxies { get; }
        public SqliteGroupRepository Groups { get; }
        public SqliteTagRepository Tags { get; }
        public SqlitePhoneProviderRepository PhoneProviders { get; }
        public MobileDeviceSpecGenerator SpecGenerator { get; } = new();
        public PhoneManagerService PhoneManager { get; }

        private PhoneUiTestEnv(
            string tempDir,
            SqliteConnectionFactory factory,
            SqliteProxyRepository proxies,
            SqliteGroupRepository groups,
            SqliteTagRepository tags,
            SqlitePhoneProviderRepository phoneProviders,
            PhoneManagerService phoneManager)
        {
            _tempDir = tempDir;
            _factory = factory;
            Proxies = proxies;
            Groups = groups;
            Tags = tags;
            PhoneProviders = phoneProviders;
            PhoneManager = phoneManager;
        }

        public static async Task<PhoneUiTestEnv> CreateAsync()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileT51Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "t51.db")));
            await new DatabaseMigrator(factory).InitializeAsync();

            var proxies = new SqliteProxyRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var tags = new SqliteTagRepository(factory);
            var phoneProviders = new SqlitePhoneProviderRepository(factory);
            var phoneProfiles = new SqlitePhoneProfileRepository(factory);
            var pathProvider = new ProfileStoragePathProvider(Path.Combine(tempDir, "profiles"));
            var specGenerator = new MobileDeviceSpecGenerator();
            IPhoneProvider[] adapters = [new SimulatedPhoneProvider(pathProvider), .. Stage2StubPhoneProvider.CreateAll()];
            var phoneManager = new PhoneManagerService(
                phoneProviders,
                phoneProfiles,
                proxies,
                groups,
                tags,
                pathProvider,
                specGenerator,
                adapters);

            return new PhoneUiTestEnv(tempDir, factory, proxies, groups, tags, phoneProviders, phoneManager);
        }

        public CloudPhonesViewModel CreateCloudPhonesViewModel() =>
            new(PhoneManager, SpecGenerator, Proxies, Groups, Tags, providerRepository: PhoneProviders);

        public async ValueTask DisposeAsync()
        {
            await PhoneManager.StopAllAsync();
            _factory.ClearPools();
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
    }
}
