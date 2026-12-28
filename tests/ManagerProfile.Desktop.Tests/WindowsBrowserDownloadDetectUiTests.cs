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

public sealed class WindowsBrowserDownloadDetectUiTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-win-ui-{Guid.NewGuid():N}");

    public WindowsBrowserDownloadDetectUiTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task ManualInstallPrompt_ExposesOpenFolderRetryAndSettings_AndRetryLaunchesWithoutRedownload()
    {
        var dbPath = Path.Combine(_tempRoot, "manual-prompt.db");
        var profilesDir = Path.Combine(_tempRoot, "profiles");
        var installerDir = Path.Combine(_tempRoot, "cores", ".downloads");
        Directory.CreateDirectory(profilesDir);
        Directory.CreateDirectory(installerDir);
        var installerPath = Path.Combine(installerDir, "chrome-stable.exe");
        await File.WriteAllBytesAsync(installerPath, [1, 2, 3]);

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
        var launcher = new FakeLauncher();
        var deps = new UacThenReadyDependencyService(installerPath);

        await profiles.CreateAsync(new Profile
        {
            Name = "Win Chrome",
            BrowserEngine = BrowserEngineType.Chrome,
            UserDataDir = Path.Combine(profilesDir, "win-chrome"),
        });

        string? openedFolder = null;
        var openedSettings = false;
        using var dashboard = new ProfilesDashboardViewModel(
            profiles, groups, tags, proxies, cores, extensions, storage, launcher,
            settingsRepository: settings,
            fingerprintGenerator: new FingerprintGenerator(),
            browserDependencyService: deps,
            openFolderAction: dir => openedFolder = dir,
            openSettingsAction: () => openedSettings = true);

        await dashboard.LoadAsync();
        var row = Assert.Single(dashboard.FilteredProfiles);

        // 1. UAC cancelled -> keeps DependencyDownloadDialog open in manual install prompt mode.
        await dashboard.StartProfileAsync(row);
        Assert.True(dashboard.DependencyDownload.IsOpen);
        Assert.True(dashboard.DependencyDownload.HasManualInstallPrompt);
        Assert.False(dashboard.DependencyDownload.ShowProgressContent);
        Assert.True(dashboard.DependencyDownload.CanOpenInstallerFolder);
        Assert.True(dashboard.DependencyDownload.CanRetryInstaller);
        Assert.True(dashboard.DependencyDownload.CanOpenSettings);
        Assert.Equal(installerPath, dashboard.DependencyDownload.InstallerFilePath);
        Assert.Equal(0, launcher.LaunchCount);

        // 2. OpenInstallerFolder opens parent folder of cached installer.
        dashboard.DependencyDownload.OpenInstallerFolderCommand.Execute(null);
        Assert.Equal(installerDir, openedFolder);

        // 3. RetryInstaller re-runs StartProfileAsync using cached installer and launches!
        dashboard.DependencyDownload.RetryInstallerCommand.Execute(null);
        for (var i = 0; i < 40 && launcher.LaunchCount == 0; i++)
        {
            await Task.Delay(25);
        }

        Assert.Equal(1, launcher.LaunchCount);
        Assert.Equal(2, deps.EnsureCalls);
        Assert.False(dashboard.DependencyDownload.IsOpen);
        Assert.Equal(ProfileStatus.Running, row.Status);

        // 4. OpenSettings callback works cleanly.
        dashboard.DependencyDownload.ShowManualInstallPrompt("Google Chrome", installerPath, "msg", null, null, () => openedSettings = true);
        dashboard.DependencyDownload.OpenSettingsCommand.Execute(null);
        Assert.True(openedSettings);
        Assert.False(dashboard.DependencyDownload.IsOpen);

        connFactory.ClearPools();
    }

    [Fact]
    public async Task SettingsViewModel_BrowserPaths_RefreshBrowseClear_AndOpenCoresDir()
    {
        var dbPath = Path.Combine(_tempRoot, "settings-paths.db");
        var coresDir = Path.Combine(_tempRoot, "cores");
        Directory.CreateDirectory(coresDir);
        var customExe = Path.Combine(_tempRoot, "browser.exe");
        await File.WriteAllBytesAsync(customExe, [1, 2, 3]);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();
        var settings = new SqliteAppSettingsRepository(connFactory);

        var detector = new StubDetector();
        string? openedDir = null;
        var vm = new SettingsViewModel(
            settings,
            defaultProfilesDir: Path.Combine(_tempRoot, "profiles"),
            defaultCoresDir: coresDir,
            openFolderAction: dir => openedDir = dir,
            browserDetector: detector,
            browserExecutablePicker: _ => Task.FromResult<string?>(customExe));

        Assert.True(vm.HasBrowserDetector);
        Assert.True(vm.HasOpenFolderAction);
        await vm.LoadAsync();
        Assert.Equal(4, vm.BrowserPaths.Count);

        vm.OpenCoresDirectoryCommand.Execute(null);
        Assert.Equal(coresDir, openedDir);

        await vm.BrowseBrowserExecutableCommand.ExecuteAsync(BrowserEngineType.CocCoc);
        var cocCocItem = vm.BrowserPaths.Single(b => b.EngineType == BrowserEngineType.CocCoc);
        Assert.True(cocCocItem.IsFound);
        Assert.True(cocCocItem.IsManual);
        Assert.Equal(customExe, cocCocItem.ExecutablePath);

        await vm.ClearBrowserManualPathCommand.ExecuteAsync(BrowserEngineType.CocCoc);
        Assert.False(cocCocItem.IsManual);

        await vm.RefreshBrowserDetectionCommand.ExecuteAsync(null);
        Assert.True(detector.SyncCalls >= 3);

        connFactory.ClearPools();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    private sealed class UacThenReadyDependencyService(string installerPath) : IBrowserDependencyService
    {
        public int EnsureCalls { get; private set; }

        public Task<BrowserDependencyStatus> IsReadyAsync(Profile profile, CancellationToken ct = default) =>
            Task.FromResult(new BrowserDependencyStatus(false, profile.BrowserEngine, null, true, "Chưa sẵn sàng"));

        public Task<BrowserDependencyStatus> IsEngineReadyAsync(BrowserEngineType engineType, Guid? preferredCoreId = null, CancellationToken ct = default) =>
            Task.FromResult(new BrowserDependencyStatus(false, engineType, null, true, "Chưa sẵn sàng"));

        public Task<BrowserDependencyResult> EnsureReadyAsync(Profile profile, IProgress<BrowserDependencyProgress>? progress = null, CancellationToken ct = default)
        {
            EnsureCalls++;
            if (EnsureCalls == 1)
            {
                return Task.FromResult(new BrowserDependencyResult(
                    false,
                    new BrowserDependencyStatus(false, profile.BrowserEngine, null, true, "Đã hủy UAC"),
                    DownloadedFilePath: installerPath,
                    RequiresManualInstall: true,
                    Message: $"Bạn đã hủy UAC. Bộ cài giữ tại '{installerPath}'."));
            }

            var core = new BrowserCore
            {
                Name = "Google Chrome",
                EngineType = profile.BrowserEngine,
                Version = "131.0.0",
                ExecutablePath = "/tmp/chrome",
                IsInstalled = true,
                IsDefault = true,
            };
            return Task.FromResult(new BrowserDependencyResult(
                true,
                new BrowserDependencyStatus(true, profile.BrowserEngine, core, false, "Sẵn sàng"),
                core,
                Message: "Sẵn sàng"));
        }
    }

    private sealed class StubDetector : IBrowserDetector
    {
        private readonly Dictionary<BrowserEngineType, string> _manual = [];
        public int SyncCalls { get; private set; }

        public Task<IReadOnlyList<BrowserDetectionResult>> DetectAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BrowserDetectionResult>>(
            [
                BuildResult(BrowserEngineType.Chrome, "Google Chrome"),
                BuildResult(BrowserEngineType.Edge, "Microsoft Edge"),
                BuildResult(BrowserEngineType.Brave, "Brave Browser"),
                BuildResult(BrowserEngineType.CocCoc, "Cốc Cốc"),
            ]);

        public Task<BrowserDetectionResult> DetectAsync(BrowserEngineType engineType, CancellationToken ct = default) =>
            Task.FromResult(BuildResult(engineType, engineType.ToString()));

        public Task<BrowserDetectionResult> SetManualPathAsync(BrowserEngineType engineType, string executablePath, CancellationToken ct = default)
        {
            _manual[engineType] = executablePath;
            return Task.FromResult(BuildResult(engineType, engineType.ToString()));
        }

        public Task ClearManualPathAsync(BrowserEngineType engineType, CancellationToken ct = default)
        {
            _manual.Remove(engineType);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<BrowserCore>> SyncSystemBrowsersAsync(CancellationToken ct = default)
        {
            SyncCalls++;
            return Task.FromResult<IReadOnlyList<BrowserCore>>([]);
        }

        private BrowserDetectionResult BuildResult(BrowserEngineType engine, string name) =>
            _manual.TryGetValue(engine, out var path)
                ? new BrowserDetectionResult(engine, name, true, path, "131.0", true, "Manual")
                : new BrowserDetectionResult(engine, name, false, null, null, false, "Auto");
    }

    private sealed class FakeLauncher : IBrowserLauncher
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
            return Task.FromResult<IBrowserLaunchSession>(new DummySession(request.Profile.Id));
        }

        private sealed class DummySession(Guid id) : IBrowserLaunchSession
        {
            public Guid ProfileId { get; } = id;
            public BrowserEngineType EngineType => BrowserEngineType.Chrome;
            public int ProcessId => 1;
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
