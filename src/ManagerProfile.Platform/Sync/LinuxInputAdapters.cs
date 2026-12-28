using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Windows;

namespace ManagerProfile.Platform.Sync;

/// <summary>
/// Compatibility wrappers delegating to <see cref="LinuxX11InputHook"/> and <see cref="LinuxX11InputDispatcher"/>.
/// </summary>
public sealed class LinuxInputHook : IInputHook
{
    private readonly LinuxX11InputHook _inner;

    public LinuxInputHook(SyntheticEventTracker? echoTracker = null, Func<string, string?>? getEnv = null)
    {
        _inner = new LinuxX11InputHook(echoTracker, getEnv);
        _inner.InputReceived += OnInnerInputReceived;
    }

    public bool IsSupported => _inner.IsSupported;
    public bool IsRunning => _inner.IsRunning;
    public string? UnsupportedReason => _inner.UnsupportedReason;

    public event EventHandler<SyncInputEvent>? InputReceived;

    public WindowSyncResult Start() => _inner.Start();
    public void Stop() => _inner.Stop();

    public void Dispose()
    {
        _inner.InputReceived -= OnInnerInputReceived;
        _inner.Dispose();
    }

    internal static string BuildReason(Func<string, string?>? getEnv = null) =>
        LinuxX11Native.CheckEnvironment(getEnv)
        ?? "Sẵn sàng đồng bộ cửa sổ trên phiên Linux X11.";

    private void OnInnerInputReceived(object? sender, SyncInputEvent e) => InputReceived?.Invoke(this, e);
}

public sealed class LinuxInputDispatcher : IInputDispatcher, IDisposable
{
    private readonly LinuxX11InputDispatcher _inner;

    public LinuxInputDispatcher(SyntheticEventTracker? echoTracker = null, Func<string, string?>? getEnv = null)
    {
        _inner = new LinuxX11InputDispatcher(echoTracker, getEnv);
    }

    public bool IsSupported => _inner.IsSupported;
    public string? UnsupportedReason => _inner.UnsupportedReason;
    public bool IsTargetFocused(WindowTarget target) => _inner.IsTargetFocused(target);
    public bool TryGetClientArea(WindowTarget target, out WindowBounds bounds) => _inner.TryGetClientArea(target, out bounds);

    public Task DispatchAsync(
        WindowTarget target,
        SyncInputEvent inputEvent,
        int? slaveClientX,
        int? slaveClientY,
        CancellationToken cancellationToken = default) =>
        _inner.DispatchAsync(target, inputEvent, slaveClientX, slaveClientY, cancellationToken);

    public void Dispose() => _inner.Dispose();
}
