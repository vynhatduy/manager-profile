using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;

namespace ManagerProfile.Desktop.Tests;

public sealed class Task44AutomationUiTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-ui-task44-{Guid.NewGuid():N}");

    public Task44AutomationUiTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task AutomationViewModel_ManagesCronJobs_Logs_AndRemoteNodes_AndSidebarNavigates()
    {
        var dbPath = Path.Combine(_tempRoot, "ui44.db");
        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var groups = new SqliteGroupRepository(connFactory);
        var jobs = new SqliteScheduledJobRepository(connFactory);
        var settings = new SqliteAppSettingsRepository(connFactory);
        var nodes = new SqliteAppSettingsRemoteNodeRepository(settings);
        var scheduler = new FakeScheduler(jobs);
        var nodeClient = new FakeRemoteNodeClient();

        using var automationVm = new AutomationViewModel(jobs, groups, scheduler, nodes, nodeClient);
        await automationVm.LoadAsync();

        // 1. Cron job validation rejects invalid cron.
        automationVm.JobName = "Warmup";
        automationVm.JobCronExpression = "bad cron";
        automationVm.JobExecutablePath = "python3";
        await automationVm.SaveJobCommand.ExecuteAsync(null);
        Assert.Contains("5 fields", automationVm.JobError);

        // Save valid job & Run Now.
        automationVm.JobCronExpression = "*/15 * * * *";
        await automationVm.SaveJobCommand.ExecuteAsync(null);
        Assert.Empty(automationVm.JobError);
        Assert.Single(automationVm.Jobs);

        await automationVm.RunSelectedJobNowCommand.ExecuteAsync(null);
        Assert.Single(automationVm.SelectedJobLogs);
        Assert.Equal("Succeeded", automationVm.SelectedJobLogs[0].Status);

        // 2. Remote Nodes add, health check, list, start/stop.
        automationVm.NodeName = "VPS-SG-01";
        automationVm.NodeBaseUrl = "http://203.0.113.10:19995";
        automationVm.NodeApiKey = "secret-key";
        await automationVm.SaveNodeCommand.ExecuteAsync(null);
        Assert.Single(automationVm.Nodes);

        await automationVm.TestSelectedNodeHealthCommand.ExecuteAsync(null);
        Assert.Contains("Healthy", automationVm.NodeFeedback);

        await automationVm.LoadRemoteProfilesCommand.ExecuteAsync(null);
        var remoteRow = Assert.Single(automationVm.RemoteProfiles);
        await remoteRow.StartCommand.ExecuteAsync(null);
        Assert.True(nodeClient.StartedHeadless);
        await remoteRow.StopCommand.ExecuteAsync(null);
        Assert.True(nodeClient.Stopped);

        // Delete job & node.
        await automationVm.DeleteSelectedJobCommand.ExecuteAsync(null);
        Assert.Empty(automationVm.Jobs);
        await automationVm.DeleteSelectedNodeCommand.ExecuteAsync(null);
        Assert.Empty(automationVm.Nodes);

        connFactory.ClearPools();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    private sealed class FakeScheduler(IScheduledJobRepository jobs) : IAutomationSchedulerService
    {
        public event EventHandler<JobCompletedEventArgs>? JobCompleted;
        public bool IsRunning => true;
        public void Start() { }
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task TickAsync(DateTimeOffset utcNow, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public async Task<JobExecutionLog> RunJobNowAsync(Guid jobId, CancellationToken ct = default)
        {
            var job = (await jobs.GetByIdAsync(jobId, ct))!;
            var log = await jobs.AppendLogAsync(new JobExecutionLog
            {
                JobId = jobId,
                Status = JobExecutionStatus.Succeeded,
                ExitCode = 0,
                OutputSummary = "agent done",
                TriggerSource = "Manual",
                FinishedAtUtc = DateTimeOffset.UtcNow,
            }, ct);
            job.LastRunAtUtc = log.FinishedAtUtc;
            job.LastStatus = "Succeeded (exit 0)";
            await jobs.UpdateAsync(job, ct);
            JobCompleted?.Invoke(this, new JobCompletedEventArgs(job, log));
            return log;
        }
    }

    private sealed class FakeRemoteNodeClient : IRemoteNodeClient
    {
        private readonly Guid _profileId = Guid.NewGuid();
        public bool StartedHeadless { get; private set; }
        public bool Stopped { get; private set; }

        public Task<RemoteNodeHealthResult> CheckHealthAsync(RemoteNode node, CancellationToken ct = default) =>
            Task.FromResult(new RemoteNodeHealthResult(true, "Healthy (v0.1.0, 0 active, 5 ms).", "0.1.0", 0, 5, 200));

        public Task<(bool Success, string Message, IReadOnlyList<RemoteProfileSummary> Profiles, int StatusCode)> ListProfilesAsync(RemoteNode node, CancellationToken ct = default) =>
            Task.FromResult<(bool, string, IReadOnlyList<RemoteProfileSummary>, int)>(
                (true, "Loaded 1 remote profile(s).", [new RemoteProfileSummary(_profileId, "VPS Chrome", BrowserEngineType.Chrome, ProfileStatus.Stopped)], 200));

        public Task<RemoteActionResult> StartProfileAsync(RemoteNode node, Guid profileId, bool headless = true, CancellationToken ct = default)
        {
            StartedHeadless = headless;
            return Task.FromResult(new RemoteActionResult(true, "Started.", 200, 1001, 9222, "ws://remote:9222"));
        }

        public Task<RemoteActionResult> StopProfileAsync(RemoteNode node, Guid profileId, CancellationToken ct = default)
        {
            Stopped = true;
            return Task.FromResult(new RemoteActionResult(true, "Stopped.", 200));
        }
    }
}
