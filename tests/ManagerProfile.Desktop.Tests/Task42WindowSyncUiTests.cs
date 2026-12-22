using System.Collections.Concurrent;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.ViewModels;

namespace ManagerProfile.Desktop.Tests;

public sealed class Task42WindowSyncUiTests
{
    [Fact]
    public async Task WindowSyncViewModel_SelectsMasterExcludesFromSlaves_StartsAndStops()
    {
        var p1 = new ProfileRowViewModel(Guid.NewGuid(), "Master Chrome", null, BrowserEngineType.Chrome, null, "", [], [], "Direct", "", "/tmp/1", ProfileStatus.Running);
        var p2 = new ProfileRowViewModel(Guid.NewGuid(), "Slave Edge", null, BrowserEngineType.Edge, null, "", [], [], "Direct", "", "/tmp/2", ProfileStatus.Running);
        var p3 = new ProfileRowViewModel(Guid.NewGuid(), "Slave Brave", null, BrowserEngineType.Brave, null, "", [], [], "Direct", "", "/tmp/3", ProfileStatus.Running);

        var launcher = new FakeLauncher([p1.Id, p2.Id, p3.Id]);
        var synchronizer = new FakeSynchronizer();
        using var vm = new WindowSyncViewModel(synchronizer, launcher, () => [p1, p2, p3]);

        vm.Open();
        Assert.True(vm.IsOpen);
        Assert.Equal(3, vm.MasterOptions.Count);
        Assert.Equal(p1.Id, vm.SelectedMasterOption!.Value);
        Assert.Equal(2, vm.SlaveOptions.Count);
        Assert.DoesNotContain(vm.SlaveOptions, s => s.Value == p1.Id);

        // Switching master updates slaves immediately.
        vm.SelectedMasterOption = vm.MasterOptions.Single(m => m.Value == p2.Id);
        Assert.DoesNotContain(vm.SlaveOptions, s => s.Value == p2.Id);
        Assert.Contains(vm.SlaveOptions, s => s.Value == p1.Id);

        // Rejects starting without selecting any slave.
        await vm.StartSyncCommand.ExecuteAsync(null);
        Assert.Contains("slave", vm.ValidationError, StringComparison.OrdinalIgnoreCase);

        // Select 2 slaves and start with jitter & toggles.
        foreach (var s in vm.SlaveOptions) s.IsSelected = true;
        vm.SyncMouseMove = true;
        vm.JitterMinMs = 5;
        vm.JitterMaxMs = 20;
        await vm.ToggleSyncCommand.ExecuteAsync(null);

        Assert.True(vm.IsActive);
        Assert.Equal("Stop Sync", vm.ActionButtonText);
        Assert.NotNull(synchronizer.LastConfig);
        Assert.Equal(p2.Id, synchronizer.LastConfig.Master.ProfileId);
        Assert.Equal(2, synchronizer.LastConfig.Slaves.Count);
        Assert.True(synchronizer.LastConfig.Options.SyncMouseMove);
        Assert.Equal(20, synchronizer.LastConfig.Options.JitterMaxMs);

        // Toggle again stops sync.
        await vm.ToggleSyncCommand.ExecuteAsync(null);
        Assert.False(vm.IsActive);
        Assert.Equal("Start Sync", vm.ActionButtonText);
    }

    private sealed class FakeSynchronizer : IWindowSynchronizer
    {
        public bool IsActive { get; private set; }
        public Guid? MasterProfileId { get; private set; }
        public int SlaveCount { get; private set; }
        public bool IsPlatformSupported => true;
        public string? PlatformNote => null;
        public WindowSyncSessionConfig? LastConfig { get; private set; }
        public event EventHandler<WindowSyncStatusChangedEventArgs>? StatusChanged;

        public Task<WindowSyncResult> StartAsync(WindowSyncSessionConfig config, CancellationToken ct = default)
        {
            LastConfig = config;
            IsActive = true;
            MasterProfileId = config.Master.ProfileId;
            SlaveCount = config.Slaves.Count;
            StatusChanged?.Invoke(this, new(true, MasterProfileId, SlaveCount, "Running"));
            return Task.FromResult(new WindowSyncResult(true, "Running"));
        }

        public Task StopAsync(CancellationToken ct = default)
        {
            IsActive = false;
            MasterProfileId = null;
            SlaveCount = 0;
            StatusChanged?.Invoke(this, new(false, null, 0, "Stopped"));
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeLauncher(IEnumerable<Guid> runningIds) : IBrowserLauncher
    {
        private readonly ConcurrentDictionary<Guid, FakeSession> _sessions = new(
            runningIds.Select(id => new KeyValuePair<Guid, FakeSession>(id, new FakeSession(id))));
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped
        {
            add { }
            remove { }
        }
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => _sessions.Values.Cast<IBrowserLaunchSession>().ToArray();
        public IBrowserLaunchSession? GetSession(Guid profileId) => _sessions.TryGetValue(profileId, out var s) ? s : null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(false);
        public Task StopAllAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private sealed class FakeSession(Guid id) : IBrowserLaunchSession
        {
            public Guid ProfileId { get; } = id;
            public BrowserEngineType EngineType => BrowserEngineType.Chrome;
            public int ProcessId => 1234;
            public int RemoteDebuggingPort => 9222;
            public string WebSocketDebuggerUrl => "ws://127.0.0.1:9222/devtools/browser/fake";
            public int? LocalProxyPort => null;
            public string UserDataDir => "/tmp/udd";
            public DateTimeOffset StartedAt => DateTimeOffset.UtcNow;
            public bool IsRunning => true;
            public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
