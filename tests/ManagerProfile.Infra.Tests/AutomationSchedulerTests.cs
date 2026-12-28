using System.Text.Json;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Automation;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;

namespace ManagerProfile.Infra.Tests;

public sealed class AutomationSchedulerTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-sched-test-{Guid.NewGuid():N}");

    public AutomationSchedulerTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task MigrationV002ToV003_PreservesProfiles_CreatesSchedulerTables_AndCascadesLogs()
    {
        var dbPath = Path.Combine(_tempRoot, "upgrade-v3.db");
        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));

        // Step 1: Migrate only to V002 and seed a profile.
        var migratorV2 = new DatabaseMigrator(connFactory, [new V001InitialSchema(), new V002AddResourceLimits()]);
        await migratorV2.InitializeAsync();
        Assert.Equal(2, await migratorV2.GetCurrentSchemaVersionAsync());

        var profiles = new SqliteProfileRepository(connFactory);
        var existingId = Guid.NewGuid();
        await using (var conn = await connFactory.OpenConnectionAsync())
        {
            await using var insertCmd = conn.CreateCommand();
            insertCmd.CommandText = """
                INSERT INTO Profiles (
                    Id, Name, BrowserEngine, UserDataDir, FingerprintSeed, FingerprintJson,
                    ResourceLimitJson, ExtensionIdsJson, Status, CreatedAt, UpdatedAt
                ) VALUES (
                    $id, 'Legacy V2 Profile', 'Chrome', '/tmp/v2', 'seed-v2', '{}',
                    '{}', '[]', 'Stopped', $now, $now
                );
                """;
            insertCmd.Parameters.AddWithValue("$id", existingId.ToString("D"));
            insertCmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
            await insertCmd.ExecuteNonQueryAsync();
        }

        // Step 2: Upgrade using default migrations (V001..V011).
        var migratorLatest = new DatabaseMigrator(connFactory);
        await migratorLatest.InitializeAsync();
        Assert.Equal(11, await migratorLatest.GetCurrentSchemaVersionAsync());
        Assert.NotNull(await profiles.GetByIdAsync(existingId));

        // Verify CRUD + cascade delete on JobExecutionLogs.
        var jobs = new SqliteScheduledJobRepository(connFactory);
        var created = await jobs.CreateAsync(new ScheduledJob
        {
            Name = "Nightly Agent",
            CronExpression = "0 2 * * *",
            ExecutablePath = "/bin/sh",
            Arguments = "-c \"echo ok\"",
        });
        await jobs.AppendLogAsync(new JobExecutionLog
        {
            JobId = created.Id,
            Status = JobExecutionStatus.Succeeded,
            ExitCode = 0,
            OutputSummary = "ok",
        });
        Assert.Single(await jobs.GetLogsAsync(created.Id));
        Assert.True(await jobs.DeleteAsync(created.Id));
        Assert.Empty(await jobs.GetLogsAsync(created.Id));

        connFactory.ClearPools();
    }

    [Fact]
    public async Task Scheduler_ExecutesRealCommand_InjectsEnvVars_EnforcesTimeout_AndDeduplicatesMinute()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var dbPath = Path.Combine(_tempRoot, "scheduler.db");
        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var groups = new SqliteGroupRepository(connFactory);
        var profiles = new SqliteProfileRepository(connFactory);
        var jobs = new SqliteScheduledJobRepository(connFactory);

        var group = await groups.CreateAsync(new ProfileGroup { Name = "Farm" });
        var p1 = await profiles.CreateAsync(new Profile { Name = "P1", BrowserEngine = BrowserEngineType.Chrome, GroupId = group.Id, UserDataDir = "/tmp/p1" });
        var p2 = await profiles.CreateAsync(new Profile { Name = "P2", BrowserEngine = BrowserEngineType.Edge, GroupId = group.Id, UserDataDir = "/tmp/p2" });

        var echoJob = await jobs.CreateAsync(new ScheduledJob
        {
            Name = "Echo Env",
            CronExpression = "15 10 * * *",
            IsEnabled = true,
            TargetGroupId = group.Id,
            TargetProfileIdsJson = JsonSerializer.Serialize(new[] { p1.Id }),
            ExecutablePath = "/bin/sh",
            Arguments = "-c \"printf '%s|%s|%s\\n' \\\"$MANAGER_PROFILE_API_URL\\\" \\\"$MANAGER_PROFILE_IDS\\\" \\\"$MANAGER_PROFILE_GROUP_ID\\\"\"",
            TimeoutSeconds = 15,
        });

        await using var scheduler = new AutomationSchedulerService(
            jobs,
            profiles,
            () => "http://127.0.0.1:19995");

        // 1. Run Now verifies env vars & output summary persisted.
        var manualLog = await scheduler.RunJobNowAsync(echoJob.Id);
        Assert.True(manualLog.Status == JobExecutionStatus.Succeeded, $"Expected Succeeded, got {manualLog.Status} (exit {manualLog.ExitCode}): {manualLog.ErrorSummary}");
        Assert.Equal(0, manualLog.ExitCode);
        Assert.Contains("http://127.0.0.1:19995|", manualLog.OutputSummary);
        Assert.Contains(p1.Id.ToString("D"), manualLog.OutputSummary);
        Assert.Contains(p2.Id.ToString("D"), manualLog.OutputSummary);
        Assert.Contains(group.Id.ToString("D"), manualLog.OutputSummary);

        // 2. Tick at matching minute fires once, second tick in same minute deduplicates.
        var tcs = new TaskCompletionSource<JobExecutionLog>();
        scheduler.JobCompleted += (_, e) =>
        {
            if (e.Job.Id == echoJob.Id && e.Log.TriggerSource == "Schedule")
            {
                tcs.TrySetResult(e.Log);
            }
        };

        var tickTime = new DateTimeOffset(2026, 12, 22, 10, 15, 0, TimeSpan.Zero);
        await scheduler.TickAsync(tickTime);
        await scheduler.TickAsync(tickTime.AddSeconds(20));

        var scheduledLog = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(JobExecutionStatus.Succeeded, scheduledLog.Status);
        Assert.Equal(2, (await jobs.GetLogsAsync(echoJob.Id)).Count);

        // 3. Timeout kills process tree cleanly.
        var timeoutJob = await jobs.CreateAsync(new ScheduledJob
        {
            Name = "Slow Script",
            CronExpression = "0 0 * * *",
            IsEnabled = false,
            ExecutablePath = "/bin/sh",
            Arguments = "-c \"sleep 30\"",
            TimeoutSeconds = 5,
        });

        var timeoutLog = await scheduler.RunJobNowAsync(timeoutJob.Id);
        Assert.Equal(JobExecutionStatus.TimedOut, timeoutLog.Status);

        connFactory.ClearPools();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
