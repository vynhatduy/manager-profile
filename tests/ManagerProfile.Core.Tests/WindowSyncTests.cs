using System.Collections.Concurrent;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Windows;

namespace ManagerProfile.Core.Tests;

public sealed class WindowSyncTests
{
    [Fact]
    public void WindowCoordinateMapper_MapsProportionally_AndHandlesSecondaryMonitorsAndBounds()
    {
        var master = new WindowBounds(0, 0, 1001, 501);
        var slave = new WindowBounds(-1920, 100, 2001, 1001);

        // Exact center maps to exact center.
        Assert.True(WindowCoordinateMapper.TryMapScreenToSlaveClient(500, 250, master, slave, out var cx, out var cy));
        Assert.Equal(1000, cx);
        Assert.Equal(500, cy);

        // Corners map cleanly.
        Assert.True(WindowCoordinateMapper.TryMapScreenToSlaveClient(0, 0, master, slave, out var tlx, out var tly));
        Assert.Equal(0, tlx);
        Assert.Equal(0, tly);

        Assert.True(WindowCoordinateMapper.TryMapScreenToSlaveClient(1000, 500, master, slave, out var brx, out var bry));
        Assert.Equal(2000, brx);
        Assert.Equal(1000, bry);

        // Outside master client area rejected.
        Assert.False(WindowCoordinateMapper.TryMapScreenToSlaveClient(-1, 10, master, slave, out _, out _));
        Assert.False(WindowCoordinateMapper.TryMapScreenToSlaveClient(1001, 10, master, slave, out _, out _));
        Assert.False(WindowCoordinateMapper.TryMapScreenToSlaveClient(10, 501, master, slave, out _, out _));

        // Invalid rect rejected.
        Assert.False(WindowCoordinateMapper.TryMapScreenToSlaveClient(0, 0, new WindowBounds(0, 0, 0, 100), slave, out _, out _));
    }

    [Fact]
    public async Task WindowSyncCoordinator_BroadcastsInParallel_FiltersFocusTogglesEcho_AndStopsOnMasterExit()
    {
        var master = new WindowTarget(Guid.NewGuid(), 100);
        var slave1 = new WindowTarget(Guid.NewGuid(), 200);
        var slave2 = new WindowTarget(Guid.NewGuid(), 300);

        var hook = new FakeInputHook();
        var dispatcher = new FakeInputDispatcher(master.ProfileId, new Dictionary<Guid, WindowBounds>
        {
            [master.ProfileId] = new(0, 0, 1001, 501),
            [slave1.ProfileId] = new(1000, 0, 501, 251),
            [slave2.ProfileId] = new(1600, 0, 2001, 1001),
        });
        var launcher = new FakeLauncher();
        var recordedDelays = new ConcurrentQueue<int>();

        await using var coordinator = new WindowSyncCoordinator(
            hook,
            dispatcher,
            launcher,
            randomJitter: (min, max) => (min + max) / 2,
            delayAsync: (ms, _) =>
            {
                recordedDelays.Enqueue(ms);
                return Task.CompletedTask;
            });

        var result = await coordinator.StartAsync(new WindowSyncSessionConfig(
            master,
            [master, slave1, slave1, slave2], // duplicate + master-self should be deduplicated
            new WindowSyncOptions
            {
                SyncClicks = true,
                SyncMouseMove = false,
                SyncScroll = true,
                SyncKeyboard = true,
                JitterMinMs = 10,
                JitterMaxMs = 30,
            }));

        Assert.True(result.Success);
        Assert.True(coordinator.IsActive);
        Assert.Equal(2, coordinator.SlaveCount);
        Assert.True(hook.IsRunning);

        // 1. Echo-loop synthetic event ignored.
        await coordinator.ProcessInputForTestingAsync(new SyncInputEvent(SyncInputEventType.MouseDown, 500, 250, SyncMouseButton.Left, IsSynthetic: true));
        Assert.Empty(dispatcher.Dispatched);

        // 2. MouseMove disabled by toggle -> ignored.
        await coordinator.ProcessInputForTestingAsync(new SyncInputEvent(SyncInputEventType.MouseMove, 500, 250));
        Assert.Empty(dispatcher.Dispatched);

        // 3. Master unfocused -> ignored.
        dispatcher.MasterFocused = false;
        await coordinator.ProcessInputForTestingAsync(new SyncInputEvent(SyncInputEventType.MouseDown, 500, 250, SyncMouseButton.Left));
        Assert.Empty(dispatcher.Dispatched);

        // 4. Master focused click -> mapped proportionally and broadcast to both slaves with jitter.
        dispatcher.MasterFocused = true;
        await coordinator.ProcessInputForTestingAsync(new SyncInputEvent(SyncInputEventType.MouseDown, 500, 250, SyncMouseButton.Left));
        Assert.Equal(2, dispatcher.Dispatched.Count);
        Assert.All(dispatcher.Dispatched, d => Assert.True(d.Event.IsSynthetic));

        var s1 = dispatcher.Dispatched.Single(d => d.Target.ProfileId == slave1.ProfileId);
        Assert.Equal(250, s1.ClientX);
        Assert.Equal(125, s1.ClientY);

        var s2 = dispatcher.Dispatched.Single(d => d.Target.ProfileId == slave2.ProfileId);
        Assert.Equal(1000, s2.ClientX);
        Assert.Equal(500, s2.ClientY);

        Assert.All(recordedDelays, d => Assert.Equal(20, d));

        // 5. Keyboard event dispatches cleanly without pointer coordinates.
        dispatcher.Dispatched.Clear();
        await coordinator.ProcessInputForTestingAsync(new SyncInputEvent(SyncInputEventType.KeyDown, VirtualKeyCode: 0x41));
        Assert.Equal(2, dispatcher.Dispatched.Count);
        Assert.All(dispatcher.Dispatched, d => Assert.Null(d.ClientX));

        // 6. Auto-stops immediately when Master browser exits.
        launcher.RaiseStopped(master.ProfileId);
        Assert.False(coordinator.IsActive);
        Assert.False(hook.IsRunning);
    }

