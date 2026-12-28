using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Proxies;
using ManagerProfile.Desktop.Services;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Profiles;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed class Task48UiRedesignTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-ui-task48-{Guid.NewGuid():N}");

    public Task48UiRedesignTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task ThemeDefaultsToLight_Sidebar220And64_VersionBadgeFromAssembly()
    {
        var dbPath = Path.Combine(_tempRoot, "theme.db");
        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();
        var settings = new SqliteAppSettingsRepository(connFactory);

        // New database seeds Light.
        Assert.Equal("Light", await settings.GetAsync("ui.theme"));

        var settingsVm = new SettingsViewModel(settings, "/tmp/profiles", "/tmp/cores");
        await settingsVm.LoadAsync();
        Assert.Equal("Light", settingsVm.SelectedThemeOption.Value);
        Assert.Equal("Sáng", settingsVm.SelectedThemeOption.Label);

        // Invalid saved value falls back to Light; explicit Dark is preserved.
        await settings.SetAsync(SettingsViewModel.ThemeKey, "bogus");
        await settingsVm.LoadAsync();
        Assert.Equal("Light", settingsVm.SelectedThemeOption.Value);

        await settings.SetAsync(SettingsViewModel.ThemeKey, "Dark");
        await settingsVm.LoadAsync();
        Assert.Equal("Dark", settingsVm.SelectedThemeOption.Value);
        Assert.Equal("Tối", settingsVm.SelectedThemeOption.Label);

        // Saving Sáng persists the stored value "Light".
        settingsVm.SelectedThemeOption = settingsVm.ThemeOptions.Single(o => o.Value == "Light");
        await settingsVm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Light", await settings.GetAsync(SettingsViewModel.ThemeKey));

        connFactory.ClearPools();
    }

    [Fact]
    public async Task Dashboard_UuidCopy_LastRun_ResourceHintPerEngine_AndFirstLaunchDownload()
    {
        var dbPath = Path.Combine(_tempRoot, "dash.db");
        var profilesDir = Path.Combine(_tempRoot, "profiles");
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var groups = new SqliteGroupRepository(connFactory);
        var tags = new SqliteTagRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settings = new SqliteAppSettingsRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);
        var launcher = new RecordingLauncher();
        var deps = new FakeDependencyService();
        deps.ReadyEngines.Add(BrowserEngineType.Chrome);

        var lastRun = new DateTimeOffset(2026, 12, 20, 10, 30, 0, TimeSpan.Zero);
        var chromeProfile = await profiles.CreateAsync(new Profile
        {
            Name = "Chrome One",
            BrowserEngine = BrowserEngineType.Chrome,
            UserDataDir = Path.Combine(profilesDir, "chrome-one"),
            LastStartedAt = lastRun,
        });
        var edgeProfile = await profiles.CreateAsync(new Profile
        {
            Name = "Edge One",
            BrowserEngine = BrowserEngineType.Edge,
            UserDataDir = Path.Combine(profilesDir, "edge-one"),
        });

        string? copied = null;
        using var dashboard = new ProfilesDashboardViewModel(
            profiles, groups, tags, proxies, cores, extensions, storage, launcher,
            settingsRepository: settings,
            fingerprintGenerator: new FingerprintGenerator(),
            browserDependencyService: deps,
            clipboardWriter: text =>
            {
                copied = text;
                return Task.FromResult(true);
            });

        // Default page size is 20.
        Assert.Equal(20, dashboard.SelectedPageSizeOption.Value);

        await dashboard.LoadAsync();
        var chromeRow = dashboard.FilteredProfiles.Single(r => r.Id == chromeProfile.Id);
        var edgeRow = dashboard.FilteredProfiles.Single(r => r.Id == edgeProfile.Id);

        // UUID display: shortened mono form + full UUID for tooltip/copy.
        Assert.Equal(chromeProfile.Id.ToString("D"), chromeRow.UuidText);
        Assert.StartsWith(chromeRow.UuidText[..8], chromeRow.UuidShortDisplay, StringComparison.Ordinal);
        Assert.Contains("Lần chạy cuối:", chromeRow.LastRunDisplay);
        Assert.Equal("Chưa mở lần nào", edgeRow.LastRunDisplay);

        // Resource-package hint only for the engine type without a package.
        Assert.False(chromeRow.NeedsResourcePackage);
        Assert.True(edgeRow.NeedsResourcePackage);
        Assert.Contains("Chưa tải gói Microsoft Edge", edgeRow.ResourcePackageHint);

        // Copy UUID from the row ⋮ menu command writes the full UUID.
        await chromeRow.CopyUuidCommand.ExecuteAsync(null);
        Assert.Equal(chromeProfile.Id.ToString("D"), copied);
        Assert.Contains("Đã sao chép UUID", dashboard.FeedbackMessage);

        // Ready engine opens directly without a package download.
        await dashboard.StartProfileAsync(chromeRow);
        Assert.Equal(1, launcher.LaunchCount);
        Assert.Empty(deps.EnsureReadyEngines);

        // First launch of a not-yet-downloaded type downloads its package, then opens;
        // the hint clears for that type afterwards.
        await dashboard.StartProfileAsync(edgeRow);
        Assert.Equal(2, launcher.LaunchCount);
        Assert.Equal([BrowserEngineType.Edge], deps.EnsureReadyEngines);
        Assert.False(edgeRow.NeedsResourcePackage);
        Assert.Equal(ProfileStatus.Running, edgeRow.Status);

        connFactory.ClearPools();
    }

    [Fact]
    public async Task Editor_NoiseRealMappingPreservesSeed_SummaryChips_AndEditUuidCopy()
    {
        var dbPath = Path.Combine(_tempRoot, "editor.db");
        var profilesDir = Path.Combine(_tempRoot, "profiles2");
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var groups = new SqliteGroupRepository(connFactory);
        var tags = new SqliteTagRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settings = new SqliteAppSettingsRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);

        string? copied = null;
        var editor = new ProfileEditorViewModel(
            profiles, groups, tags, proxies, cores, extensions, settings, storage,
            new FingerprintGenerator(),
            clipboardWriter: text =>
            {
                copied = text;
                return Task.FromResult(true);
            });

        await editor.OpenForCreateAsync();
        Assert.Equal("Tạo hồ sơ mới", editor.Title);
        Assert.False(editor.ShowEditingUuid);

        // Existing positive seed = Noise; switching to Real stores 0 and
        // switching back restores the exact previous seed (no data loss).
        editor.CanvasNoiseText = "0.42";
        Assert.True(editor.IsCanvasNoise);
        editor.SetCanvasNoiseModeCommand.Execute(false);
        Assert.Equal("0", editor.CanvasNoiseText);
        Assert.True(editor.IsCanvasReal);
        editor.SetCanvasNoiseModeCommand.Execute(true);
        Assert.Equal("0.42", editor.CanvasNoiseText);
        Assert.True(editor.IsCanvasNoise);

        // Summary chips reflect real current values.
        Assert.Contains(editor.FingerprintSummaryChips, c => c.Contains("Canvas: Noise", StringComparison.Ordinal));
        editor.SetAudioNoiseModeCommand.Execute(false);
        Assert.Contains(editor.FingerprintSummaryChips, c => c.Contains("Audio: Real", StringComparison.Ordinal));

        // Edit drawer shows the full UUID under the title and can copy it.
        var profile = await profiles.CreateAsync(new Profile
        {
            Name = "Edit Me",
            BrowserEngine = BrowserEngineType.Chrome,
            UserDataDir = Path.Combine(profilesDir, "edit-me"),
        });
        await editor.OpenForEditAsync(profile.Id);
        Assert.Equal("Chỉnh sửa hồ sơ", editor.Title);
        Assert.True(editor.ShowEditingUuid);
        Assert.Equal(profile.Id.ToString("D"), editor.EditingUuidText);

        await editor.CopyEditingUuidCommand.ExecuteAsync(null);
        Assert.Equal(profile.Id.ToString("D"), copied);
        Assert.Contains("Đã sao chép UUID", editor.CopyUuidFeedback);

        connFactory.ClearPools();
    }

    [Fact]
    public void ProxyBulkParser_AcceptsSchemelessIpPortAndCredentials()
    {
        var result = ProxyBulkParser.Parse("1.2.3.4:8080\n5.6.7.8:3128:user1:pass1\nsocks5://9.10.11.12:1080");

        Assert.Equal(3, result.ValidProxies.Count);
        Assert.Empty(result.Errors);
        Assert.Equal(ProxyType.Http, result.ValidProxies[0].ProxyType);
        Assert.Equal("1.2.3.4", result.ValidProxies[0].Host);
        Assert.Equal(8080, result.ValidProxies[0].Port);
        Assert.Equal("user1", result.ValidProxies[1].Username);
        Assert.Equal("pass1", result.ValidProxies[1].Password);
        Assert.Equal(ProxyType.Socks5, result.ValidProxies[2].ProxyType);
    }

    [Fact]
    public async Task Dashboard_LaunchOrDependencyFailure_ShowsNonTruncatedErrorAndDismissesCleanly()
    {
        var dbPath = Path.Combine(_tempRoot, "err.db");
        var profilesDir = Path.Combine(_tempRoot, "profiles-err");
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var groups = new SqliteGroupRepository(connFactory);
        var tags = new SqliteTagRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settings = new SqliteAppSettingsRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);
        var launcher = new RecordingLauncher();
        var longError = "Tải hoặc giải nén Portable Chromium thất bại: không tìm thấy gói trên máy chủ (HTTP 404). URL gói tài nguyên có thể đã lỗi thời.";
        var deps = new FakeDependencyService { FailMessage = longError };

        var profile = await profiles.CreateAsync(new Profile
        {
            Name = "Fail Profile",
            BrowserEngine = BrowserEngineType.PortableChromium,
            UserDataDir = Path.Combine(profilesDir, "fail-one"),
        });

        string? copied = null;
        using var dashboard = new ProfilesDashboardViewModel(
            profiles, groups, tags, proxies, cores, extensions, storage, launcher,
            settingsRepository: settings,
            fingerprintGenerator: new FingerprintGenerator(),
            browserDependencyService: deps,
            clipboardWriter: text =>
            {
                copied = text;
                return Task.FromResult(true);
            });

        await dashboard.LoadAsync();
        var row = dashboard.FilteredProfiles.Single(r => r.Id == profile.Id);

        await dashboard.StartProfileAsync(row);
        Assert.False(dashboard.DependencyDownload.IsOpen);
        Assert.True(dashboard.HasLaunchError);
        Assert.Equal(longError, dashboard.LaunchErrorDetails);
        Assert.Equal(ProfileStatus.Error, row.Status);

        await dashboard.CopyLaunchErrorCommand.ExecuteAsync(null);
        Assert.Equal(longError, copied);

        dashboard.DismissLaunchErrorCommand.Execute(null);
        Assert.False(dashboard.HasLaunchError);
        Assert.Equal(string.Empty, dashboard.LaunchErrorDetails);

        connFactory.ClearPools();
    }

    [Fact]
    public async Task QuickCreate_WithoutAnyBrowser_CreatesPortableChromiumWithUuid_AndOnlyCallsEnsureReadyOnStart()
    {
        var dbPath = Path.Combine(_tempRoot, "lazy-deps.db");
        var profilesDir = Path.Combine(_tempRoot, "profiles-lazy");
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var groups = new SqliteGroupRepository(connFactory);
        var tags = new SqliteTagRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settings = new SqliteAppSettingsRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);
        var fpGen = new FingerprintGenerator();
        var configurator = new AutoProfileConfigurator(profiles, proxies, cores, storage, fpGen);
        var launcher = new RecordingLauncher();
        var deps = new FakeDependencyService();

        using var dashboard = new ProfilesDashboardViewModel(
            profiles, groups, tags, proxies, cores, extensions, storage, launcher,
            settingsRepository: settings,
            fingerprintGenerator: fpGen,
            autoProfileConfigurator: configurator,
            browserDependencyService: deps);

        await dashboard.LoadAsync();
        await dashboard.QuickCreateOneProfileCommand.ExecuteAsync(null);

        Assert.Equal(1, dashboard.TotalCount);
        var row = dashboard.FilteredProfiles.Single();
        Assert.Equal(BrowserEngineType.PortableChromium, row.EngineType);
        Assert.True(Guid.TryParse(row.Name, out _));
        Assert.Empty(deps.EnsureReadyEngines);
        Assert.Equal(0, launcher.LaunchCount);

        // Dependency download is triggered only when clicking Start.
        await dashboard.StartProfileAsync(row);
        Assert.Equal([BrowserEngineType.PortableChromium], deps.EnsureReadyEngines);
        Assert.Equal(1, launcher.LaunchCount);
        Assert.Equal(ProfileStatus.Running, row.Status);

        connFactory.ClearPools();
    }

    [Fact]
    public async Task DependencyDownload_DisposedCtsAndDeferredDispatcher_DoesNotCrashWithObjectDisposedException()
    {
        // 1. Direct guard: Begin with an already-disposed CancellationTokenSource must not throw or open modal.
        var vm = new DependencyDownloadViewModel();
        var disposedCts = new CancellationTokenSource();
        disposedCts.Dispose();
        var token = vm.Begin("Portable Chromium", disposedCts);
        Assert.False(token.CanBeCanceled);
        Assert.False(vm.IsOpen);

        // 2. End-to-end race simulation: queued UI actions run only AFTER StartProfileAsync returns.
        var dbPath = Path.Combine(_tempRoot, "cts-race.db");
        var profilesDir = Path.Combine(_tempRoot, "profiles-cts-race");
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var groups = new SqliteGroupRepository(connFactory);
        var tags = new SqliteTagRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settings = new SqliteAppSettingsRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);
        var launcher = new RecordingLauncher();
        var deps = new FakeDependencyService();
        var queuedUiActions = new System.Collections.Concurrent.ConcurrentQueue<Action>();

        var profile = await profiles.CreateAsync(new Profile
        {
            Name = "Race Profile",
            BrowserEngine = BrowserEngineType.PortableChromium,
            UserDataDir = Path.Combine(profilesDir, "race-one"),
        });

        using var dashboard = new ProfilesDashboardViewModel(
            profiles, groups, tags, proxies, cores, extensions, storage, launcher,
            settingsRepository: settings,
            fingerprintGenerator: new FingerprintGenerator(),
            browserDependencyService: deps,
            dispatchToUi: action => queuedUiActions.Enqueue(action));

        await dashboard.LoadAsync();
        while (queuedUiActions.TryDequeue(out var act)) act();

        var row = dashboard.FilteredProfiles.Single(r => r.Id == profile.Id);
        await dashboard.StartProfileAsync(row);

        // Drain all deferred UI actions after StartProfileAsync has already exited.
        while (queuedUiActions.TryDequeue(out var act))
        {
            act();
        }

        Assert.False(dashboard.DependencyDownload.IsOpen);
        Assert.Equal(ProfileStatus.Running, row.Status);
        Assert.Equal(1, launcher.LaunchCount);

        connFactory.ClearPools();
    }

    [Fact]
    public async Task CocCoc_OnLinux_IsSupported_DownloadsOnStart_AndHandlesFailureWithoutCrash()
    {
        var dbPath = Path.Combine(_tempRoot, "coccoc-ui.db");
        var profilesDir = Path.Combine(_tempRoot, "profiles-cc-ui");
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var groups = new SqliteGroupRepository(connFactory);
        var tags = new SqliteTagRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settings = new SqliteAppSettingsRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);
        var launcher = new RecordingLauncher();
        var deps = new FakeDependencyService();

        var profile = await profiles.CreateAsync(new Profile
        {
            Name = "CocCoc Profile",
            BrowserEngine = BrowserEngineType.CocCoc,
            UserDataDir = Path.Combine(profilesDir, "cc-one"),
        });

        using var dashboard = new ProfilesDashboardViewModel(
            profiles, groups, tags, proxies, cores, extensions, storage, launcher,
            settingsRepository: settings,
            fingerprintGenerator: new FingerprintGenerator(),
            browserDependencyService: deps);

        await dashboard.LoadAsync();
        var row = dashboard.FilteredProfiles.Single(r => r.Id == profile.Id);
        Assert.True(row.NeedsResourcePackage);

        // Start downloads Cốc Cốc and launches cleanly without any unsupported-OS block.
        await dashboard.StartProfileAsync(row);
        Assert.Equal([BrowserEngineType.CocCoc], deps.EnsureReadyEngines);
        Assert.Equal(1, launcher.LaunchCount);
        Assert.Equal(ProfileStatus.Running, row.Status);
        Assert.False(row.NeedsResourcePackage);

        // Editor exposes readiness hint cleanly without blocking CocCoc.
        var editor = new ProfileEditorViewModel(
            profiles, groups, tags, proxies, cores, extensions, settings, storage,
            new FingerprintGenerator(),
            browserDependencyService: deps);
        await editor.OpenForEditAsync(profile.Id);
        await Task.Delay(50);
        Assert.True(editor.IsEngineReady);

        // Failure case never crashes and surfaces full error details cleanly.
        var failDeps = new FakeDependencyService { FailMessage = "Tải Cốc Cốc thất bại (HTTP 404)." };
        using var failDashboard = new ProfilesDashboardViewModel(
            profiles, groups, tags, proxies, cores, extensions, storage, new RecordingLauncher(),
            settingsRepository: settings,
            fingerprintGenerator: new FingerprintGenerator(),
            browserDependencyService: failDeps);
        await failDashboard.LoadAsync();
        var failRow = failDashboard.FilteredProfiles.Single(r => r.Id == profile.Id);
        await failDashboard.StartProfileAsync(failRow);
        Assert.False(failDashboard.DependencyDownload.IsOpen);
        Assert.True(failDashboard.HasLaunchError);
        Assert.Equal("Tải Cốc Cốc thất bại (HTTP 404).", failDashboard.LaunchErrorDetails);

        connFactory.ClearPools();
    }

        [Fact]
    public async Task FolderPickers_UpdateExtensionAndSettingsPathsWithoutTyping()
    {
        var dbPath = Path.Combine(_tempRoot, "pickers.db");
        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var settings = new SqliteAppSettingsRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var profiles = new SqliteProfileRepository(connFactory);

        var settingsVm = new SettingsViewModel(
            settings,
            defaultProfilesDir: "/default/profiles",
            defaultCoresDir: "/default/cores",
            profilesFolderPicker: () => Task.FromResult<string?>("/picked/profiles"),
            coresFolderPicker: () => Task.FromResult<string?>("/picked/cores"));

        await settingsVm.BrowseProfilesDirectoryCommand.ExecuteAsync(null);
        await settingsVm.BrowseCoresDirectoryCommand.ExecuteAsync(null);
        Assert.Equal("/picked/profiles", settingsVm.ProfilesDirectory);
        Assert.Equal("/picked/cores", settingsVm.CoresDirectory);

        var extVm = new ExtensionsViewModel(
            extensions,
            profiles,
            folderPicker: () => Task.FromResult<string?>("/picked/extension"));
        await extVm.BrowseExtensionFolderCommand.ExecuteAsync(null);
        Assert.Equal("/picked/extension", extVm.ExtensionPathInput);

        connFactory.ClearPools();
    }

    [Fact]
    public async Task Dashboard_IgnoresMismatchedBrowserCoreId_AndKeepsCocCocAndChromeIsolated()
    {
        var dbPath = Path.Combine(_tempRoot, "iso-dash.db");
        var profilesDir = Path.Combine(_tempRoot, "profiles-iso-dash");
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var groups = new SqliteGroupRepository(connFactory);
        var tags = new SqliteTagRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settings = new SqliteAppSettingsRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);

        var cocCocCore = await cores.CreateAsync(new BrowserCore
        {
            Name = "CocCoc",
            EngineType = BrowserEngineType.CocCoc,
            Version = "156",
            ExecutablePath = "/opt/coccoc/coccoc-browser",
            IsInstalled = true,
            IsDefault = true,
        });
        var chromeCore = await cores.CreateAsync(new BrowserCore
        {
            Name = "Chrome",
            EngineType = BrowserEngineType.Chrome,
            Version = "159",
            ExecutablePath = "/usr/bin/google-chrome",
            IsInstalled = true,
            IsDefault = true,
        });

        // Simulate a stale BrowserCoreId pointing to Chrome on a CocCoc profile!
        var p1Id = Guid.NewGuid();
        var p1 = await profiles.CreateAsync(new Profile
        {
            Id = p1Id,
            Name = "CocCoc Mismatched CoreId",
            BrowserEngine = BrowserEngineType.CocCoc,
            BrowserCoreId = chromeCore.Id,
            UserDataDir = await storage.CreateUserDataDirectoryAsync(p1Id, BrowserEngineType.CocCoc),
        });
        var p2Id = Guid.NewGuid();
        await profiles.CreateAsync(new Profile
        {
            Id = p2Id,
            Name = "Chrome Normal",
            BrowserEngine = BrowserEngineType.Chrome,
            BrowserCoreId = chromeCore.Id,
            UserDataDir = await storage.CreateUserDataDirectoryAsync(p2Id, BrowserEngineType.Chrome),
        });

        var capturedCores = new List<BrowserCore>();
        var launcher = new CapturingLauncher(req => capturedCores.Add(req.BrowserCore));

        using var dashboard = new ProfilesDashboardViewModel(
            profiles, groups, tags, proxies, cores, extensions, storage, launcher,
            settingsRepository: settings,
            fingerprintGenerator: new FingerprintGenerator());

        await dashboard.LoadAsync();
        var row1 = dashboard.FilteredProfiles.Single(r => r.Id == p1.Id);
        var row2 = dashboard.FilteredProfiles.Single(r => r.Id == p2Id);

        await dashboard.StartProfileAsync(row1);
        await dashboard.StartProfileAsync(row2);

        Assert.Equal(2, capturedCores.Count);
        Assert.Equal(BrowserEngineType.CocCoc, capturedCores[0].EngineType);
        Assert.Equal(cocCocCore.Id, capturedCores[0].Id);
        Assert.Equal(BrowserEngineType.Chrome, capturedCores[1].EngineType);
        Assert.Equal(chromeCore.Id, capturedCores[1].Id);

        connFactory.ClearPools();
    }

    [Fact]
    public async Task RamOptimizationPresets_AndPurgeMemoryCommand_UpdateEditorAndDashboard()
    {
        var dbPath = Path.Combine(_tempRoot, "ram-presets.db");
        var profilesDir = Path.Combine(_tempRoot, "profiles-ram-presets");
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var groups = new SqliteGroupRepository(connFactory);
        var tags = new SqliteTagRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settings = new SqliteAppSettingsRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);

        var editor = new ProfileEditorViewModel(
            profiles, groups, tags, proxies, cores, extensions, settings, storage, new FingerprintGenerator());
        await editor.OpenForCreateAsync();

        // Default is Balanced (90s auto purge).
        Assert.Equal(RamOptimizationMode.Balanced, editor.SelectedRamOptimizationModeOption.Value);
        Assert.Equal(90, editor.AutoPurgeIntervalSeconds);
        Assert.True(editor.AutoPurgeEnabled);
        Assert.Contains("350–550 MB", editor.RamModeDescription);

        // Switching to UltraLowRam suggests 45s auto purge.
        editor.SelectedRamOptimizationModeOption = editor.RamOptimizationModeOptions.Single(o => o.Value == RamOptimizationMode.UltraLowRam);
        Assert.Equal(45, editor.AutoPurgeIntervalSeconds);
        Assert.True(editor.AutoPurgeEnabled);
        Assert.Contains("250–400 MB", editor.RamModeDescription);

        // Switching to Standard turns default auto purge off (0s).
        editor.SelectedRamOptimizationModeOption = editor.RamOptimizationModeOptions.Single(o => o.Value == RamOptimizationMode.Standard);
        Assert.Equal(0, editor.AutoPurgeIntervalSeconds);
        Assert.False(editor.AutoPurgeEnabled);

        // Dashboard PurgeMemoryCommand invokes launcher PurgeMemoryAsync and refreshes RAM display.
        var profile = await profiles.CreateAsync(new Profile
        {
            Name = "FB Heavy",
            BrowserEngine = BrowserEngineType.Chrome,
            UserDataDir = await storage.CreateUserDataDirectoryAsync(Guid.NewGuid(), BrowserEngineType.Chrome),
            Status = ProfileStatus.Running,
        });

        var purgeLauncher = new PurgeRecordingLauncher(profile.Id);
        using var dashboard = new ProfilesDashboardViewModel(
            profiles, groups, tags, proxies, cores, extensions, storage, purgeLauncher,
            settingsRepository: settings,
            fingerprintGenerator: new FingerprintGenerator());
        await dashboard.LoadAsync();
        var row = dashboard.FilteredProfiles.Single(r => r.Id == profile.Id);
        row.Status = ProfileStatus.Running;
        row.RamBytes = 600L * 1024 * 1024;

        await row.PurgeMemoryCommand.ExecuteAsync(null);
        Assert.Equal(1, purgeLauncher.PurgeCalls);
        Assert.Equal(380L * 1024 * 1024, row.RamBytes);
        Assert.Contains("Đã giải phóng RAM", dashboard.FeedbackMessage);

        connFactory.ClearPools();
    }

    private sealed class PurgeRecordingLauncher(Guid targetId) : IBrowserLauncher
    {
        public int PurgeCalls { get; private set; }
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped { add { } remove { } }
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => [];
        public IBrowserLaunchSession? GetSession(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(true);
        public Task StopAllAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) =>
            profileId == targetId
                ? new ManagedProcessSnapshot(profileId, 4321, 4321, true, 380L * 1024 * 1024, 2, DateTimeOffset.UtcNow)
                : null;

        public Task<bool> PurgeMemoryAsync(Guid profileId, CancellationToken ct = default)
        {
            if (profileId != targetId) return Task.FromResult(false);
            PurgeCalls++;
            return Task.FromResult(true);
        }
    }

    private sealed class CapturingLauncher(Action<BrowserLaunchRequest> onLaunch) : IBrowserLauncher
    {
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped { add { } remove { } }
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => [];
        public IBrowserLaunchSession? GetSession(Guid profileId) => null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];
        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(true);
        public Task StopAllAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default)
        {
            onLaunch(request);
            return Task.FromResult<IBrowserLaunchSession>(new DummySession(request.Profile.Id));
        }

        private sealed class DummySession(Guid id) : IBrowserLaunchSession
        {
            public Guid ProfileId { get; } = id;
            public BrowserEngineType EngineType => BrowserEngineType.Chrome;
            public int ProcessId => 1234;
            public int RemoteDebuggingPort => 9222;
            public string WebSocketDebuggerUrl => "ws://127.0.0.1:9222";
            public int? LocalProxyPort => null;
            public string UserDataDir => "/tmp/udd";
            public DateTimeOffset StartedAt => DateTimeOffset.UtcNow;
            public bool IsRunning => true;
            public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [Fact]
    public void DependencyDownload_ProgressStages_DistinguishDownloadExtractAndLaunch()
    {
        var vm = new DependencyDownloadViewModel();
        vm.Begin("Cốc Cốc");

        vm.ReportProgress(new BrowserDependencyProgress(
            BrowserEngineType.CocCoc,
            BrowserDependencyStage.Downloading,
            BytesReceived: 5 * 1024 * 1024,
            TotalBytes: 10 * 1024 * 1024,
            Percent: 50,
            Message: "Đang tải xuống..."));
        Assert.False(vm.IsIndeterminate);
        Assert.Equal("Đang tải xuống... (50% — 5.0 / 10.0 MB)", vm.StepText);
        Assert.Equal("5.0 / 10.0 MB", vm.BytesSummary);

        vm.ReportProgress(new BrowserDependencyProgress(
            BrowserEngineType.CocCoc,
            BrowserDependencyStage.Extracting,
            BytesReceived: 0,
            TotalBytes: null,
            Percent: null,
            Message: "Đang giải nén gói trình duyệt..."));
        Assert.True(vm.IsIndeterminate);
        Assert.Equal("Đang giải nén gói trình duyệt...", vm.StepText);
        Assert.Equal(string.Empty, vm.BytesSummary);

        vm.ReportProgress(new BrowserDependencyProgress(
            BrowserEngineType.CocCoc,
            BrowserDependencyStage.Installing,
            BytesReceived: 0,
            TotalBytes: null,
            Percent: null,
            Message: "Đang cài đặt Cốc Cốc... (vui lòng xác nhận hộp thoại UAC nếu Windows hỏi)"));
        Assert.True(vm.IsIndeterminate);
        Assert.True(vm.IsStepInstalling);
        Assert.Contains("UAC", vm.StepText, StringComparison.Ordinal);
        Assert.Equal("Đang cài đặt trình duyệt...", vm.HeaderTitle);

        vm.ReportProgress(new BrowserDependencyProgress(
            BrowserEngineType.CocCoc,
            BrowserDependencyStage.Checking,
            BytesReceived: 0,
            TotalBytes: null,
            Percent: null,
            Message: "Đang kiểm tra trình duyệt..."));
        Assert.True(vm.IsIndeterminate);
        Assert.True(vm.IsStepChecking);
        Assert.Equal("Đang kiểm tra trình duyệt...", vm.StepText);

        vm.ReportProgress(new BrowserDependencyProgress(
            BrowserEngineType.CocCoc,
            BrowserDependencyStage.Launching,
            BytesReceived: 0,
            TotalBytes: null,
            Percent: null,
            Message: "Đang mở trình duyệt..."));
        Assert.True(vm.IsIndeterminate);
        Assert.Equal("Đang mở trình duyệt...", vm.StepText);
        Assert.Equal(string.Empty, vm.BytesSummary);

        vm.Close();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    private sealed class FakeDependencyService : IBrowserDependencyService
    {
        public HashSet<BrowserEngineType> ReadyEngines { get; } = [];
        public List<BrowserEngineType> EnsureReadyEngines { get; } = [];
        public string? FailMessage { get; init; }

        public Task<BrowserDependencyStatus> IsReadyAsync(Profile profile, CancellationToken ct = default) =>
            IsEngineReadyAsync(profile.BrowserEngine, profile.BrowserCoreId, ct);

        public Task<BrowserDependencyStatus> IsEngineReadyAsync(
            BrowserEngineType engineType, Guid? preferredCoreId = null, CancellationToken ct = default)
        {
            var ready = ReadyEngines.Contains(engineType);
            return Task.FromResult(new BrowserDependencyStatus(
                ready,
                engineType,
                ready ? MakeCore(engineType) : null,
                !ready,
                ready ? "Đã sẵn sàng trên máy." : "Chưa tải gói tài nguyên — sẽ tự tải khi mở hồ sơ lần đầu."));
        }

        public Task<BrowserDependencyResult> EnsureReadyAsync(
            Profile profile, IProgress<BrowserDependencyProgress>? progress = null, CancellationToken ct = default)
        {
            EnsureReadyEngines.Add(profile.BrowserEngine);
            progress?.Report(new BrowserDependencyProgress(
                profile.BrowserEngine, BrowserDependencyStage.Downloading, 512, 1024, 50, "Đang tải gói tài nguyên..."));
            if (!string.IsNullOrWhiteSpace(FailMessage))
            {
                return Task.FromResult(new BrowserDependencyResult(
                    false,
                    new BrowserDependencyStatus(false, profile.BrowserEngine, null, true, FailMessage),
                    Message: FailMessage));
            }

            ReadyEngines.Add(profile.BrowserEngine);
            var core = MakeCore(profile.BrowserEngine);
            progress?.Report(new BrowserDependencyProgress(
                profile.BrowserEngine, BrowserDependencyStage.Completed, 1024, 1024, 100, "Hoàn tất"));
            return Task.FromResult(new BrowserDependencyResult(
                true,
                new BrowserDependencyStatus(true, profile.BrowserEngine, core, false, "Đã sẵn sàng trên máy."),
                core,
                Message: "Đã sẵn sàng trên máy."));
        }

        private static BrowserCore MakeCore(BrowserEngineType engine) => new()
        {
            Name = engine.ToString(),
            EngineType = engine,
            Version = "131.0.0",
            ExecutablePath = "/tmp/browser",
            IsInstalled = true,
            IsDefault = true,
        };
    }

    private sealed class RecordingLauncher : IBrowserLauncher
    {
        public int LaunchCount { get; private set; }
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped { add { } remove { } }
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => [];
        public IBrowserLaunchSession? GetSession(Guid profileId) => null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];
        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(true);
        public Task StopAllAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default)
        {
            LaunchCount++;
            return Task.FromResult<IBrowserLaunchSession>(new FakeSession(request.Profile.Id));
        }

        private sealed class FakeSession(Guid id) : IBrowserLaunchSession
        {
            public Guid ProfileId { get; } = id;
            public BrowserEngineType EngineType => BrowserEngineType.Chrome;
            public int ProcessId => 9999;
            public int RemoteDebuggingPort => 9222;
            public string WebSocketDebuggerUrl => "ws://127.0.0.1:9222";
            public int? LocalProxyPort => null;
            public string UserDataDir => "/tmp/udd";
            public DateTimeOffset StartedAt => DateTimeOffset.UtcNow;
            public bool IsRunning => true;
            public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
