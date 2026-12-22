using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Platform.Sync;

/// <summary>
/// Linux X11/Wayland input hook scaffold. Full low-level input synchronization is prioritized on Windows first.
/// </summary>
public sealed class LinuxInputHook : IInputHook
{
    public bool IsSupported => false;
    public bool IsRunning => false;
    public string? UnsupportedReason => BuildReason();

    public event EventHandler<SyncInputEvent>? InputReceived
    {
        add { }
        remove { }
    }

    public WindowSyncResult Start() => new(false, BuildReason());
    public void Stop() { }
    public void Dispose() { }

    internal static string BuildReason(Func<string, string?>? getEnv = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var sessionType = env("XDG_SESSION_TYPE");
        var waylandDisplay = env("WAYLAND_DISPLAY");
        if (string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(waylandDisplay))
        {
            return "Linux Wayland does not allow global input injection for window sync; full native sync is supported on Windows.";
        }

        return "Linux X11 input sync adapter is a scaffold in this build; full native sync is supported on Windows.";
    }
}

public sealed class LinuxInputDispatcher : IInputDispatcher
{
    public bool IsSupported => false;
    public string? UnsupportedReason => LinuxInputHook.BuildReason();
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
