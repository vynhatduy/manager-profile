using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IBrowserLauncher : IAsyncDisposable
{
    event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped;

    IReadOnlyList<IBrowserLaunchSession> ActiveSessions { get; }
    IBrowserLaunchSession? GetSession(Guid profileId);
    ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId);
    IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots();
    Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken cancellationToken = default);
    Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task StopAllAsync(CancellationToken cancellationToken = default);
    Task<bool> PurgeMemoryAsync(Guid profileId, CancellationToken cancellationToken = default) => Task.FromResult(false);
}
