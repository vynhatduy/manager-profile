using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ManagerProfile.Core.Automation;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Automation;

public sealed class AutomationSchedulerService : IAutomationSchedulerService
{
    private const int MaxCapturedChars = 8192;

    private readonly IScheduledJobRepository _jobRepository;
    private readonly IProfileRepository _profileRepository;
    private readonly Func<string?> _apiUrlProvider;
    private readonly TimeSpan _pollInterval;
    private readonly Func<DateTimeOffset> _utcNow;

    private readonly ConcurrentDictionary<Guid, string> _lastTriggeredMinute = new();
    private readonly ConcurrentDictionary<Guid, byte> _runningJobs = new();
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private int _disposed;

    public AutomationSchedulerService(
        IScheduledJobRepository jobRepository,
        IProfileRepository profileRepository,
        Func<string?> apiUrlProvider,
        TimeSpan? pollInterval = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(jobRepository);
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(apiUrlProvider);

        _jobRepository = jobRepository;
        _profileRepository = profileRepository;
        _apiUrlProvider = apiUrlProvider;
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(15);
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public event EventHandler<JobCompletedEventArgs>? JobCompleted;

    public bool IsRunning => _loopTask is not null && !_loopTask.IsCompleted;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (IsRunning)
        {
            return;
        }

        _loopCts = new CancellationTokenSource();
        var token = _loopCts.Token;
        _loopTask = Task.Run(() => RunLoopAsync(token), token);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        var cts = _loopCts;
        var task = _loopTask;
        _loopCts = null;
        _loopTask = null;

        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
            if (task is not null)
            {
                await task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }
        finally
        {
            cts.Dispose();
        }
    }

    public async Task<JobExecutionLog> RunJobNowAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var job = await _jobRepository.GetByIdAsync(jobId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Scheduled job '{jobId}' does not exist.");

        return await ExecuteJobAsync(job, "Manual", cancellationToken).ConfigureAwait(false);
    }

