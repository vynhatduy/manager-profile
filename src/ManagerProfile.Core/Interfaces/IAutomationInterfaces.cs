using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IScheduledJobRepository
{
    Task<ScheduledJob> CreateAsync(ScheduledJob job, CancellationToken cancellationToken = default);
    Task<ScheduledJob?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ScheduledJob>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(ScheduledJob job, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task<JobExecutionLog> AppendLogAsync(JobExecutionLog log, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<JobExecutionLog>> GetLogsAsync(Guid jobId, int limit = 50, CancellationToken cancellationToken = default);
}

public interface IAutomationSchedulerService : IAsyncDisposable
{
    event EventHandler<JobCompletedEventArgs>? JobCompleted;

    bool IsRunning { get; }
    void Start();
    Task StopAsync(CancellationToken cancellationToken = default);
    Task<JobExecutionLog> RunJobNowAsync(Guid jobId, CancellationToken cancellationToken = default);
    Task TickAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default);
}

public interface IRemoteNodeRepository
{
    Task<IReadOnlyList<RemoteNode>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<RemoteNode?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<RemoteNode> UpsertAsync(RemoteNode node, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}

public interface IRemoteNodeClient
{
    Task<RemoteNodeHealthResult> CheckHealthAsync(RemoteNode node, CancellationToken cancellationToken = default);
    Task<(bool Success, string Message, IReadOnlyList<RemoteProfileSummary> Profiles, int StatusCode)> ListProfilesAsync(
        RemoteNode node,
        CancellationToken cancellationToken = default);
    Task<RemoteActionResult> StartProfileAsync(
        RemoteNode node,
        Guid profileId,
        bool headless = true,
        CancellationToken cancellationToken = default);
    Task<RemoteActionResult> StopProfileAsync(
        RemoteNode node,
        Guid profileId,
        CancellationToken cancellationToken = default);
}
