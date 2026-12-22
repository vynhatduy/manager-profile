using System.Collections.Concurrent;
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

public sealed class Task33TilingSettingsTests
{
    [Fact]
    public async Task Dashboard_TileCommands_PrioritizeSelectedRunning_ElseAllRunning_AndHandleEmpty()
    {
        await using var ctx = await T33TestContext.CreateSeededAsync();
        var fakeWm = new FakeWindowManager();
        var launcher = new FakeLauncher();
        var workArea = new ScreenWorkArea(1920, 0, 1600, 900);

        var dashboard = new ProfilesDashboardViewModel(
            ctx.Profiles, ctx.Groups, ctx.Tags, ctx.Proxies, ctx.Cores, ctx.Extensions, ctx.Storage, launcher,
            windowManager: fakeWm,
            screenWorkAreaProvider: () => workArea);

        await dashboard.LoadAsync();

        // 0 running profiles -> graceful message, no window manager invocation.
        await dashboard.TileAutoGridCommand.ExecuteAsync(null);
        Assert.Equal(0, fakeWm.CallCount);
        Assert.Contains("Không có hồ sơ đang mở", dashboard.FeedbackMessage);

        // Start 2 profiles, leave 3rd stopped.
        var r1 = dashboard.FilteredProfiles[0];
        var r2 = dashboard.FilteredProfiles[1];
        await dashboard.StartProfileAsync(r1);
        await dashboard.StartProfileAsync(r2);

        // None selected -> tiles ALL running (2).
        await dashboard.TileAutoGridCommand.ExecuteAsync(null);
        Assert.Equal(1, fakeWm.CallCount);
        Assert.Equal(2, fakeWm.LastTargets.Count);
        Assert.Equal(WindowLayoutMode.AutoGrid, fakeWm.LastOptions!.Mode);
        Assert.Equal(workArea, fakeWm.LastWorkArea);

        // Select only r1 -> tiles ONLY selected running (1).
        r1.IsSelected = true;
        dashboard.TileRows = 3;
        dashboard.TileColumns = 2;
        await dashboard.TileCustomGridCommand.ExecuteAsync(null);
        Assert.Equal(2, fakeWm.CallCount);
        Assert.Single(fakeWm.LastTargets);
        Assert.Equal(r1.Id, fakeWm.LastTargets[0].ProfileId);
        Assert.Equal(WindowLayoutMode.CustomGrid, fakeWm.LastOptions.Mode);
        Assert.Equal(3, fakeWm.LastOptions.Rows);
        Assert.Equal(2, fakeWm.LastOptions.Columns);

        // Cascade uses saved tiling padding/offsets.
        dashboard.ApplyTilingOptions(new WindowLayoutOptions { Padding = 16, Gap = 12, CascadeOffsetX = 48, CascadeOffsetY = 40 });
        await dashboard.TileCascadeCommand.ExecuteAsync(null);
        Assert.Equal(WindowLayoutMode.Cascade, fakeWm.LastOptions.Mode);
        Assert.Equal(16, fakeWm.LastOptions.Padding);
        Assert.Equal(48, fakeWm.LastOptions.CascadeOffsetX);
        Assert.Equal(40, fakeWm.LastOptions.CascadeOffsetY);
    }

