using System.Collections.Concurrent;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;

namespace ManagerProfile.Desktop.Tests;

public sealed class DashboardViewModelTests
{
    [Fact]
    public async Task LoadAsync_PopulatesRowsFiltersAndSummaryCounts()
    {
        await using var ctx = await DashboardTestContext.CreateSeededAsync();
        await ctx.Dashboard.LoadAsync();

        Assert.Equal(3, ctx.Dashboard.TotalCount);
        Assert.Equal(0, ctx.Dashboard.RunningCount);
        Assert.Equal(3, ctx.Dashboard.StoppedCount);
        Assert.Equal(3, ctx.Dashboard.FilteredProfiles.Count);
        Assert.Equal(3, ctx.Dashboard.GroupFilters.Count); // All + 2 groups
        Assert.Equal(3, ctx.Dashboard.TagFilters.Count); // All + 2 tags
        Assert.Equal("0.0 MB", ctx.Dashboard.TotalRamDisplay);

        var p1 = ctx.Dashboard.FilteredProfiles.Single(r => r.Name == "Shop US");
        Assert.Equal("E-Commerce", p1.GroupName);
        Assert.Contains("vip", p1.TagsSummary);
        Assert.Equal("127.0.0.1:8080", p1.ProxyDisplay);
        Assert.Equal("US", p1.ProxyCountryCode);
    }

    [Fact]
    public async Task Filtering_SearchGroupTagEngineStatus_CombinesAndClears()
    {
        await using var ctx = await DashboardTestContext.CreateSeededAsync();
        await ctx.Dashboard.LoadAsync();

        // Search by proxy / name / notes.
        ctx.Dashboard.SearchQuery = "8080";
        Assert.Single(ctx.Dashboard.FilteredProfiles);
        Assert.Equal("Shop US", ctx.Dashboard.FilteredProfiles[0].Name);

        // Filter by Engine = Brave.
        ctx.Dashboard.SearchQuery = string.Empty;
        ctx.Dashboard.SelectedEngineFilter = ctx.Dashboard.EngineFilters.Single(f => f.Value == BrowserEngineType.Brave);
        Assert.Single(ctx.Dashboard.FilteredProfiles);
        Assert.Equal("Ads EU", ctx.Dashboard.FilteredProfiles[0].Name);

        // Filter by Group + Tag mismatch yields empty.
        ctx.Dashboard.SelectedEngineFilter = ctx.Dashboard.EngineFilters[0];
        ctx.Dashboard.SelectedGroupFilter = ctx.Dashboard.GroupFilters.Single(f => f.Value == ctx.GroupAds.Id);
        ctx.Dashboard.SelectedTagFilter = ctx.Dashboard.TagFilters.Single(f => f.Value == ctx.TagVip.Id);
        Assert.Empty(ctx.Dashboard.FilteredProfiles);

        // Clear restores all rows.
        ctx.Dashboard.ClearFiltersCommand.Execute(null);
        Assert.Equal(3, ctx.Dashboard.FilteredProfiles.Count);
    }

    [Fact]
    public async Task Selection_SelectAllVisible_OnlyAffectsFilteredRows_AndTogglesBulkBar()
    {
        await using var ctx = await DashboardTestContext.CreateSeededAsync();
        await ctx.Dashboard.LoadAsync();

        Assert.False(ctx.Dashboard.HasSelection);

        ctx.Dashboard.SelectedEngineFilter = ctx.Dashboard.EngineFilters.Single(f => f.Value == BrowserEngineType.PortableChromium);
        Assert.Single(ctx.Dashboard.FilteredProfiles);

        ctx.Dashboard.SelectAllVisible = true;
        Assert.True(ctx.Dashboard.HasSelection);
        Assert.Equal(1, ctx.Dashboard.SelectedCount);
        Assert.Equal("Đã chọn 1 hồ sơ", ctx.Dashboard.SelectionSummary);

        ctx.Dashboard.ClearFiltersCommand.Execute(null);
        Assert.Equal(3, ctx.Dashboard.FilteredProfiles.Count);
        Assert.Equal(1, ctx.Dashboard.SelectedCount);
        Assert.False(ctx.Dashboard.SelectAllVisible);

        ctx.Dashboard.ClearSelectionCommand.Execute(null);
        Assert.False(ctx.Dashboard.HasSelection);
        Assert.Equal(0, ctx.Dashboard.SelectedCount);
    }