    [Fact]
    public async Task WindowSyncCoordinator_RejectsUnsupportedHookAndInvalidJitter()
    {
        var hook = new FakeInputHook { IsSupported = false, UnsupportedReason = "No hook" };
        var dispatcher = new FakeInputDispatcher(Guid.Empty, []);
        await using var coord = new WindowSyncCoordinator(hook, dispatcher);

        var unsupported = await coord.StartAsync(new WindowSyncSessionConfig(
            new WindowTarget(Guid.NewGuid(), 1),
            [new WindowTarget(Guid.NewGuid(), 2)],
            new WindowSyncOptions()));
        Assert.False(unsupported.Success);
        Assert.Equal("No hook", unsupported.Message);

        hook.IsSupported = true;
        var badJitter = await coord.StartAsync(new WindowSyncSessionConfig(
            new WindowTarget(Guid.NewGuid(), 1),
            [new WindowTarget(Guid.NewGuid(), 2)],
            new WindowSyncOptions { JitterMinMs = 50, JitterMaxMs = 10 }));
        Assert.False(badJitter.Success);
    }

    private sealed class FakeInputHook : IInputHook
    {
        public bool IsSupported { get; set; } = true;
        public bool IsRunning { get; private set; }
        public string? UnsupportedReason { get; set; }
        public event EventHandler<SyncInputEvent>? InputReceived
        {
            add { }
            remove { }
        }
        public WindowSyncResult Start() { IsRunning = true; return new(true); }
        public void Stop() => IsRunning = false;
        public void Dispose() => Stop();
    }

    private sealed record DispatchRecord(WindowTarget Target, SyncInputEvent Event, int? ClientX, int? ClientY);

    private sealed class FakeInputDispatcher(Guid masterId, Dictionary<Guid, WindowBounds> rects) : IInputDispatcher
    {
        public bool IsSupported => true;
        public string? UnsupportedReason => null;
        public bool MasterFocused { get; set; } = true;
        public ConcurrentQueue<DispatchRecord> Dispatched { get; } = new();

        public bool IsTargetFocused(WindowTarget target) => target.ProfileId == masterId && MasterFocused;

        public bool TryGetClientArea(WindowTarget target, out WindowBounds bounds) =>
            rects.TryGetValue(target.ProfileId, out bounds!);

        public Task DispatchAsync(WindowTarget target, SyncInputEvent inputEvent, int? slaveClientX, int? slaveClientY, CancellationToken ct = default)
        {
            Dispatched.Enqueue(new DispatchRecord(target, inputEvent, slaveClientX, slaveClientY));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeLauncher : IBrowserLauncher
    {
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped;
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => [];
        public IBrowserLaunchSession? GetSession(Guid profileId) => null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(false);
        public Task StopAllAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public void RaiseStopped(Guid profileId) =>
            SessionStopped?.Invoke(this, new BrowserSessionStoppedEventArgs(profileId, 100, 0, DateTimeOffset.UtcNow, false));
    }
}
