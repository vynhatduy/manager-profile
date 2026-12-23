using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IProcessManager : IAsyncDisposable
{
    event EventHandler<ManagedProcessExitedEventArgs>? ProcessExited;

    IReadOnlyList<ManagedProcessSnapshot> ActiveProcesses { get; }

    IManagedProcessHandle Start(
        Guid profileId,
        string executablePath,
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        ProcessLaunchOptions? launchOptions = null);

    bool IsRunning(Guid profileId);

    ManagedProcessSnapshot? GetSnapshot(Guid profileId);

    IReadOnlyList<ManagedProcessSnapshot> GetAllSnapshots();

    Task<bool> StopAsync(
        Guid profileId,
        TimeSpan? gracefulTimeout = null,
        CancellationToken cancellationToken = default);

    Task StopAllAsync(
        TimeSpan? gracefulTimeout = null,
        CancellationToken cancellationToken = default);

    Task<int> TrimWorkingSetAsync(
        int pid,
        CancellationToken cancellationToken = default) => Task.FromResult(0);
}
