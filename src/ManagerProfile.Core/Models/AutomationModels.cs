using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Models;

public enum JobExecutionStatus
{
    Running = 0,
    Succeeded = 1,
    Failed = 2,
    TimedOut = 3,
    Cancelled = 4,
    Skipped = 5,
}

public sealed class ScheduledJob
{
    public const int DefaultTimeoutSeconds = 300;
    public const int MinTimeoutSeconds = 5;
    public const int MaxTimeoutSeconds = 86400;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string CronExpression { get; set; } = "0 * * * *";
    public bool IsEnabled { get; set; } = true;
    public Guid? TargetGroupId { get; set; }
    public string TargetProfileIdsJson { get; set; } = "[]";
    public string ExecutablePath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string? WorkingDirectory { get; set; }
    public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;
    public DateTimeOffset? LastRunAtUtc { get; set; }
    public string? LastStatus { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class JobExecutionLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid JobId { get; set; }
    public DateTimeOffset StartedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAtUtc { get; set; }
    public int? ExitCode { get; set; }
    public JobExecutionStatus Status { get; set; } = JobExecutionStatus.Running;
    public string OutputSummary { get; set; } = string.Empty;
    public string ErrorSummary { get; set; } = string.Empty;
    public string TriggerSource { get; set; } = "Schedule";
}

public sealed class RemoteNode
{
    public const string SettingsKey = "remote_nodes.list";

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public bool IsEnabled { get; set; } = true;
    public string? LastHealthStatus { get; set; }
    public DateTimeOffset? LastCheckedAtUtc { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record RemoteNodeHealthResult(
    bool Success,
    string Message,
    string? Version = null,
    int ActiveSessions = 0,
    long LatencyMs = 0,
    int StatusCode = 0);

public sealed record RemoteProfileSummary(
    Guid Id,
    string Name,
    BrowserEngineType BrowserEngine,
    ProfileStatus Status);

public sealed record RemoteActionResult(
    bool Success,
    string Message,
    int StatusCode = 0,
    int? Pid = null,
    int? RemoteDebuggingPort = null,
    string? WsEndpoint = null);

public sealed class JobCompletedEventArgs(ScheduledJob job, JobExecutionLog log) : EventArgs
{
    public ScheduledJob Job { get; } = job;
    public JobExecutionLog Log { get; } = log;
}
