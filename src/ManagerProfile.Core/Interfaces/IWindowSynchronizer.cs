using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IWindowSynchronizer : IAsyncDisposable
{
    bool IsActive { get; }
    Guid? MasterProfileId { get; }
    int SlaveCount { get; }
    bool IsPlatformSupported { get; }
    string? PlatformNote { get; }
    event EventHandler<WindowSyncStatusChangedEventArgs>? StatusChanged;
    Task<WindowSyncResult> StartAsync(WindowSyncSessionConfig config, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}