    [Fact]
    public async Task StartStop_RowAndBulkCommands_UpdateStatusCountsAndRam()
    {
        await using var ctx = await DashboardTestContext.CreateSeededAsync();
        await ctx.Dashboard.LoadAsync();

        var chromeRow = ctx.Dashboard.FilteredProfiles.Single(r => r.Name == "Shop US");
        await chromeRow.ToggleCommand.ExecuteAsync(null);

        Assert.True(chromeRow.IsRunning);
        Assert.Equal("Running", chromeRow.StatusLabel);
        Assert.Equal("Stop", chromeRow.ActionButtonText);
        Assert.Equal(1, ctx.Dashboard.RunningCount);
        Assert.Equal(2, ctx.Dashboard.StoppedCount);
        Assert.Equal("128.0 MB", chromeRow.RamDisplay);

        // Bulk start remaining 2 rows.
        ctx.Dashboard.SelectAllVisible = true;
        await ctx.Dashboard.StartSelectedCommand.ExecuteAsync(null);
        Assert.Equal(3, ctx.Dashboard.RunningCount);
        Assert.Equal(0, ctx.Dashboard.StoppedCount);
        Assert.Equal("384.0 MB", ctx.Dashboard.TotalRamDisplay);

        // Bulk stop all.
        await ctx.Dashboard.StopSelectedCommand.ExecuteAsync(null);
        Assert.Equal(0, ctx.Dashboard.RunningCount);
        Assert.Equal(3, ctx.Dashboard.StoppedCount);
        Assert.Equal("0.0 MB", ctx.Dashboard.TotalRamDisplay);
    }

    [Fact]
    public async Task TelemetryAndSessionStopped_UpdatesRamLive_AndResetsOnExit()
    {
        await using var ctx = await DashboardTestContext.CreateSeededAsync();
        await ctx.Dashboard.LoadAsync();

        var row = ctx.Dashboard.FilteredProfiles.Single(r => r.Name == "Core Stealth");
        await ctx.Dashboard.StartProfileAsync(row);
        Assert.Equal("128.0 MB", row.RamDisplay);

        // Simulate real-time RAM increase from ProcessManager snapshot.
        ctx.Launcher.SetMemoryBytes(row.Id, 256L * 1024L * 1024L);
        ctx.Dashboard.RefreshTelemetry();
        Assert.Equal("256.0 MB", row.RamDisplay);
        Assert.Equal("256.0 MB", ctx.Dashboard.TotalRamDisplay);

        // Simulate spontaneous browser close (user clicked X).
        ctx.Launcher.SimulateUnexpectedExit(row.Id);
        Assert.False(row.IsRunning);
        Assert.Equal("—", row.RamDisplay);
        Assert.Equal(0, ctx.Dashboard.RunningCount);
        Assert.Equal("0.0 MB", ctx.Dashboard.TotalRamDisplay);
    }

