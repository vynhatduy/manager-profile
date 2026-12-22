namespace ManagerProfile.Core.Models;

public sealed record ManagedProcessSnapshot(
    Guid ProfileId,
    int ProcessId,
    int? ProcessGroupId,
    bool IsAlive,
    long MemoryBytes,
    int ProcessCount,
    DateTimeOffset StartedAt,
    DateTimeOffset? ExitedAt = null,
    int? ExitCode = null,
    long MaxMemoryBytes = 0,
    bool IsOverMemoryLimit = false);

public sealed class ManagedProcessExitedEventArgs : EventArgs
{
    public ManagedProcessExitedEventArgs(
        Guid profileId,
        int processId,
        int? exitCode,
        DateTimeOffset exitedAt,
        bool wasRequestedStop)
    {
        ProfileId = profileId;
        ProcessId = processId;
        ExitCode = exitCode;
        ExitedAt = exitedAt;
        WasRequestedStop = wasRequestedStop;
    }

    public Guid ProfileId { get; }
    public int ProcessId { get; }
    public int? ExitCode { get; }
    public DateTimeOffset ExitedAt { get; }
    public bool WasRequestedStop { get; }
}

public sealed class BrowserSessionStoppedEventArgs : EventArgs
{
    public BrowserSessionStoppedEventArgs(
        Guid profileId,
        int processId,
        int? exitCode,
        DateTimeOffset stoppedAt,
        bool wasRequestedStop)
    {
        ProfileId = profileId;
        ProcessId = processId;
        ExitCode = exitCode;
        StoppedAt = stoppedAt;
        WasRequestedStop = wasRequestedStop;
    }

    public Guid ProfileId { get; }
    public int ProcessId { get; }
    public int? ExitCode { get; }
    public DateTimeOffset StoppedAt { get; }
    public bool WasRequestedStop { get; }
}

public interface IManagedProcessHandle : IBrowserProcessHandle
{
    Guid ProfileId { get; }
    int? ProcessGroupId { get; }
    DateTimeOffset StartedAt { get; }
    DateTimeOffset? ExitedAt { get; }
    int? ExitCode { get; }
    bool WasStopRequested { get; }
    event EventHandler<ManagedProcessExitedEventArgs>? Exited;
}
