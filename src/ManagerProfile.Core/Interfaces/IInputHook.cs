using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IInputHook : IDisposable
{
    bool IsSupported { get; }
    bool IsRunning { get; }
    string? UnsupportedReason { get; }
    event EventHandler<SyncInputEvent>? InputReceived;
    WindowSyncResult Start();
    void Stop();
}
