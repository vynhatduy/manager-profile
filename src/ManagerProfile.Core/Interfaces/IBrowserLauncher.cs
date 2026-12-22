using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IBrowserLauncher : IAsyncDisposable
{
    IReadOnlyList<IBrowserLaunchSession> ActiveSessions { get; }
    IBrowserLaunchSession? GetSession(Guid profileId);
    Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken cancellationToken = default);
    Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default);
}
