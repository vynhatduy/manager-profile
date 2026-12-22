using ManagerProfile.Core.Automation;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Repositories;

public sealed class SqliteScheduledJobRepository : IScheduledJobRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteScheduledJobRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task<ScheduledJob> CreateAsync(ScheduledJob job, CancellationToken cancellationToken = default)
    {
        ValidateJob(job);
        if (job.Id == Guid.Empty)
        {
            job.Id = Guid.NewGuid();
        }

        var now = DateTimeOffset.UtcNow;
        job.CreatedAt = now;
        job.UpdatedAt = now;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO ScheduledJobs (
                Id, Name, CronExpression, IsEnabled, TargetGroupId, TargetProfileIdsJson,
                ExecutablePath, Arguments, WorkingDirectory, TimeoutSeconds,
                LastRunAtUtc, LastStatus, CreatedAt, UpdatedAt
            )
            VALUES (
                $id, $name, $cron, $enabled, $groupId, $profileIds,
                $exe, $args, $workdir, $timeout,
                $lastRun, $lastStatus, $created, $updated
            );
            """;
        BindJobParameters(command, job);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return job;
    }

    public async Task<ScheduledJob?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Name, CronExpression, IsEnabled, TargetGroupId, TargetProfileIdsJson,
                   ExecutablePath, Arguments, WorkingDirectory, TimeoutSeconds,
                   LastRunAtUtc, LastStatus, CreatedAt, UpdatedAt
            FROM ScheduledJobs
            WHERE Id = $id;
            """;
        command.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadJob(reader) : null;
    }

    public async Task<IReadOnlyList<ScheduledJob>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<ScheduledJob>();
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Name, CronExpression, IsEnabled, TargetGroupId, TargetProfileIdsJson,
                   ExecutablePath, Arguments, WorkingDirectory, TimeoutSeconds,
                   LastRunAtUtc, LastStatus, CreatedAt, UpdatedAt
            FROM ScheduledJobs
            ORDER BY Name COLLATE NOCASE, CreatedAt;
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadJob(reader));
        }

        return list;
    }

    public async Task<bool> UpdateAsync(ScheduledJob job, CancellationToken cancellationToken = default)
    {
        ValidateJob(job);
        job.UpdatedAt = DateTimeOffset.UtcNow;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE ScheduledJobs
            SET Name = $name,
                CronExpression = $cron,
                IsEnabled = $enabled,
                TargetGroupId = $groupId,
                TargetProfileIdsJson = $profileIds,
                ExecutablePath = $exe,
                Arguments = $args,
                WorkingDirectory = $workdir,
                TimeoutSeconds = $timeout,
                LastRunAtUtc = $lastRun,
                LastStatus = $lastStatus,
                UpdatedAt = $updated
            WHERE Id = $id;
            """;
        BindJobParameters(command, job);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM ScheduledJobs WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<JobExecutionLog> AppendLogAsync(JobExecutionLog log, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (log.Id == Guid.Empty)
        {
            log.Id = Guid.NewGuid();
        }

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO JobExecutionLogs (
                Id, JobId, StartedAtUtc, FinishedAtUtc, ExitCode, Status,
                OutputSummary, ErrorSummary, TriggerSource
            )
            VALUES (
                $id, $jobId, $started, $finished, $exitCode, $status,
                $output, $error, $trigger
            );
            """;
        command.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(log.Id));
        command.Parameters.AddWithValue("$jobId", SqliteValueHelper.ToGuidString(log.JobId));
        command.Parameters.AddWithValue("$started", SqliteValueHelper.ToIsoUtc(log.StartedAtUtc));
        command.Parameters.AddWithValue("$finished", SqliteValueHelper.ToNullableIsoUtcParam(log.FinishedAtUtc));
        command.Parameters.AddWithValue("$exitCode", SqliteValueHelper.ToNullableIntParam(log.ExitCode));
        command.Parameters.AddWithValue("$status", log.Status.ToString());
        command.Parameters.AddWithValue("$output", log.OutputSummary ?? string.Empty);
        command.Parameters.AddWithValue("$error", log.ErrorSummary ?? string.Empty);
        command.Parameters.AddWithValue("$trigger", string.IsNullOrWhiteSpace(log.TriggerSource) ? "Schedule" : log.TriggerSource);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return log;
    }

    public async Task<IReadOnlyList<JobExecutionLog>> GetLogsAsync(Guid jobId, int limit = 50, CancellationToken cancellationToken = default)
    {
        var list = new List<JobExecutionLog>();
        var safeLimit = Math.Clamp(limit, 1, 500);

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, JobId, StartedAtUtc, FinishedAtUtc, ExitCode, Status,
                   OutputSummary, ErrorSummary, TriggerSource
            FROM JobExecutionLogs
            WHERE JobId = $jobId
            ORDER BY StartedAtUtc DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$jobId", SqliteValueHelper.ToGuidString(jobId));
        command.Parameters.AddWithValue("$limit", safeLimit);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new JobExecutionLog
            {
                Id = SqliteValueHelper.ParseGuid(reader.GetString(0)),
                JobId = SqliteValueHelper.ParseGuid(reader.GetString(1)),
                StartedAtUtc = SqliteValueHelper.ParseIsoUtc(reader.GetString(2)),
                FinishedAtUtc = SqliteValueHelper.GetNullableIsoUtc(reader, 3),
                ExitCode = SqliteValueHelper.GetNullableInt(reader, 4),
                Status = SqliteValueHelper.ParseEnum<JobExecutionStatus>(reader.GetString(5), "Status"),
                OutputSummary = reader.GetString(6),
                ErrorSummary = reader.GetString(7),
                TriggerSource = reader.GetString(8),
            });
        }

        return list;
    }

    private static void BindJobParameters(SqliteCommand command, ScheduledJob job)
    {
        command.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(job.Id));
        command.Parameters.AddWithValue("$name", job.Name.Trim());
        command.Parameters.AddWithValue("$cron", job.CronExpression.Trim());
        command.Parameters.AddWithValue("$enabled", job.IsEnabled ? 1 : 0);
        command.Parameters.AddWithValue("$groupId", SqliteValueHelper.ToNullableGuidParam(job.TargetGroupId));
        command.Parameters.AddWithValue("$profileIds", string.IsNullOrWhiteSpace(job.TargetProfileIdsJson) ? "[]" : job.TargetProfileIdsJson);
        command.Parameters.AddWithValue("$exe", job.ExecutablePath.Trim());
        command.Parameters.AddWithValue("$args", job.Arguments ?? string.Empty);
        command.Parameters.AddWithValue("$workdir", SqliteValueHelper.ToNullableParam(string.IsNullOrWhiteSpace(job.WorkingDirectory) ? null : job.WorkingDirectory.Trim()));
        command.Parameters.AddWithValue("$timeout", Math.Clamp(job.TimeoutSeconds, ScheduledJob.MinTimeoutSeconds, ScheduledJob.MaxTimeoutSeconds));
        command.Parameters.AddWithValue("$lastRun", SqliteValueHelper.ToNullableIsoUtcParam(job.LastRunAtUtc));
        command.Parameters.AddWithValue("$lastStatus", SqliteValueHelper.ToNullableParam(job.LastStatus));
        command.Parameters.AddWithValue("$created", SqliteValueHelper.ToIsoUtc(job.CreatedAt));
        command.Parameters.AddWithValue("$updated", SqliteValueHelper.ToIsoUtc(job.UpdatedAt));
    }

    private static ScheduledJob ReadJob(SqliteDataReader reader) => new()
    {
        Id = SqliteValueHelper.ParseGuid(reader.GetString(0)),
        Name = reader.GetString(1),
        CronExpression = reader.GetString(2),
        IsEnabled = reader.GetInt32(3) != 0,
        TargetGroupId = SqliteValueHelper.GetNullableGuid(reader, 4),
        TargetProfileIdsJson = reader.GetString(5),
        ExecutablePath = reader.GetString(6),
        Arguments = reader.GetString(7),
        WorkingDirectory = SqliteValueHelper.GetNullableString(reader, 8),
        TimeoutSeconds = reader.GetInt32(9),
        LastRunAtUtc = SqliteValueHelper.GetNullableIsoUtc(reader, 10),
        LastStatus = SqliteValueHelper.GetNullableString(reader, 11),
        CreatedAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(12)),
        UpdatedAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(13)),
    };

    private static void ValidateJob(ScheduledJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (string.IsNullOrWhiteSpace(job.Name))
        {
            throw new ArgumentException("Job name cannot be empty.", nameof(job));
        }

        if (!CronExpression.TryParse(job.CronExpression, out _, out var cronError))
        {
            throw new ArgumentException(cronError, nameof(job));
        }

        if (string.IsNullOrWhiteSpace(job.ExecutablePath))
        {
            throw new ArgumentException("Executable path cannot be empty.", nameof(job));
        }

        if (job.TimeoutSeconds is < ScheduledJob.MinTimeoutSeconds or > ScheduledJob.MaxTimeoutSeconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(job),
                job.TimeoutSeconds,
                $"TimeoutSeconds must be between {ScheduledJob.MinTimeoutSeconds} and {ScheduledJob.MaxTimeoutSeconds}.");
        }
    }
}