    [Fact]
    public async Task BulkDelete_RequiresConfirmation_StopsRunning_DeletesDbAndStorage()
    {
        await using var ctx = await DashboardTestContext.CreateSeededAsync();
        await ctx.Dashboard.LoadAsync();

        var row = ctx.Dashboard.FilteredProfiles.Single(r => r.Name == "Shop US");
        await ctx.Dashboard.StartProfileAsync(row);
        row.IsSelected = true;

        ctx.Dashboard.RequestDeleteSelectedCommand.Execute(null);
        Assert.True(ctx.Dashboard.IsDeleteConfirmationOpen);
        Assert.Equal(1, ctx.Dashboard.PendingDeleteCount);
        Assert.Contains("1 phiên đang chạy", ctx.Dashboard.PendingDeleteMessage);

        // Cancel preserves row and session.
        ctx.Dashboard.CancelDeleteCommand.Execute(null);
        Assert.False(ctx.Dashboard.IsDeleteConfirmationOpen);
        Assert.Equal(3, ctx.Dashboard.TotalCount);
        Assert.True(row.IsRunning);

        // Confirm stops running session, soft-deletes into Trash (keeps user-data-dir), and increments TrashCount.
        ctx.Dashboard.RequestDeleteSelectedCommand.Execute(null);
        await ctx.Dashboard.ConfirmDeleteSelectedCommand.ExecuteAsync(null);

        Assert.False(ctx.Dashboard.IsDeleteConfirmationOpen);
        Assert.Equal(2, ctx.Dashboard.TotalCount);
        Assert.Equal(1, ctx.Dashboard.TrashCount);
        var trashed = await ctx.Profiles.GetByIdAsync(row.Id);
        Assert.NotNull(trashed);
        Assert.NotNull(trashed!.DeletedAtUtc);
        Assert.DoesNotContain(row.Id, ctx.Storage.DeletedProfileIds);
        Assert.Null(ctx.Launcher.GetSession(row.Id));

        // Switch to Trash tab -> restore brings it back intact.
        ctx.Dashboard.SelectQuickTab(DashboardQuickTab.Trash);
        var trashRow = Assert.Single(ctx.Dashboard.FilteredProfiles);
        Assert.Equal(row.Id, trashRow.Id);
        Assert.True(trashRow.IsTrashed);
        await ctx.Dashboard.RestoreProfileAsync(trashRow);
        Assert.Equal(3, ctx.Dashboard.TotalCount);
        Assert.Equal(0, ctx.Dashboard.TrashCount);

        // Soft-delete again -> permanent delete from Trash removes DB record and user-data-dir.
        ctx.Dashboard.SelectQuickTab(DashboardQuickTab.All);
        var restoredRow = ctx.Dashboard.FilteredProfiles.Single(r => r.Id == row.Id);
        ctx.Dashboard.RequestDeleteSingle(restoredRow);
        await ctx.Dashboard.ConfirmDeleteSelectedCommand.ExecuteAsync(null);
        ctx.Dashboard.SelectQuickTab(DashboardQuickTab.Trash);
        ctx.Dashboard.RequestPermanentDeleteSingle(Assert.Single(ctx.Dashboard.FilteredProfiles));
        await ctx.Dashboard.ConfirmDeleteSelectedCommand.ExecuteAsync(null);
        Assert.Null(await ctx.Profiles.GetByIdAsync(row.Id));
        Assert.Contains(row.Id, ctx.Storage.DeletedProfileIds);
    }