    [Fact]
    public async Task SettingsViewModel_LoadValidateSave_PersistsToAppSettings_AndUpdatesThemeAndTiling()
    {
        await using var ctx = await T33TestContext.CreateAsync();
        bool? themeApplied = null;
        WindowLayoutOptions? tilingApplied = null;

        var settingsVm = new SettingsViewModel(
            ctx.Settings,
            "/default/profiles",
            "/default/cores",
            onThemeChanged: isDark => themeApplied = isDark,
            onTilingOptionsChanged: opts => tilingApplied = opts);

        await settingsVm.LoadAsync();
        Assert.Equal(19995, settingsVm.ApiPort);
        Assert.Equal("Light", settingsVm.SelectedThemeOption.Value);
        Assert.Equal("Sáng", settingsVm.SelectedThemeOption.Label);
        Assert.Equal("/default/profiles", settingsVm.ProfilesDirectory);

        // Validation rejects invalid port and negative gap.
        settingsVm.ApiPort = 70000;
        await settingsVm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("1–65535", settingsVm.ValidationError);

        settingsVm.ApiPort = 20001;
        settingsVm.TilingGap = -5;
        await settingsVm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("không được âm", settingsVm.ValidationError);

        // Valid save persists and triggers live callbacks.
        settingsVm.SelectedThemeOption = settingsVm.ThemeOptions.Single(o => o.Value == "Light");
        settingsVm.ProfilesDirectory = "/custom/profiles";
        settingsVm.CoresDirectory = "/custom/cores";
        settingsVm.SelectedTilingModeOption = settingsVm.TilingModeOptions.Single(o => o.Value == WindowLayoutMode.Cascade);
        settingsVm.TilingRows = 3;
        settingsVm.TilingColumns = 4;
        settingsVm.TilingPadding = 12;
        settingsVm.TilingGap = 10;
        settingsVm.CascadeOffsetX = 44;
        settingsVm.CascadeOffsetY = 38;

        await settingsVm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, settingsVm.ValidationError);
        Assert.Equal(false, themeApplied);
        Assert.NotNull(tilingApplied);
        Assert.Equal(12, tilingApplied.Padding);
        Assert.Equal(10, tilingApplied.Gap);
        Assert.Equal(44, tilingApplied.CascadeOffsetX);
        Assert.Equal(38, tilingApplied.CascadeOffsetY);

