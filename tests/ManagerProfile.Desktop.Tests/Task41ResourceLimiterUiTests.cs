using System.Collections.Concurrent;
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

public sealed class Task41ResourceLimiterUiTests
{
    [Fact]
    public async Task ProfileEditor_SavesLoadsClonesResourceLimits_AndValidatesNegativeMemory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileT41Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "t41.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var profiles = new SqliteProfileRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var tags = new SqliteTagRepository(factory);
            var proxies = new SqliteProxyRepository(factory);
            var cores = new SqliteBrowserCoreRepository(factory);
            var extensions = new SqliteExtensionRepository(factory);
            var settings = new SqliteAppSettingsRepository(factory);
            var storage = new ProfileStorageService(new ProfileStorageOptions(Path.Combine(tempDir, "profiles")), profiles, extensions);

            var editor = new ProfileEditorViewModel(profiles, groups, tags, proxies, cores, extensions, settings, storage, new FingerprintGenerator());
            await editor.OpenForCreateAsync();

            editor.Name = "Low Mem Profile";
            editor.BlockImages = true;
            editor.BlockMedia = true;
            editor.BlockFonts = true;
            editor.DisableGpu = true;
            editor.BlockedUrlPatternsText = "*ads.test*\n*tracker.test*";
            editor.SelectedCpuPriorityOption = editor.CpuPriorityOptions.Single(o => o.Value == ProcessCpuPriority.Idle);
            editor.MaxMemoryMb = -5;

            await editor.SaveCommand.ExecuteAsync(null);
            Assert.Contains("không được âm", editor.ValidationError, StringComparison.OrdinalIgnoreCase);

            editor.MaxMemoryMb = 256;
            await editor.SaveCommand.ExecuteAsync(null);
            Assert.False(editor.IsOpen);

            var saved = (await profiles.GetAllAsync()).Single();
            var parsed = ResourceLimitConfig.FromJson(saved.ResourceLimitJson);
            Assert.True(parsed.BlockImages);
            Assert.True(parsed.BlockMedia);
            Assert.True(parsed.BlockFonts);
            Assert.True(parsed.DisableGpu);
            Assert.Equal(ProcessCpuPriority.Idle, parsed.CpuPriority);
            Assert.Equal(256, parsed.MaxMemoryMb);
            Assert.Equal(["*ads.test*", "*tracker.test*"], parsed.BlockedUrlPatterns);

            await editor.OpenForEditAsync(saved.Id);
            Assert.True(editor.BlockImages);
            Assert.Equal(256, editor.MaxMemoryMb);
            Assert.Equal(ProcessCpuPriority.Idle, editor.SelectedCpuPriorityOption.Value);
            Assert.Contains("*tracker.test*", editor.BlockedUrlPatternsText);
        }
        finally
        {
            factory.ClearPools();
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Dashboard_RefreshTelemetry_UpdatesIsOverMemoryLimitBadgeLive()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileT41DashTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "dash.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var profiles = new SqliteProfileRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var tags = new SqliteTagRepository(factory);
            var proxies = new SqliteProxyRepository(factory);
            var cores = new SqliteBrowserCoreRepository(factory);
            var extensions = new SqliteExtensionRepository(factory);
            var storage = new ProfileStorageService(new ProfileStorageOptions(Path.Combine(tempDir, "profiles")), profiles, extensions);
            var launcher = new OverLimitFakeLauncher();

            await cores.CreateAsync(new BrowserCore { Name = "Chrome", EngineType = BrowserEngineType.Chrome, Version = "131", ExecutablePath = "/bin/chrome", IsDefault = true });
            var profile = await profiles.CreateAsync(new Profile { Name = "Watch Me", BrowserEngine = BrowserEngineType.Chrome, UserDataDir = "/tmp/w1" });

            using var dashboard = new ProfilesDashboardViewModel(profiles, groups, tags, proxies, cores, extensions, storage, launcher);
            await dashboard.LoadAsync();

            var row = dashboard.FilteredProfiles.Single();
            await dashboard.StartProfileAsync(row);
            Assert.False(row.IsOverMemoryLimit);

            launcher.SetSnapshot(profile.Id, 300L * 1024L * 1024L, 256L * 1024L * 1024L, overLimit: true);
            dashboard.RefreshTelemetry();
            Assert.True(row.IsOverMemoryLimit);
            Assert.Equal("300.0 MB", row.RamDisplay);

            await dashboard.StopProfileAsync(row);
            Assert.False(row.IsOverMemoryLimit);
        }
        finally
        {
            factory.ClearPools();
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class OverLimitFakeLauncher : IBrowserLauncher
    {
        private readonly ConcurrentDictionary<Guid, FakeSession> _sessions = new();
        private readonly ConcurrentDictionary<Guid, ManagedProcessSnapshot> _snapshots = new();

        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped;
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => _sessions.Values.Cast<IBrowserLaunchSession>().ToArray();
        public IBrowserLaunchSession? GetSession(Guid profileId) => _sessions.TryGetValue(profileId, out var s) ? s : null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => _snapshots.TryGetValue(profileId, out var s) ? s : null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => _snapshots.Values.ToArray();

        public void SetSnapshot(Guid id, long memBytes, long maxBytes, bool overLimit) =>
            _snapshots[id] = new ManagedProcessSnapshot(id, 1000, 1000, true, memBytes, 1, DateTimeOffset.UtcNow, MaxMemoryBytes: maxBytes, IsOverMemoryLimit: overLimit);

        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default)
        {
            var id = request.Profile.Id;
            var s = new FakeSession(id);
            _sessions[id] = s;
            SetSnapshot(id, 64L * 1024L * 1024L, 256L * 1024L * 1024L, false);
            return Task.FromResult<IBrowserLaunchSession>(s);
        }

        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default)
        {
            _snapshots.TryRemove(profileId, out _);
            if (_sessions.TryRemove(profileId, out _))
            {
                SessionStopped?.Invoke(this, new BrowserSessionStoppedEventArgs(profileId, 1000, 0, DateTimeOffset.UtcNow, true));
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
            public int ProcessId => 1000;
            public int RemoteDebuggingPort => 9222;
            public string WebSocketDebuggerUrl => "ws://127.0.0.1:9222/devtools/browser/fake";
            public int? LocalProxyPort => null;
            public string UserDataDir => "/tmp/w1";
            public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
            public bool IsRunning => true;
            public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
