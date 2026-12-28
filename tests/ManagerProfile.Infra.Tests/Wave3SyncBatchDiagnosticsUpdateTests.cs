using System.Collections.Concurrent;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Automation;
using ManagerProfile.Infrastructure.Diagnostics;
using ManagerProfile.Infrastructure.Storage;
using ManagerProfile.Infrastructure.Updates;
using ManagerProfile.Platform.Sync;

namespace ManagerProfile.Infra.Tests;

public sealed class Wave3SyncBatchDiagnosticsUpdateTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-wave3-{Guid.NewGuid():N}");

    public Wave3SyncBatchDiagnosticsUpdateTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public void LinuxX11_AndMacOs_NativeLayoutsConstants_AndFallbackMessages()
    {
        if (IntPtr.Size == 8)
        {
            Assert.Equal(192, Marshal.SizeOf<LinuxX11Native.XEvent>());
            Assert.Equal(136, Marshal.SizeOf<LinuxX11Native.XWindowAttributes>());
            Assert.Equal(96, Marshal.SizeOf<LinuxX11Native.XKeyEvent>());
            Assert.Equal(96, Marshal.SizeOf<LinuxX11Native.XButtonEvent>());
            Assert.Equal(96, Marshal.SizeOf<LinuxX11Native.XMotionEvent>());
            Assert.Equal(24, (int)Marshal.OffsetOf<LinuxX11Native.XWindowAttributes>(nameof(LinuxX11Native.XWindowAttributes.visual)));
            Assert.Equal(128, (int)Marshal.OffsetOf<LinuxX11Native.XWindowAttributes>(nameof(LinuxX11Native.XWindowAttributes.screen)));
        }

        Assert.Equal(16, Marshal.SizeOf<MacOsInputNative.CGPoint>());
        Assert.Equal(WindowSyncConstants.SyncExtraInfoTag, LinuxX11Native.SyncExtraInfoTag);
        Assert.Equal(WindowSyncConstants.SyncExtraInfoTag, MacOsInputNative.SyncExtraInfoTag);
        Assert.True(MacOsInputNative.IsSyntheticEvent(MacOsInputNative.SyncExtraInfoTag));
        Assert.False(MacOsInputNative.IsSyntheticEvent(0));
        Assert.True(MacOsInputNative.BuildEventMask() != 0);

        // Wayland & missing DISPLAY return crisp Vietnamese errors without crashing.
        var waylandMsg = LinuxX11Native.CheckEnvironment(k => k == "XDG_SESSION_TYPE" ? "wayland" : null);
        Assert.NotNull(waylandMsg);
        Assert.Contains("Wayland", waylandMsg, StringComparison.Ordinal);
        Assert.Contains("X11", waylandMsg, StringComparison.Ordinal);

        var noDisplayMsg = LinuxX11Native.CheckEnvironment(_ => null);
        Assert.NotNull(noDisplayMsg);
        Assert.Contains("DISPLAY", noDisplayMsg, StringComparison.Ordinal);

        Assert.Null(LinuxX11Native.CheckEnvironment(k => k == "DISPLAY" ? ":0" : k == "XDG_SESSION_TYPE" ? "x11" : null));

        using var hook = new LinuxX11InputHook(getEnv: _ => null);
        Assert.False(hook.IsSupported);
        Assert.False(hook.Start().Success);

        using var macHook = new MacOsInputHook();
        if (!OperatingSystem.IsMacOS())
        {
            Assert.False(macHook.IsSupported);
            Assert.Contains("Accessibility", macHook.UnsupportedReason, StringComparison.Ordinal);
            Assert.False(macHook.Start().Success);
        }
    }

    [Fact]
    public async Task BatchAutomationRunner_RespectsConcurrency_PassesEnvVars_CapturesLogs_Timeouts_AndStopsBrowsers()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var db = new SqliteTestDatabase();
        await db.InitializeAsync();
        await db.BrowserCores.CreateAsync(new BrowserCore
        {
            Name = "Stub Chrome",
            EngineType = BrowserEngineType.Chrome,
            Version = "131.0.0",
            ExecutablePath = "/bin/true",
            IsSystemBrowser = true,
            IsDefault = true,
        });

        var profiles = new List<Profile>();
        for (var i = 0; i < 5; i++)
        {
            profiles.Add(await db.Profiles.CreateAsync(new Profile
            {
                Name = $"Batch P{i + 1}",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = Path.Combine(_tempRoot, $"b-{i}"),
                FingerprintSeed = $"s-{i}",
            }));
        }

        var launcher = new FakeTrackingLauncher();
        var runner = new BatchAutomationRunner(
            db.Profiles,
            launcher,
            db.BrowserCores,
            db.Proxies,
            apiUrlProvider: () => "http://127.0.0.1:19995",
            apiKeyProvider: () => "secret-api-key");

        var scriptPath = Path.Combine(_tempRoot, "worker.sh");
        await File.WriteAllTextAsync(
            scriptPath,
            $$"""
            #!/bin/sh
            echo "START $MP_PROFILE_ID $MP_PROFILE_NAME port=$MP_DEBUG_PORT api=$MP_API_URL key=$MP_API_KEY ws=$MP_WS_ENDPOINT arg=$1"
            echo "ERR $MP_PROFILE_NAME" >&2
            sleep 0.15
            echo "DONE $MP_PROFILE_NAME"
            """);

        var logs = new ConcurrentQueue<BatchLogEntry>();
        runner.LogLineReceived += (_, e) => logs.Enqueue(e);

        var summary = await runner.RunAsync(new BatchAutomationRequest
        {
            ProfileIds = profiles.Select(p => p.Id).ToArray(),
            ExecutablePath = "/bin/sh",
            ArgumentsTemplate = $"\"{scriptPath}\" {{profile_id}}",
            MaxConcurrency = 2,
            TimeoutPerProfileSeconds = 15,
            AutoStartAndStopProfile = true,
        });

        Assert.Equal(5, summary.TotalCount);
        Assert.Equal(5, summary.SucceededCount);
        Assert.Equal(0, summary.FailedCount);
        Assert.True(launcher.PeakConcurrent <= 2, $"Expected peak concurrency <= 2, got {launcher.PeakConcurrent}");
        Assert.Equal(5, launcher.StartedIds.Count);
        Assert.Equal(5, launcher.StoppedIds.Count);
        Assert.Empty(launcher.ActiveSessions);

        var allLogs = logs.ToArray();
        Assert.Contains(allLogs, l => !l.IsError && l.Line.Contains("key=secret-api-key", StringComparison.Ordinal) && l.Line.Contains("ws=ws://127.0.0.1:", StringComparison.Ordinal));
        Assert.Contains(allLogs, l => l.IsError && l.Line.Contains("ERR Batch P1", StringComparison.Ordinal));

        // Verify timeout kills child script cleanly and still stops browser in finally.
        var timeoutLauncher = new FakeTrackingLauncher();
        var timeoutRunner = new BatchAutomationRunner(db.Profiles, timeoutLauncher, db.BrowserCores);
        var timeoutSummary = await timeoutRunner.RunAsync(new BatchAutomationRequest
        {
            ProfileIds = [profiles[0].Id],
            ExecutablePath = "/bin/sh",
            ArgumentsTemplate = "-c \"sleep 30\"",
            MaxConcurrency = 1,
            TimeoutPerProfileSeconds = 5,
            AutoStartAndStopProfile = true,
        });
        Assert.Equal(1, timeoutSummary.TimedOutCount);
        Assert.Single(timeoutLauncher.StoppedIds);
        Assert.Empty(timeoutLauncher.ActiveSessions);
    }

    [Fact]
    public async Task DiagnosticsService_CleansOnlyStoppedProfileLocks_AndReadsCrashLogs()
    {
        await using var db = new SqliteTestDatabase();
        await db.InitializeAsync();
        var storage = new ProfileStorageService(
            new ProfileStoragePathProvider(Path.Combine(_tempRoot, "diag-profiles")),
            db.Profiles,
            db.Extensions);

        var stoppedId = Guid.NewGuid();
        var stoppedDir = await storage.CreateUserDataDirectoryAsync(stoppedId, BrowserEngineType.Chrome);
        await db.Profiles.CreateAsync(new Profile
        {
            Id = stoppedId,
            Name = "Stopped",
            BrowserEngine = BrowserEngineType.Chrome,
            UserDataDir = stoppedDir,
            FingerprintSeed = "st",
            Status = ProfileStatus.Stopped,
        });

        var runningId = Guid.NewGuid();
        var runningDir = await storage.CreateUserDataDirectoryAsync(runningId, BrowserEngineType.Chrome);
        await db.Profiles.CreateAsync(new Profile
        {
            Id = runningId,
            Name = "Running",
            BrowserEngine = BrowserEngineType.Chrome,
            UserDataDir = runningDir,
            FingerprintSeed = "rn",
            Status = ProfileStatus.Running,
        });

        // Create stale locks on stopped (including dangling symlink on Linux/macOS) and locks on running.
        var stoppedLock = Path.Combine(stoppedDir, "SingletonLock");
        var stoppedSocket = Path.Combine(stoppedDir, "SingletonSocket");
        var stoppedDefaultLock = Path.Combine(stoppedDir, "Default", "lockfile");
        var runningLock = Path.Combine(runningDir, "SingletonLock");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(stoppedLock, "dead-host-99999");
        }
        else
        {
            await File.WriteAllTextAsync(stoppedLock, "lock");
        }

        await File.WriteAllTextAsync(stoppedSocket, "sock");
        await File.WriteAllTextAsync(stoppedDefaultLock, "lf");
        await File.WriteAllTextAsync(runningLock, "live-lock");

        var logPath = Path.Combine(_tempRoot, "logs", "crash.log");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        await File.WriteAllTextAsync(logPath, "line-1\nline-2\nline-3\nline-4\n");

        var diag = new DiagnosticsService(db.Profiles, storage, browserLauncher: null, crashLogPath: logPath);

        var scan = await diag.ScanStaleLocksAsync();
        Assert.Equal(1, scan.ScannedProfilesCount);
        Assert.Equal(1, scan.SkippedRunningCount);
        Assert.Equal(3, scan.LockFiles.Count);

        var clean = await diag.CleanStaleLocksAsync();
        Assert.Equal(3, clean.DeletedCount);
        Assert.Equal(1, clean.SkippedRunningCount);
        Assert.Equal(0, clean.FailedCount);
        Assert.False(File.Exists(stoppedLock));
        Assert.False(File.Exists(stoppedSocket));
        Assert.False(File.Exists(stoppedDefaultLock));
        Assert.True(File.Exists(runningLock));

        var recent = await diag.ReadRecentLogsAsync(maxLines: 2);
        Assert.DoesNotContain("line-1", recent, StringComparison.Ordinal);
        Assert.Contains("line-3", recent, StringComparison.Ordinal);
        Assert.Contains("line-4", recent, StringComparison.Ordinal);

        var report = await diag.BuildReportAsync("1.0.0", "API: 127.0.0.1:19995", "/tmp/cores", maxLogLines: 10);
        Assert.Equal("1.0.0", report.AppVersion);
        Assert.Equal(2, report.TotalProfilesCount);
        Assert.Equal(1, report.RunningProfilesCount);
        Assert.Contains("line-4", report.RecentLogsText, StringComparison.Ordinal);

        Assert.Equal(1, await diag.ClearOldLogsAsync());
        Assert.False(File.Exists(logPath));
    }

    [Fact]
    public async Task GitHubAppUpdateService_HandlesNewRelease_UpToDate_403_AndTimeout()
    {
        const string newerJson = """
            {
              "tag_name": "v1.2.0",
              "html_url": "https://github.com/vynhatduy/manager-profile/releases/tag/v1.2.0",
              "body": "Release notes here",
              "assets": [
                { "name": "ManagerProfile-v1.2.0-linux-x64.tar.gz", "browser_download_url": "https://example.com/lin.tar.gz", "size": 100 },
                { "name": "ManagerProfile-v1.2.0-linux-x64.AppImage", "browser_download_url": "https://example.com/lin.AppImage", "size": 200 },
                { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.com/SHA256SUMS.txt", "size": 50 }
              ]
            }
            """;

        // 1. Newer release available
        using (var client = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(newerJson, Encoding.UTF8, "application/json"),
        })))
        {
            var updater = new GitHubAppUpdateService(client, currentVersion: "1.0.0", updatesRootDirectory: Path.Combine(_tempRoot, "u1"));
            var res = await updater.CheckForUpdateAsync();
            Assert.True(res.Succeeded);
            Assert.NotNull(res.UpdateInfo);
            Assert.True(res.UpdateInfo!.IsUpdateAvailable);
            Assert.Equal("1.2.0", res.UpdateInfo.LatestVersion);
            Assert.NotNull(res.UpdateInfo.AssetName);
        }

        // 2. Up to date
        using (var client = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(newerJson, Encoding.UTF8, "application/json"),
        })))
        {
            var updater = new GitHubAppUpdateService(client, currentVersion: "1.2.0", updatesRootDirectory: Path.Combine(_tempRoot, "u2"));
            var res = await updater.CheckForUpdateAsync();
            Assert.True(res.Succeeded);
            Assert.NotNull(res.UpdateInfo);
            Assert.False(res.UpdateInfo!.IsUpdateAvailable);
        }

        // 3. HTTP 403 rate-limit handled gracefully
        using (var client = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden))))
        {
            var updater = new GitHubAppUpdateService(client, currentVersion: "1.0.0", updatesRootDirectory: Path.Combine(_tempRoot, "u3"));
            var res = await updater.CheckForUpdateAsync();
            Assert.False(res.Succeeded);
            Assert.Contains("rate-limit", res.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        }

        // 4. Timeout / network exception handled gracefully
        using (var client = new HttpClient(new StubHttpHandler(_ => throw new TaskCanceledException("timeout"))))
        {
            var updater = new GitHubAppUpdateService(client, currentVersion: "1.0.0", updatesRootDirectory: Path.Combine(_tempRoot, "u4"));
            var res = await updater.CheckForUpdateAsync();
            Assert.False(res.Succeeded);
            Assert.NotNull(res.ErrorMessage);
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

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    private sealed class FakeTrackingLauncher : IBrowserLauncher
    {
        private readonly ConcurrentDictionary<Guid, FakeSession> _sessions = new();
        private int _currentConcurrent;
        private int _peakConcurrent;

        public ConcurrentBag<Guid> StartedIds { get; } = [];
        public ConcurrentBag<Guid> StoppedIds { get; } = [];
        public int PeakConcurrent => Volatile.Read(ref _peakConcurrent);

        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped
        {
            add { }
            remove { }
        }

        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => _sessions.Values.Cast<IBrowserLaunchSession>().ToArray();
        public IBrowserLaunchSession? GetSession(Guid profileId) => _sessions.TryGetValue(profileId, out var s) ? s : null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];

        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken cancellationToken = default)
        {
            var session = new FakeSession(request.Profile.Id);
            _sessions[request.Profile.Id] = session;
            StartedIds.Add(request.Profile.Id);

            var now = Interlocked.Increment(ref _currentConcurrent);
            int observed;
            while (now > (observed = Volatile.Read(ref _peakConcurrent)))
            {
                Interlocked.CompareExchange(ref _peakConcurrent, now, observed);
            }

            return Task.FromResult<IBrowserLaunchSession>(session);
        }

        public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default)
        {
            if (_sessions.TryRemove(profileId, out _))
            {
                Interlocked.Decrement(ref _currentConcurrent);
                StoppedIds.Add(profileId);
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }

        public Task StopAllAsync(CancellationToken cancellationToken = default)
        {
            foreach (var id in _sessions.Keys.ToArray())
            {
                _ = StopAsync(id, cancellationToken);
            }

            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private sealed class FakeSession(Guid id) : IBrowserLaunchSession
        {
            public Guid ProfileId { get; } = id;
            public BrowserEngineType EngineType => BrowserEngineType.Chrome;
            public int ProcessId => 9999;
            public int RemoteDebuggingPort => 49222;
            public string WebSocketDebuggerUrl => $"ws://127.0.0.1:49222/devtools/browser/{ProfileId:N}";
            public int? LocalProxyPort => null;
            public string UserDataDir => string.Empty;
            public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
            public bool IsRunning => true;
            public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
