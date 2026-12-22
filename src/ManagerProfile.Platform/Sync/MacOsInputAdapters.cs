using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Platform.Sync;

/// <summary>
/// macOS CGEventTap adapter scaffold. Requires Accessibility permission and native CGEventTap implementation.
/// </summary>
public sealed class MacOsInputHook : IInputHook
{
    public const string Note = "macOS CGEventTap window synchronization is not yet enabled in this build (requires Accessibility permission).";

    public bool IsSupported => false;
    public bool IsRunning => false;
    public string? UnsupportedReason => Note;

    public event EventHandler<SyncInputEvent>? InputReceived
    {
        add { }
        remove { }
    }

    public WindowSyncResult Start() => new(false, Note);
    public void Stop() { }
    public void Dispose() { }
}

public sealed class MacOsInputDispatcher : IInputDispatcher
{
    public bool IsSupported => false;
    public string? UnsupportedReason => MacOsInputHook.Note;
    public bool IsTargetFocused(WindowTarget target) => false;

    public bool TryGetClientArea(WindowTarget target, out WindowBounds bounds)
    {
        bounds = new WindowBounds(0, 0, 0, 0);
        return false;
    }

    public Task DispatchAsync(
        WindowTarget target,
        SyncInputEvent inputEvent,
        int? slaveClientX,
        int? slaveClientY,
        CancellationToken cancellationToken = default) => Task.CompletedTask;
}