    [Fact]
    public async Task MainWindowViewModel_Navigation_ThemeTogglePersistsToAppSettings_AndApiStatus()
    {
        await using var ctx = await DashboardTestContext.CreateSeededAsync();
        await ctx.Dashboard.LoadAsync();

        var mainVm = new MainWindowViewModel("/tmp/test.db", "Linux", ctx.Settings, ctx.Dashboard);
        bool? lastThemeEvent = null;
        mainVm.ThemeChanged += (_, isDark) => lastThemeEvent = isDark;

        mainVm.ApplyStartupStatus(schemaVersion: 1, isDarkTheme: true, apiUrl: "http://127.0.0.1:19995", apiPort: 19995, apiError: null);
        Assert.True(mainVm.IsApiRunning);
        Assert.Equal("API: 127.0.0.1:19995", mainVm.ApiStatusText);
        Assert.True(mainVm.IsDarkTheme);

        // Toggle Dark -> Light persists to SQLite AppSettings.
        await mainVm.ToggleThemeCommand.ExecuteAsync(null);
        Assert.False(mainVm.IsDarkTheme);
        Assert.Equal("Light", mainVm.CurrentThemeName);
        Assert.Equal(false, lastThemeEvent);
        Assert.Equal("Light", await ctx.Settings.GetAsync(MainWindowViewModel.ThemeSettingKey));

        // Navigation updates active section and live placeholder badge.
        mainVm.NavigateProxiesCommand.Execute(null);
        Assert.True(mainVm.IsProxiesSelected);
        Assert.Same(mainVm.ProxiesPlaceholder, mainVm.CurrentPage);
        Assert.Equal("Đã lưu 1", mainVm.ProxiesPlaceholder.SummaryBadge);

        // Browser Cores page was removed: sidebar has five sections only.
        Assert.DoesNotContain(
            Enum.GetNames<NavigationSection>(),
            name => name.Contains("BrowserCores", StringComparison.Ordinal));

        mainVm.NavigateSettingsCommand.Execute(null);
        Assert.Equal("Giao diện: Sáng", mainVm.SettingsPlaceholder.SummaryBadge);
    }