        Assert.Equal("20001", await ctx.Settings.GetAsync(SettingsViewModel.ApiPortKey));
        Assert.Equal("Light", await ctx.Settings.GetAsync(SettingsViewModel.ThemeKey));
        Assert.Equal("/custom/profiles", await ctx.Settings.GetAsync(SettingsViewModel.ProfilesDirKey));
        Assert.Equal("/custom/cores", await ctx.Settings.GetAsync(SettingsViewModel.CoresDirKey));
        Assert.Equal("Cascade", await ctx.Settings.GetAsync(SettingsViewModel.TilingModeKey));
    }

    [Fact]
    public async Task MainWindowViewModel_RoutesToRealSettingsView()
    {
        await using var ctx = await T33TestContext.CreateAsync();
        var dashboard = new ProfilesDashboardViewModel(
            ctx.Profiles, ctx.Groups, ctx.Tags, ctx.Proxies, ctx.Cores, ctx.Extensions, ctx.Storage, new FakeLauncher());
        var settingsVm = new SettingsViewModel(ctx.Settings, "/p", "/c");

        using var mainVm = new MainWindowViewModel(
            "/tmp/db", "Linux", ctx.Settings, dashboard, settingsViewModel: settingsVm);

        mainVm.NavigateSettingsCommand.Execute(null);
        Assert.True(mainVm.IsSettingsSelected);
        Assert.Same(settingsVm, mainVm.CurrentPage);
    }

    private sealed class T33TestContext : IAsyncDisposable
    {
        private readonly string _tempDir;
        public SqliteConnectionFactory ConnectionFactory { get; }
        public SqliteProfileRepository Profiles { get; }
        public SqliteGroupRepository Groups { get; }
        public SqliteTagRepository Tags { get; }
        public SqliteProxyRepository Proxies { get; }
        public SqliteBrowserCoreRepository Cores { get; }
        public SqliteExtensionRepository Extensions { get; }
        public SqliteAppSettingsRepository Settings { get; }
        public ProfileStorageService Storage { get; }

        private T33TestContext(string tempDir)
        {
            _tempDir = tempDir;
            ConnectionFactory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "t33.db")));
            Profiles = new SqliteProfileRepository(ConnectionFactory);
            Groups = new SqliteGroupRepository(ConnectionFactory);
            Tags = new SqliteTagRepository(ConnectionFactory);
            Proxies = new SqliteProxyRepository(ConnectionFactory);
            Cores = new SqliteBrowserCoreRepository(ConnectionFactory);
            Extensions = new SqliteExtensionRepository(ConnectionFactory);
            Settings = new SqliteAppSettingsRepository(ConnectionFactory);
            Storage = new ProfileStorageService(new ProfileStorageOptions(Path.Combine(tempDir, "profiles")), Profiles, Extensions);
        }

        public static async Task<T33TestContext> CreateAsync()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ManagerProfileT33Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var ctx = new T33TestContext(dir);
            await new DatabaseMigrator(ctx.ConnectionFactory).InitializeAsync();
            return ctx;
        }

        public static async Task<T33TestContext> CreateSeededAsync()
        {
            var ctx = await CreateAsync();
            await ctx.Cores.CreateAsync(new BrowserCore { Name = "Chrome", EngineType = BrowserEngineType.Chrome, Version = "131", ExecutablePath = "/bin/chrome", IsDefault = true });
            await ctx.Profiles.CreateAsync(new Profile { Name = "P1", BrowserEngine = BrowserEngineType.Chrome, UserDataDir = "/tmp/p1" });
            await ctx.Profiles.CreateAsync(new Profile { Name = "P2", BrowserEngine = BrowserEngineType.Chrome, UserDataDir = "/tmp/p2" });
            await ctx.Profiles.CreateAsync(new Profile { Name = "P3", BrowserEngine = BrowserEngineType.Chrome, UserDataDir = "/tmp/p3" });
            return ctx;
        }

        public ValueTask DisposeAsync()
        {
            ConnectionFactory.ClearPools();
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeWindowManager : IWindowManager
    {
        public int CallCount { get; private set; }
        public IReadOnlyList<WindowTarget> LastTargets { get; private set; } = [];
        public ScreenWorkArea? LastWorkArea { get; private set; }
        public WindowLayoutOptions? LastOptions { get; private set; }

        public Task<WindowArrangeResult> ArrangeWindowsAsync(
            IReadOnlyList<WindowTarget> targets,
            ScreenWorkArea workArea,
            WindowLayoutOptions options,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastTargets = targets;
            LastWorkArea = workArea;
            LastOptions = options;
            return Task.FromResult(new WindowArrangeResult(true, targets.Count, targets.Count, $"Arranged {targets.Count} window(s)."));
        }
    }

    private sealed class FakeLauncher : IBrowserLauncher
    {
        private readonly ConcurrentDictionary<Guid, FakeSession> _sessions = new();
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped
        {
            add { }
            remove { }
        }
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => _sessions.Values.Cast<IBrowserLaunchSession>().ToArray();
        public IBrowserLaunchSession? GetSession(Guid profileId) => _sessions.TryGetValue(profileId, out var s) ? s : null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) =>
            _sessions.TryGetValue(profileId, out var s)
                ? new ManagedProcessSnapshot(profileId, s.ProcessId, s.ProcessId, true, 1024, 1, s.StartedAt)
                : null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() =>
            _sessions.Values.Select(s => GetProcessSnapshot(s.ProfileId)!).ToArray();
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default)
        {
            var s = new FakeSession(request.Profile.Id);
            _sessions[s.ProfileId] = s;
            return Task.FromResult<IBrowserLaunchSession>(s);
        }
        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(_sessions.TryRemove(profileId, out _));
        public Task StopAllAsync(CancellationToken ct = default) { _sessions.Clear(); return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private sealed class FakeSession(Guid profileId) : IBrowserLaunchSession
        {
            public Guid ProfileId { get; } = profileId;
            public BrowserEngineType EngineType => BrowserEngineType.Chrome;
            public int ProcessId { get; } = Random.Shared.Next(1000, 9999);
            public int RemoteDebuggingPort => 9222;
            public string WebSocketDebuggerUrl => "ws://127.0.0.1:9222/devtools/browser/fake";
            public int? LocalProxyPort => null;
            public string UserDataDir => "/tmp/udd";
            public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
            public bool IsRunning => true;
            public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
