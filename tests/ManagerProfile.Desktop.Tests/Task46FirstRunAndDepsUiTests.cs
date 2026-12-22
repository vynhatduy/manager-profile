using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed class Task46FirstRunAndDepsUiTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-ui-task46-{Guid.NewGuid():N}");

    public Task46FirstRunAndDepsUiTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task FirstRunSetupViewModel_RejectsInvalidPath_SavesValidPath_AndUpdatesProvider()
    {
        var dbPath = Path.Combine(_tempRoot, "ui46.db");
        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var settings = new SqliteAppSettingsRepository(connFactory);
        var provider = new ProfileStoragePathProvider(Path.Combine(_tempRoot, "default"));
        bool? completedResult = null;
        var vm = new FirstRunSetupViewModel(settings, provider, onCompleted: ok => completedResult = ok);

        // Rejects empty path.
        vm.SelectedPath = "   ";
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.False(vm.IsConfirmed);
        Assert.True(vm.HasError);

        // Valid path saves settings & updates provider immediately.
        var target = Path.Combine(_tempRoot, "my-profiles");
        vm.SelectedPath = target;
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.True(vm.IsConfirmed);
        Assert.True(completedResult);
        Assert.Equal(Path.GetFullPath(target), provider.ProfilesRootDirectory);
        Assert.Equal("true", await settings.GetAsync(IProfileStoragePathProvider.ProfilesRootConfiguredSettingKey));
        Assert.Equal(Path.GetFullPath(target), await settings.GetAsync(IProfileStoragePathProvider.ProfilesRootSettingKey));

        connFactory.ClearPools();
    }

    [Fact]
    public async Task DashboardStart_TriggersDependencyDownload_LaunchesOnlyWhenReady_AndEditorShowsHint()
    {
        var dbPath = Path.Combine(_tempRoot, "deps-ui.db");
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

        var profile = await profiles.CreateAsync(new Profile
        {
            Name = "Portable Profile",
            BrowserEngine = BrowserEngineType.PortableChromium,
            UserDataDir = storage.GetUserDataDirectory(Guid.NewGuid(), BrowserEngineType.PortableChromium),
        });

        using var dashboard = new ProfilesDashboardViewModel(
            profiles, groups, tags, proxies, cores, extensions, storage, launcher,
            settingsRepository: settings,
            fingerprintGenerator: new FingerprintGenerator(),
            browserDependencyService: deps);

        await dashboard.LoadAsync();
        var row = Assert.Single(dashboard.FilteredProfiles);

        // 1. Failing/cancelled dependency preparation MUST NOT call LaunchAsync.
        deps.NextResultSuccess = false;
        await dashboard.StartProfileAsync(row);
        Assert.Equal(0, launcher.LaunchCount);
        Assert.False(dashboard.DependencyDownload.IsOpen);
        Assert.Equal(ProfileStatus.Error, row.Status);

        // 2. Successful dependency preparation calls LaunchAsync right after becoming ready.
        deps.NextResultSuccess = true;
        await dashboard.StartProfileAsync(row);
        Assert.Equal(1, launcher.LaunchCount);
        Assert.Equal(ProfileStatus.Running, row.Status);

        // 3. ProfileEditor shows readiness hint when selecting not-yet-downloaded engine.
        await dashboard.Editor!.OpenForCreateAsync();
        await Task.Delay(50);
        Assert.Contains("Chưa tải gói tài nguyên", dashboard.Editor.EngineReadinessHint);

        connFactory.ClearPools();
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
        public bool NextResultSuccess { get; set; } = true;

        public Task<BrowserDependencyStatus> IsReadyAsync(Profile profile, CancellationToken ct = default) =>
            Task.FromResult(new BrowserDependencyStatus(false, profile.BrowserEngine, null, true, "Chưa tải gói tài nguyên — sẽ tự tải khi mở hồ sơ lần đầu."));

        public Task<BrowserDependencyStatus> IsEngineReadyAsync(BrowserEngineType engineType, Guid? preferredCoreId = null, CancellationToken ct = default) =>
            Task.FromResult(new BrowserDependencyStatus(false, engineType, null, true, "Chưa tải gói tài nguyên — sẽ tự tải khi mở hồ sơ lần đầu."));

        public Task<BrowserDependencyResult> EnsureReadyAsync(Profile profile, IProgress<BrowserDependencyProgress>? progress = null, CancellationToken ct = default)
        {
            progress?.Report(new BrowserDependencyProgress(profile.BrowserEngine, BrowserDependencyStage.Downloading, 512 * 1024, 1024 * 1024, 50, "Đang tải..."));
            if (!NextResultSuccess)
            {
                return Task.FromResult(new BrowserDependencyResult(
                    false,
                    new BrowserDependencyStatus(false, profile.BrowserEngine, null, true, "Tải thất bại"),
                    Message: "Tải thất bại"));
            }

            var core = new BrowserCore
            {
                Name = "Portable Chromium",
                EngineType = profile.BrowserEngine,
                Version = "131.0.0",
                ExecutablePath = "/tmp/chrome",
                IsInstalled = true,
                IsDefault = true,
            };
            progress?.Report(new BrowserDependencyProgress(profile.BrowserEngine, BrowserDependencyStage.Completed, 1024 * 1024, 1024 * 1024, 100, "Hoàn tất"));
            return Task.FromResult(new BrowserDependencyResult(true, new BrowserDependencyStatus(true, profile.BrowserEngine, core, false, "Sẵn sàng"), core, Message: "Sẵn sàng"));
        }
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
            public BrowserEngineType EngineType => BrowserEngineType.PortableChromium;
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