    public async Task TickAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default)
    {
        var utc = utcNow.ToUniversalTime();
        var minuteKey = utc.ToString("yyyyMMddHHmm");
        var jobs = await _jobRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);

        foreach (var job in jobs)
        {
            if (!job.IsEnabled)
            {
                continue;
            }

            if (!CronExpression.TryParse(job.CronExpression, out var cron, out _) || cron is null)
            {
                continue;
            }

            if (!cron.Matches(utc))
            {
                continue;
            }

            if (_lastTriggeredMinute.TryGetValue(job.Id, out var lastKey) &&
                string.Equals(lastKey, minuteKey, StringComparison.Ordinal))
            {
                continue;
            }

            _lastTriggeredMinute[job.Id] = minuteKey;
            _ = Task.Run(async () =>
            {
                try
                {
                    await ExecuteJobAsync(job, "Schedule", cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // Individual job errors are logged inside ExecuteJobAsync.
                }
            }, cancellationToken);
        }
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_pollInterval);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await TickAsync(_utcNow(), cancellationToken).ConfigureAwait(false);
                if (!await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on stop.
        }
    }

    private async Task<JobExecutionLog> ExecuteJobAsync(
        ScheduledJob job,
        string triggerSource,
        CancellationToken cancellationToken)
    {
        var startedAt = _utcNow();
        if (!_runningJobs.TryAdd(job.Id, 0))
        {
            var skipped = new JobExecutionLog
            {
                JobId = job.Id,
                StartedAtUtc = startedAt,
                FinishedAtUtc = _utcNow(),
                Status = JobExecutionStatus.Skipped,
                ErrorSummary = "Previous execution is still running.",
                TriggerSource = triggerSource,
            };
            await _jobRepository.AppendLogAsync(skipped, cancellationToken).ConfigureAwait(false);
            JobCompleted?.Invoke(this, new JobCompletedEventArgs(job, skipped));
            return skipped;
        }

        var log = new JobExecutionLog
        {
            JobId = job.Id,
            StartedAtUtc = startedAt,
            Status = JobExecutionStatus.Running,
            TriggerSource = triggerSource,
        };

        try
        {
            var targetProfileIds = await ResolveTargetProfileIdsAsync(job, cancellationToken).ConfigureAwait(false);
            var apiUrl = _apiUrlProvider() ?? string.Empty;

            var startInfo = new ProcessStartInfo
            {
                FileName = job.ExecutablePath.Trim(),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            if (!string.IsNullOrWhiteSpace(job.WorkingDirectory) && Directory.Exists(job.WorkingDirectory.Trim()))
            {
                startInfo.WorkingDirectory = job.WorkingDirectory.Trim();
            }

            foreach (var arg in SplitArguments(job.Arguments))
            {
                startInfo.ArgumentList.Add(arg);
            }

            startInfo.Environment["MANAGER_PROFILE_API_URL"] = apiUrl;
            startInfo.Environment["MANAGER_PROFILE_IDS"] = string.Join(',', targetProfileIds);
            startInfo.Environment["MANAGER_PROFILE_GROUP_ID"] = job.TargetGroupId?.ToString("D") ?? string.Empty;

            using var process = new Process { StartInfo = startInfo };
            var stdout = new BoundedStringBuilder(MaxCapturedChars);
            var stderr = new BoundedStringBuilder(MaxCapturedChars);

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null) stdout.AppendLine(e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null) stderr.AppendLine(e.Data);
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var timeout = TimeSpan.FromSeconds(Math.Clamp(job.TimeoutSeconds, ScheduledJob.MinTimeoutSeconds, ScheduledJob.MaxTimeoutSeconds));
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                // Ensure async output/error buffers drain cleanly.
                process.WaitForExit();

                log.ExitCode = process.ExitCode;
                log.Status = process.ExitCode == 0 ? JobExecutionStatus.Succeeded : JobExecutionStatus.Failed;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryKillTree(process);
                log.Status = JobExecutionStatus.TimedOut;
                stderr.AppendLine($"[ManagerProfile] Job exceeded timeout of {(int)timeout.TotalSeconds}s and was terminated.");
            }
            catch (OperationCanceledException)
            {
                TryKillTree(process);
                log.Status = JobExecutionStatus.Cancelled;
                stderr.AppendLine("[ManagerProfile] Job was cancelled.");
            }

            log.OutputSummary = stdout.ToString().Trim();
            log.ErrorSummary = stderr.ToString().Trim();
        }
        catch (Exception ex)
        {
            log.Status = JobExecutionStatus.Failed;
            log.ErrorSummary = Truncate(ex.Message, MaxCapturedChars);
        }
        finally
        {
            log.FinishedAtUtc = _utcNow();
            _runningJobs.TryRemove(job.Id, out _);

            job.LastRunAtUtc = log.FinishedAtUtc;
            job.LastStatus = log.ExitCode.HasValue ? $"{log.Status} (exit {log.ExitCode.Value})" : log.Status.ToString();

            try { await _jobRepository.AppendLogAsync(log, CancellationToken.None).ConfigureAwait(false); } catch { }
            try { await _jobRepository.UpdateAsync(job, CancellationToken.None).ConfigureAwait(false); } catch { }

            JobCompleted?.Invoke(this, new JobCompletedEventArgs(job, log));
        }

        return log;
    }

    private async Task<IReadOnlyList<string>> ResolveTargetProfileIdsAsync(ScheduledJob job, CancellationToken cancellationToken)
    {
        var ids = new HashSet<Guid>();

        if (!string.IsNullOrWhiteSpace(job.TargetProfileIdsJson))
        {
            try
            {
                var explicitIds = JsonSerializer.Deserialize<List<Guid>>(job.TargetProfileIdsJson);
                if (explicitIds is not null)
                {
                    foreach (var id in explicitIds.Where(x => x != Guid.Empty))
                    {
                        ids.Add(id);
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed optional list.
            }
        }

        if (job.TargetGroupId.HasValue && job.TargetGroupId.Value != Guid.Empty)
        {
            var groupProfiles = await _profileRepository.GetByGroupAsync(job.TargetGroupId.Value, cancellationToken)
                .ConfigureAwait(false);
            foreach (var p in groupProfiles)
            {
                ids.Add(p.Id);
            }
        }

        return ids.Select(id => id.ToString("D")).OrderBy(s => s, StringComparer.Ordinal).ToArray();
    }

    internal static IReadOnlyList<string> SplitArguments(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var args = new List<string>();
        var current = new StringBuilder();
        var inSingle = false;
        var inDouble = false;

        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (ch == '\\' && inDouble && i + 1 < raw.Length && (raw[i + 1] == '"' || raw[i + 1] == '\\'))
            {
                current.Append(raw[++i]);
                continue;
            }

            if (ch == '\'' && !inDouble)
            {
                inSingle = !inSingle;
                continue;
            }

            if (ch == '"' && !inSingle)
            {
                inDouble = !inDouble;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inSingle && !inDouble)
            {
                if (current.Length > 0)
                {
                    args.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
        {
            args.Add(current.ToString());
        }

        return args;
    }

    private static void TryKillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort termination.
        }
    }

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..maxLength] + "...";

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private sealed class BoundedStringBuilder(int maxChars)
    {
        private readonly object _sync = new();
        private readonly StringBuilder _sb = new();
        private bool _truncated;

        public void AppendLine(string line)
        {
            lock (_sync)
            {
                if (_truncated)
                {
                    return;
                }

                if (_sb.Length + line.Length + 1 > maxChars)
                {
                    var remaining = Math.Max(0, maxChars - _sb.Length);
                    if (remaining > 0)
                    {
                        _sb.Append(line.AsSpan(0, Math.Min(line.Length, remaining)));
                    }

                    _sb.Append("...[truncated]");
                    _truncated = true;
                    return;
                }

                _sb.AppendLine(line);
            }
        }

        public override string ToString()
        {
            lock (_sync)
            {
                return _sb.ToString();
            }
        }
    }
}
