using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Launching;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed class Task47ModernDrawerUiTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-ui-task47-{Guid.NewGuid():N}");

    public Task47ModernDrawerUiTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task SidebarCollapse_DashboardPaginationAndQuickTabs_SingleDelete_AndLiveProxyCount()
    {
        var dbPath = Path.Combine(_tempRoot, "ui47-dash.db");
        var profilesRoot = Path.Combine(_tempRoot, "profiles");
        Directory.CreateDirectory(profilesRoot);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var groups = new SqliteGroupRepository(connFactory);
        var tags = new SqliteTagRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settings = new SqliteAppSettingsRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesRoot), profiles, extensions);
        var launcher = new FakeLauncher();

        await proxies.CreateAsync(new ProxyServer { ProxyType = ProxyType.Http, Host = "1.1.1.1", Port = 8080, Status = ProxyStatus.Online });
        await proxies.CreateAsync(new ProxyServer { ProxyType = ProxyType.Http, Host = "2.2.2.2", Port = 8080, Status = ProxyStatus.Offline });

        // Create 12 profiles to verify 10/page pagination.
        var createdProfiles = new List<Profile>();
        for (var i = 1; i <= 12; i++)
        {
            var p = await profiles.CreateAsync(new Profile
            {
                Name = $"Profile {i:00}",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = storage.GetUserDataDirectory(Guid.NewGuid(), BrowserEngineType.Chrome),
            });
            createdProfiles.Add(p);
        }

        using var dashboard = new ProfilesDashboardViewModel(
            profiles, groups, tags, proxies, cores, extensions, storage, launcher,
            settingsRepository: settings,
            fingerprintGenerator: new FingerprintGenerator());

        await dashboard.LoadAsync();
        Assert.Equal(12, dashboard.TotalCount);
        Assert.Equal(1, dashboard.LiveProxyCount);
        // Default page size is 20; switch to 10 to exercise pagination.
        Assert.Equal(20, dashboard.SelectedPageSizeOption.Value);
        Assert.Equal(12, dashboard.PagedProfiles.Count);
        dashboard.SelectedPageSizeOption = dashboard.PageSizeOptions.Single(o => o.Value == 10);
        Assert.Equal(10, dashboard.PagedProfiles.Count);
        Assert.Equal(2, dashboard.TotalPages);
        Assert.Equal(1, dashboard.PagedProfiles[0].SequenceNumber);
        Assert.Equal(10, dashboard.PagedProfiles[^1].SequenceNumber);

        dashboard.NextPageCommand.Execute(null);
        Assert.Equal(2, dashboard.CurrentPage);
        Assert.Equal(2, dashboard.PagedProfiles.Count);
        Assert.Equal(11, dashboard.PagedProfiles[0].SequenceNumber);

        dashboard.GoToPageText = "1";
        dashboard.GoToPageCommand.Execute(null);
        Assert.Equal(1, dashboard.CurrentPage);

        // Quick tabs filter Running vs All.
        await launcher.LaunchAsync(new BrowserLaunchRequest
        {
            Profile = createdProfiles[0],
            BrowserCore = new BrowserCore { Name = "Chrome", Version = "131", ExecutablePath = "/bin/chrome", EngineType = BrowserEngineType.Chrome },
        });
        dashboard.RefreshTelemetry();
        dashboard.SelectQuickTabCommand.Execute(DashboardQuickTab.Running);
        Assert.Single(dashboard.FilteredProfiles);
        Assert.True(dashboard.IsTabRunning);

        dashboard.SelectQuickTabCommand.Execute(DashboardQuickTab.All);
        Assert.Equal(12, dashboard.FilteredProfiles.Count);
        Assert.True(dashboard.IsTabAll);

        // Single delete via ⋮ menu uses confirmation dialog.
        var rowToDelete = dashboard.PagedProfiles[0];
        rowToDelete.DeleteCommand.Execute(null);
        Assert.True(dashboard.IsDeleteConfirmationOpen);
        Assert.Equal(1, dashboard.PendingDeleteCount);
        await dashboard.ConfirmDeleteSelectedCommand.ExecuteAsync(null);
        Assert.Equal(11, dashboard.TotalCount);

        // Sidebar collapse & theme toggle.
        using var mainVm = new MainWindowViewModel(dbPath, "Linux", settings, dashboard);
        Assert.False(mainVm.IsSidebarCollapsed);
        Assert.Equal(220, mainVm.SidebarWidth);
        mainVm.ToggleSidebarCommand.Execute(null);
        Assert.True(mainVm.IsSidebarCollapsed);
        Assert.Equal(64, mainVm.SidebarWidth);
        Assert.Equal(AppIconCatalog.ChevronRight, mainVm.SidebarCollapseIconPath);
        Assert.Equal("Hồ sơ", mainVm.PageTitle);

        await mainVm.ToggleThemeCommand.ExecuteAsync(null);
        Assert.True(mainVm.IsDarkTheme);
        Assert.Equal("Dark", await settings.GetAsync(MainWindowViewModel.ThemeSettingKey));

        connFactory.ClearPools();
    }

    [Fact]
    public async Task SlideOverDrawer_Sections_StartupUrls_QuickProxy_CookiePaste_SegmentedCards_AndProgressModal()
    {
        var dbPath = Path.Combine(_tempRoot, "ui47-drawer.db");
        var profilesRoot = Path.Combine(_tempRoot, "profiles");
        Directory.CreateDirectory(profilesRoot);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var groups = new SqliteGroupRepository(connFactory);
        var tags = new SqliteTagRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settings = new SqliteAppSettingsRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesRoot), profiles, extensions);

        var editor = new ProfileEditorViewModel(
            profiles, groups, tags, proxies, cores, extensions, settings, storage, new FingerprintGenerator());

        await editor.OpenForCreateAsync();
        Assert.True(editor.IsOpen);
        Assert.Equal(DrawerSection.Basic, editor.ActiveSection);

        // Track SectionRequested when clicking vertical 5-icon rail.
        var requestedSections = new List<DrawerSection>();
        editor.SectionRequested += (_, s) => requestedSections.Add(s);
        editor.SelectSectionCommand.Execute(DrawerSection.Cookie);
        editor.SelectSectionCommand.Execute(DrawerSection.Proxy);
        editor.SelectSectionCommand.Execute(DrawerSection.Preference);
        editor.SelectSectionCommand.Execute(DrawerSection.Fingerprint);
        Assert.Equal([DrawerSection.Cookie, DrawerSection.Proxy, DrawerSection.Preference, DrawerSection.Fingerprint], requestedSections);

        // Name counter 0/100.
        editor.Name = "Drawer Demo";
        Assert.Equal("11/100", editor.NameCounterText);

        // Segmented card selections for engines & OS.
        editor.SelectEngineCommand.Execute(BrowserEngineType.PortableChromium);
        Assert.True(editor.IsEnginePortable);
        editor.SelectOsCommand.Execute(FingerprintOs.MacOS);
        Assert.True(editor.IsOsMacOs);
        var oldSeed = editor.FingerprintSeed;
        editor.RandomFingerprintCommand.Execute(null);
        Assert.NotEqual(oldSeed, editor.FingerprintSeed);

        // Invalid StartupUrls blocked on Save.
        editor.StartupUrlsText = "javascript:alert(1)";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.True(editor.IsOpen);
        Assert.Contains("http://", editor.ValidationError, StringComparison.Ordinal);

        // Valid StartupUrls + QuickManual proxy + Pasted Cookie JSON + Cloud opt-in.
        editor.StartupUrlsText = "https://one.example\nhttps://two.example\nhttps://one.example";
        editor.NormalizeStartupUrlsCommand.Execute(null);
        Assert.Contains("2 URL", editor.StartupUrlsHint, StringComparison.Ordinal);

        editor.ProxyMode = ProxyInputMode.QuickManual;
        editor.QuickProxyHost = "127.0.0.1";
        editor.QuickProxyPortText = "9090";
        editor.QuickProxyUsername = "user";
        editor.QuickProxyPassword = "secret";

        editor.ApplyPastedCookies("[{\"name\":\"sid\",\"value\":\"abc\",\"domain\":\".example.com\",\"path\":\"/\"}]");
        Assert.Contains("JSON", editor.CookieStatusMessage, StringComparison.Ordinal);
        editor.ClearCookieTextCommand.Execute(null);
        Assert.Equal(string.Empty, editor.CookieContentText);
        editor.ApplyPastedCookies("[{\"name\":\"sid\",\"value\":\"abc\",\"domain\":\".example.com\",\"path\":\"/\"}]");

        editor.CloudSyncOptIn = true;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.False(editor.IsOpen);
        Assert.Equal(string.Empty, editor.ValidationError);

        var saved = Assert.Single(await profiles.GetAllAsync());
        Assert.Equal(["https://one.example", "https://two.example"], StartupUrlsHelper.Parse(saved.StartupUrlsJson));
        Assert.Equal("https://one.example", saved.StartupUrl);
        Assert.NotNull(saved.ProxyId);
        Assert.Equal("true", await settings.GetAsync(ProfileEditorViewModel.GetCloudOptInSettingKey(saved.Id)));
        var savedCookies = await storage.LoadCookiesAsync(saved.Id, saved.BrowserEngine);
        Assert.Single(savedCookies);
        Assert.Equal("sid", savedCookies[0].Name);

        // DependencyDownloadViewModel compact % display.
        var dl = new DependencyDownloadViewModel();
        dl.Begin("Portable Chromium");
        Assert.True(dl.IsIndeterminate);
        Assert.Equal("Đang chuẩn bị...", dl.PercentDisplay);
        dl.ReportProgress(new BrowserDependencyProgress(
            BrowserEngineType.PortableChromium,
            BrowserDependencyStage.Downloading,
            10 * 1024 * 1024,
            100 * 1024 * 1024,
            10,
            "Đang tải lõi..."));
        Assert.False(dl.IsIndeterminate);
        Assert.Equal("10%", dl.PercentDisplay);
        dl.Close();

        connFactory.ClearPools();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    private sealed class FakeLauncher : IBrowserLauncher
    {
        private readonly Dictionary<Guid, FakeSession> _sessions = [];
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped;
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => _sessions.Values.Cast<IBrowserLaunchSession>().ToArray();
        public IBrowserLaunchSession? GetSession(Guid profileId) => _sessions.GetValueOrDefault(profileId);
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) =>
            _sessions.TryGetValue(profileId, out var s)
                ? new ManagedProcessSnapshot(profileId, s.ProcessId, s.ProcessId, true, 64L * 1024 * 1024, 1, s.StartedAt)
                : null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() =>
            _sessions.Values.Select(s => GetProcessSnapshot(s.ProfileId)!).ToArray();
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default)
        {
            var s = new FakeSession(request.Profile.Id);
            _sessions[request.Profile.Id] = s;
            return Task.FromResult<IBrowserLaunchSession>(s);
        }
        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default)
        {
            if (_sessions.Remove(profileId, out var s))
            {
                SessionStopped?.Invoke(this, new BrowserSessionStoppedEventArgs(profileId, s.ProcessId, 0, DateTimeOffset.UtcNow, true));
                return Task.FromResult(true);
            }
            return Task.FromResult(false);
        }
        public Task StopAllAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private sealed class FakeSession(Guid id) : IBrowserLaunchSession
        {
            public Guid ProfileId { get; } = id;
            public BrowserEngineType EngineType => BrowserEngineType.Chrome;
            public int ProcessId => 1234;
            public int RemoteDebuggingPort => 9333;
            public string WebSocketDebuggerUrl => "ws://127.0.0.1:9333";
            public int? LocalProxyPort => null;
            public string UserDataDir => "/tmp/udd";
            public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
            public bool IsRunning => true;
            public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
