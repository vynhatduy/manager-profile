using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Windows;

public sealed class WindowSyncCoordinator : IWindowSynchronizer
{
    private readonly IInputHook _hook;
    private readonly IInputDispatcher _dispatcher;
    private readonly IBrowserLauncher? _browserLauncher;
    private readonly Func<int, int, int> _randomJitter;
    private readonly Func<int, CancellationToken, Task> _delayAsync;
    private readonly object _stateLock = new();

    private WindowSyncSessionConfig? _activeConfig;
    private CancellationTokenSource? _sessionCts;
    private int _disposed;

    public WindowSyncCoordinator(
        IInputHook hook,
        IInputDispatcher dispatcher,
        IBrowserLauncher? browserLauncher = null,
        Func<int, int, int>? randomJitter = null,
        Func<int, CancellationToken, Task>? delayAsync = null)
    {
        ArgumentNullException.ThrowIfNull(hook);
        ArgumentNullException.ThrowIfNull(dispatcher);

        _hook = hook;
        _dispatcher = dispatcher;
        _browserLauncher = browserLauncher;
        _randomJitter = randomJitter ?? ((min, max) => Random.Shared.Next(min, max + 1));
        _delayAsync = delayAsync ?? ((ms, ct) => Task.Delay(ms, ct));

        _hook.InputReceived += OnInputReceived;
        if (_browserLauncher is not null)
        {
            _browserLauncher.SessionStopped += OnBrowserSessionStopped;
        }
    }

    public event EventHandler<WindowSyncStatusChangedEventArgs>? StatusChanged;

    public bool IsActive
    {
        get
        {
            lock (_stateLock)
            {
                return _activeConfig is not null;
            }
        }
    }

    public Guid? MasterProfileId
    {
        get
        {
            lock (_stateLock)
            {
                return _activeConfig?.Master.ProfileId;
            }
        }
    }

    public int SlaveCount
    {
        get
        {
            lock (_stateLock)
            {
                return _activeConfig?.Slaves.Count ?? 0;
            }
        }
    }

    public bool IsPlatformSupported => _hook.IsSupported && _dispatcher.IsSupported;

    public string? PlatformNote =>
        !_hook.IsSupported ? _hook.UnsupportedReason :
        !_dispatcher.IsSupported ? _dispatcher.UnsupportedReason :
        null;

    public Task<WindowSyncResult> StartAsync(WindowSyncSessionConfig config, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(config.Master);
        ArgumentNullException.ThrowIfNull(config.Slaves);
        ArgumentNullException.ThrowIfNull(config.Options);

        if (!IsPlatformSupported)
        {
            return Task.FromResult(new WindowSyncResult(false, PlatformNote ?? "Window synchronization is not supported on this OS."));
        }

        if (config.Master.ProfileId == Guid.Empty)
        {
            return Task.FromResult(new WindowSyncResult(false, "Master profile must be valid."));
        }

        if (config.Options.JitterMinMs < 0 || config.Options.JitterMaxMs < config.Options.JitterMinMs)
        {
            return Task.FromResult(new WindowSyncResult(false, "Jitter range must satisfy 0 <= JitterMinMs <= JitterMaxMs."));
        }

        var distinctSlaves = config.Slaves
            .Where(s => s.ProfileId != Guid.Empty && s.ProfileId != config.Master.ProfileId)
            .DistinctBy(s => s.ProfileId)
            .ToArray();

        if (distinctSlaves.Length == 0)
        {
            return Task.FromResult(new WindowSyncResult(false, "Select at least one running slave profile distinct from Master."));
        }

        var normalized = new WindowSyncSessionConfig(config.Master, distinctSlaves, config.Options);

        lock (_stateLock)
        {
            if (_activeConfig is not null)
            {
                return Task.FromResult(new WindowSyncResult(false, "Window synchronizer is already running."));
            }

            var hookResult = _hook.Start();
            if (!hookResult.Success)
            {
                return Task.FromResult(hookResult);
            }

            _activeConfig = normalized;
            _sessionCts = new CancellationTokenSource();
        }

        var message = $"Syncing Master -> {distinctSlaves.Length} slave window(s).";
        StatusChanged?.Invoke(this, new WindowSyncStatusChangedEventArgs(true, normalized.Master.ProfileId, distinctSlaves.Length, message));
        return Task.FromResult(new WindowSyncResult(true, message));
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        StopInternal("Window synchronization stopped.");
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _hook.InputReceived -= OnInputReceived;
        if (_browserLauncher is not null)
        {
            _browserLauncher.SessionStopped -= OnBrowserSessionStopped;
        }

        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _hook.Dispose();
        if (_dispatcher is IDisposable disposableDispatcher)
        {
            disposableDispatcher.Dispose();
        }
    }

