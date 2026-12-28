namespace ManagerProfile.Core.Models;

public static class WindowSyncConstants
{
    /// <summary>Magic tag ("MPSY") stamped on synthetic events injected by Window Synchronizer to prevent echo loops.</summary>
    public const uint SyncExtraInfoTag = 0x4D505359u;
}

public enum SyncInputEventType
{
    MouseMove = 0,
    MouseDown = 1,
    MouseUp = 2,
    MouseWheel = 3,
    KeyDown = 4,
    KeyUp = 5,
}

public enum SyncMouseButton
{
    None = 0,
    Left = 1,
    Right = 2,
    Middle = 3,
}

public sealed record SyncInputEvent(
    SyncInputEventType EventType,
    int ScreenX = 0,
    int ScreenY = 0,
    SyncMouseButton Button = SyncMouseButton.None,
    int WheelDelta = 0,
    uint VirtualKeyCode = 0,
    uint ScanCode = 0,
    bool IsExtendedKey = false,
    bool IsSynthetic = false);

public sealed class WindowSyncOptions
{
    public bool SyncClicks { get; init; } = true;
    public bool SyncMouseMove { get; init; }
    public bool SyncScroll { get; init; } = true;
    public bool SyncKeyboard { get; init; } = true;
    public int JitterMinMs { get; init; }
    public int JitterMaxMs { get; init; }
}

public sealed record WindowSyncSessionConfig(
    WindowTarget Master,
    IReadOnlyList<WindowTarget> Slaves,
    WindowSyncOptions Options);

public sealed record WindowSyncResult(bool Success, string? Message = null);

public sealed class WindowSyncStatusChangedEventArgs(
    bool isActive,
    Guid? masterProfileId,
    int slaveCount,
    string? message = null) : EventArgs
{
    public bool IsActive { get; } = isActive;
    public Guid? MasterProfileId { get; } = masterProfileId;
    public int SlaveCount { get; } = slaveCount;
    public string? Message { get; } = message;
}
