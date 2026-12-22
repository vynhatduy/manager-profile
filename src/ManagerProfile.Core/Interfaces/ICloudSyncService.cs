using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface ICloudSyncService : IAsyncDisposable
{
    Task<CloudSyncSettings> LoadSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveSettingsAsync(CloudSyncSettings settings, CancellationToken cancellationToken = default);

    Task<CloudConnectionTestResult> TestConnectionAsync(CloudSyncSettings settings, CancellationToken cancellationToken = default);

    Task<CloudSyncOperationResult> PushProfileAsync(
        Guid profileId,
        bool forceUnlock = false,
        CancellationToken cancellationToken = default);

    Task<CloudSyncOperationResult> PullProfileAsync(
        Guid profileId,
        bool forceUnlock = false,
        CancellationToken cancellationToken = default);

    Task<CloudSyncOperationResult> ForceUnlockAsync(
        Guid profileId,
        CancellationToken cancellationToken = default);

    Task<ProfileSyncStatus> GetSyncStatusAsync(
        Guid profileId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, ProfileSyncStatus>> GetSyncStatusesAsync(
        IEnumerable<Guid> profileIds,
        CancellationToken cancellationToken = default);

    Task ReleaseOwnedLocksAsync(CancellationToken cancellationToken = default);
}