    internal Task ProcessInputForTestingAsync(SyncInputEvent inputEvent) => HandleInputAsync(inputEvent);

    private void OnInputReceived(object? sender, SyncInputEvent e)
    {
        _ = Task.Run(() => HandleInputAsync(e));
    }

    private async Task HandleInputAsync(SyncInputEvent inputEvent)
    {
        if (inputEvent.IsSynthetic)
        {
            return;
        }

        WindowSyncSessionConfig? config;
        CancellationToken token;
        lock (_stateLock)
        {
            config = _activeConfig;
            token = _sessionCts?.Token ?? CancellationToken.None;
        }

        if (config is null || token.IsCancellationRequested)
        {
            return;
        }

        if (!ShouldSyncEvent(inputEvent.EventType, config.Options))
        {
            return;
        }

        if (!_dispatcher.IsTargetFocused(config.Master))
        {
            return;
        }

        var isPointerEvent = inputEvent.EventType is
            SyncInputEventType.MouseMove or
            SyncInputEventType.MouseDown or
            SyncInputEventType.MouseUp or
            SyncInputEventType.MouseWheel;

        WindowBounds masterRect = new(0, 0, 0, 0);
        if (isPointerEvent && !_dispatcher.TryGetClientArea(config.Master, out masterRect))
        {
            return;
        }

        var tasks = new List<Task>(config.Slaves.Count);
        foreach (var slave in config.Slaves)
        {
            int? slaveX = null;
            int? slaveY = null;

            if (isPointerEvent)
            {
                if (!_dispatcher.TryGetClientArea(slave, out var slaveRect))
                {
                    continue;
                }

                if (!WindowCoordinateMapper.TryMapScreenToSlaveClient(
                        inputEvent.ScreenX,
                        inputEvent.ScreenY,
                        masterRect,
                        slaveRect,
                        out var mappedX,
                        out var mappedY))
                {
                    continue;
                }

                slaveX = mappedX;
                slaveY = mappedY;
            }

            tasks.Add(DispatchToSlaveWithJitterAsync(slave, inputEvent, slaveX, slaveY, config.Options, token));
        }

        if (tasks.Count > 0)
        {
            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task DispatchToSlaveWithJitterAsync(
        WindowTarget slave,
        SyncInputEvent inputEvent,
        int? slaveX,
        int? slaveY,
        WindowSyncOptions options,
        CancellationToken cancellationToken)
    {
        if (options.JitterMaxMs > 0)
        {
            var delayMs = options.JitterMinMs == options.JitterMaxMs
                ? options.JitterMinMs
                : _randomJitter(options.JitterMinMs, options.JitterMaxMs);
            if (delayMs > 0)
            {
                await _delayAsync(delayMs, cancellationToken).ConfigureAwait(false);
            }
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var syntheticEvent = inputEvent with { IsSynthetic = true };
        await _dispatcher.DispatchAsync(slave, syntheticEvent, slaveX, slaveY, cancellationToken).ConfigureAwait(false);
    }

    private void OnBrowserSessionStopped(object? sender, BrowserSessionStoppedEventArgs e)
    {
        Guid? masterId;
        lock (_stateLock)
        {
            masterId = _activeConfig?.Master.ProfileId;
        }

        if (masterId.HasValue && masterId.Value == e.ProfileId)
        {
            StopInternal("Master browser exited; window synchronization stopped automatically.");
        }
    }

    private void StopInternal(string reason)
    {
        CancellationTokenSource? ctsToCancel;
        bool wasActive;
        lock (_stateLock)
        {
            wasActive = _activeConfig is not null;
            _activeConfig = null;
            ctsToCancel = _sessionCts;
            _sessionCts = null;
        }

        if (!wasActive)
        {
            return;
        }

        try { ctsToCancel?.Cancel(); } catch { }
        try { _hook.Stop(); } catch { }
        try { ctsToCancel?.Dispose(); } catch { }

        StatusChanged?.Invoke(this, new WindowSyncStatusChangedEventArgs(false, null, 0, reason));
    }

    private static bool ShouldSyncEvent(SyncInputEventType eventType, WindowSyncOptions options) => eventType switch
    {
        SyncInputEventType.MouseMove => options.SyncMouseMove,
        SyncInputEventType.MouseDown or SyncInputEventType.MouseUp => options.SyncClicks,
        SyncInputEventType.MouseWheel => options.SyncScroll,
        SyncInputEventType.KeyDown or SyncInputEventType.KeyUp => options.SyncKeyboard,
        _ => false,
    };
}
