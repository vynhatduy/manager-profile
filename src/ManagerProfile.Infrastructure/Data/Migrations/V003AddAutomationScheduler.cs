using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Migrations;

public sealed class V003AddAutomationScheduler : IDatabaseMigration
{
    public int Version => 3;
    public string Name => "AddAutomationScheduler";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS ScheduledJobs (
                Id TEXT PRIMARY KEY NOT NULL,
                Name TEXT NOT NULL,
                CronExpression TEXT NOT NULL,
                IsEnabled INTEGER NOT NULL DEFAULT 1,
                TargetGroupId TEXT NULL,
                TargetProfileIdsJson TEXT NOT NULL DEFAULT '[]',
                ExecutablePath TEXT NOT NULL,
                Arguments TEXT NOT NULL DEFAULT '',
                WorkingDirectory TEXT NULL,
                TimeoutSeconds INTEGER NOT NULL DEFAULT 300,
                LastRunAtUtc TEXT NULL,
                LastStatus TEXT NULL,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                FOREIGN KEY (TargetGroupId) REFERENCES Groups(Id) ON DELETE SET NULL
            );

            CREATE TABLE IF NOT EXISTS JobExecutionLogs (
                Id TEXT PRIMARY KEY NOT NULL,
                JobId TEXT NOT NULL,
                StartedAtUtc TEXT NOT NULL,
                FinishedAtUtc TEXT NULL,
                ExitCode INTEGER NULL,
                Status TEXT NOT NULL,
                OutputSummary TEXT NOT NULL DEFAULT '',
                ErrorSummary TEXT NOT NULL DEFAULT '',
                TriggerSource TEXT NOT NULL DEFAULT 'Schedule',
                FOREIGN KEY (JobId) REFERENCES ScheduledJobs(Id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS IX_JobExecutionLogs_JobId_StartedAt
                ON JobExecutionLogs (JobId, StartedAtUtc DESC);

            UPDATE AppSettings SET Value = '3', UpdatedAt = $now WHERE Key = 'app.schema_version';
            """;
        command.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