    [Fact]
    public void BrowserIconCatalog_ProvidesDistinctVectorData_ForAllFiveEngines()
    {
        BrowserEngineType[] engines =
        [
            BrowserEngineType.Chrome,
            BrowserEngineType.Edge,
            BrowserEngineType.Brave,
            BrowserEngineType.CocCoc,
            BrowserEngineType.PortableChromium,
        ];

        var badges = engines.Select(BrowserIconCatalog.GetBadge).ToArray();
        Assert.All(badges, b =>
        {
            Assert.False(string.IsNullOrWhiteSpace(b.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(b.ShortLabel));
            Assert.StartsWith("#", b.AccentHex, StringComparison.Ordinal);
            Assert.StartsWith("M", b.PathData, StringComparison.Ordinal);
        });

        Assert.Equal(5, badges.Select(b => b.PathData).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(5, badges.Select(b => b.AccentHex).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    private sealed class DashboardTestContext : IAsyncDisposable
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
        public FakeProfileStorageService Storage { get; }
        public FakeBrowserLauncher Launcher { get; }
        public ProfilesDashboardViewModel Dashboard { get; }

        public ProfileGroup GroupShop { get; private set; } = null!;
        public ProfileGroup GroupAds { get; private set; } = null!;
        public Tag TagVip { get; private set; } = null!;
        public Tag TagEu { get; private set; } = null!;

        private DashboardTestContext(string tempDir)
        {
            _tempDir = tempDir;
            var dbPath = Path.Combine(tempDir, "dashboard.db");
            ConnectionFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
            Profiles = new SqliteProfileRepository(ConnectionFactory);
            Groups = new SqliteGroupRepository(ConnectionFactory);
            Tags = new SqliteTagRepository(ConnectionFactory);
            Proxies = new SqliteProxyRepository(ConnectionFactory);
            Cores = new SqliteBrowserCoreRepository(ConnectionFactory);
            Extensions = new SqliteExtensionRepository(ConnectionFactory);
            Settings = new SqliteAppSettingsRepository(ConnectionFactory);
            Storage = new FakeProfileStorageService();
            Launcher = new FakeBrowserLauncher();
            Dashboard = new ProfilesDashboardViewModel(
                Profiles, Groups, Tags, Proxies, Cores, Extensions, Storage, Launcher);
        }

        public static async Task<DashboardTestContext> CreateSeededAsync()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileDesktopTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            var ctx = new DashboardTestContext(tempDir);
            await new DatabaseMigrator(ctx.ConnectionFactory).InitializeAsync();

            ctx.GroupShop = await ctx.Groups.CreateAsync(new ProfileGroup { Name = "E-Commerce" });
            ctx.GroupAds = await ctx.Groups.CreateAsync(new ProfileGroup { Name = "Paid Ads" });
            ctx.TagVip = await ctx.Tags.CreateAsync(new Tag { Name = "vip" });
            ctx.TagEu = await ctx.Tags.CreateAsync(new Tag { Name = "eu" });

            var proxy = await ctx.Proxies.CreateAsync(new ProxyServer
            {
                ProxyType = ProxyType.Http,
                Host = "127.0.0.1",
                Port = 8080,
                CountryCode = "us",
            });

            await ctx.Cores.CreateAsync(new BrowserCore { Name = "Chrome", EngineType = BrowserEngineType.Chrome, Version = "131", ExecutablePath = "/bin/chrome", IsDefault = true });
            await ctx.Cores.CreateAsync(new BrowserCore { Name = "Brave", EngineType = BrowserEngineType.Brave, Version = "131", ExecutablePath = "/bin/brave", IsDefault = true });
            await ctx.Cores.CreateAsync(new BrowserCore { Name = "Core", EngineType = BrowserEngineType.PortableChromium, Version = "131", ExecutablePath = "/bin/core", IsDefault = true });

            var p1 = await ctx.Profiles.CreateAsync(new Profile { Name = "Shop US", GroupId = ctx.GroupShop.Id, ProxyId = proxy.Id, BrowserEngine = BrowserEngineType.Chrome, UserDataDir = "/tmp/p1" });
            var p2 = await ctx.Profiles.CreateAsync(new Profile { Name = "Ads EU", GroupId = ctx.GroupAds.Id, BrowserEngine = BrowserEngineType.Brave, UserDataDir = "/tmp/p2" });
            var p3 = await ctx.Profiles.CreateAsync(new Profile { Name = "Core Stealth", GroupId = ctx.GroupShop.Id, BrowserEngine = BrowserEngineType.PortableChromium, UserDataDir = "/tmp/p3" });

            await ctx.Profiles.SetTagsAsync(p1.Id, [ctx.TagVip.Id]);
            await ctx.Profiles.SetTagsAsync(p2.Id, [ctx.TagEu.Id]);
            await ctx.Profiles.SetTagsAsync(p3.Id, [ctx.TagVip.Id, ctx.TagEu.Id]);

            return ctx;
        }

        public ValueTask DisposeAsync()
        {
            Dashboard.Dispose();
            ConnectionFactory.ClearPools();
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeBrowserLauncher : IBrowserLauncher
    {
        private readonly ConcurrentDictionary<Guid, FakeSession> _sessions = new();
        private readonly ConcurrentDictionary<Guid, long> _memoryBytes = new();

        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped;
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => _sessions.Values.Cast<IBrowserLaunchSession>().ToArray();

        public IBrowserLaunchSession? GetSession(Guid profileId) =>
            _sessions.TryGetValue(profileId, out var s) ? s : null;

        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) =>
            _sessions.TryGetValue(profileId, out var s)
                ? new ManagedProcessSnapshot(profileId, s.ProcessId, s.ProcessId, true, _memoryBytes.GetValueOrDefault(profileId), 1, s.StartedAt)
                : null;

        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() =>
            _sessions.Values.Select(s => GetProcessSnapshot(s.ProfileId)!).ToArray();

        public void SetMemoryBytes(Guid profileId, long bytes) => _memoryBytes[profileId] = bytes;

        public void SimulateUnexpectedExit(Guid profileId)
        {
            if (_sessions.TryRemove(profileId, out var session))
            {
                session.MarkStopped();
                SessionStopped?.Invoke(this, new BrowserSessionStoppedEventArgs(profileId, session.ProcessId, 0, DateTimeOffset.UtcNow, wasRequestedStop: false));
            }
        }

        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken cancellationToken = default)
        {
            var id = request.Profile.Id;
            var session = new FakeSession(id, request.BrowserCore.EngineType, request.Profile.UserDataDir);
            if (!_sessions.TryAdd(id, session))
            {
                throw new InvalidOperationException("Already running.");
            }

            _memoryBytes[id] = 128L * 1024L * 1024L;
            return Task.FromResult<IBrowserLaunchSession>(session);
        }

        public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default)
        {
            if (_sessions.TryRemove(profileId, out var session))
            {
                session.MarkStopped();
                _memoryBytes.TryRemove(profileId, out _);
                SessionStopped?.Invoke(this, new BrowserSessionStoppedEventArgs(profileId, session.ProcessId, 0, DateTimeOffset.UtcNow, wasRequestedStop: true));
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }

        public Task StopAllAsync(CancellationToken cancellationToken = default) =>
            Task.WhenAll(_sessions.Keys.ToArray().Select(id => StopAsync(id, cancellationToken)));

        public ValueTask DisposeAsync() => new(StopAllAsync());

        private sealed class FakeSession(Guid profileId, BrowserEngineType engineType, string userDataDir) : IBrowserLaunchSession
        {
            private int _stopped;
            public Guid ProfileId { get; } = profileId;
            public BrowserEngineType EngineType { get; } = engineType;
            public int ProcessId { get; } = Random.Shared.Next(1000, 9999);
            public int RemoteDebuggingPort { get; } = Random.Shared.Next(20000, 40000);
            public string WebSocketDebuggerUrl => $"ws://127.0.0.1:{RemoteDebuggingPort}/devtools/browser/fake";
            public int? LocalProxyPort => null;
            public string UserDataDir { get; } = userDataDir;
            public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
            public bool IsRunning => Volatile.Read(ref _stopped) == 0;
            public void MarkStopped() => Interlocked.Exchange(ref _stopped, 1);
            public Task StopAsync(CancellationToken cancellationToken = default)
            {
                MarkStopped();
                return Task.CompletedTask;
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class FakeProfileStorageService : IProfileStorageService
    {
        public List<Guid> DeletedProfileIds { get; } = [];
        public string ProfilesRootDirectory => "/tmp/profiles";
        public string GetUserDataDirectory(Guid profileId, BrowserEngineType engineType) => $"/tmp/profiles/{engineType}/{profileId}";
        public Task<string> CreateUserDataDirectoryAsync(Guid profileId, BrowserEngineType engineType, CancellationToken ct = default) =>
            Task.FromResult(GetUserDataDirectory(profileId, engineType));
        public Task<string> CloneUserDataDirectoryAsync(Guid sId, BrowserEngineType sEng, Guid tId, BrowserEngineType tEng, bool overwrite = false, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<bool> DeleteUserDataDirectoryAsync(Guid profileId, BrowserEngineType? engineType = null, CancellationToken ct = default)
        {
            DeletedProfileIds.Add(profileId);
            return Task.FromResult(true);
        }
        public Task<int> ImportCookiesAsync(Guid profileId, BrowserEngineType engineType, string sourceFilePath, CookieFormat format, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<BrowserCookie>> LoadCookiesAsync(Guid profileId, BrowserEngineType engineType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> ExportCookiesAsync(Guid profileId, BrowserEngineType engineType, string destinationFilePath, CookieFormat format, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> ImportBookmarksAsync(Guid profileId, BrowserEngineType engineType, string sourceFilePath, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BookmarkDocument> LoadBookmarksAsync(Guid profileId, BrowserEngineType engineType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ExportBookmarksAsync(Guid profileId, BrowserEngineType engineType, string destinationFilePath, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> GetProfileExtensionIdsAsync(Guid profileId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<BrowserExtension>> GetProfileExtensionsAsync(Guid profileId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetProfileExtensionsAsync(Guid profileId, IEnumerable<Guid> extensionIds, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddProfileExtensionAsync(Guid profileId, Guid extensionId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> RemoveProfileExtensionAsync(Guid profileId, Guid extensionId, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
