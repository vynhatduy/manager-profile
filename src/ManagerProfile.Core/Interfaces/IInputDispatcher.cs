using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IInputDispatcher
{
    bool IsSupported { get; }
    string? UnsupportedReason { get; }
    bool IsTargetFocused(WindowTarget target);
    bool TryGetClientArea(WindowTarget target, out WindowBounds bounds);
    Task DispatchAsync(
        WindowTarget target,
        SyncInputEvent inputEvent,
        int? slaveClientX,
        int? slaveClientY,
        CancellationToken cancellationToken = default);
}
