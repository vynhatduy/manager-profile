using System.Diagnostics;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Automation;

/// <summary>
/// Concurrent multi-profile script runner orchestrated via <see cref="SemaphoreSlim"/>.
/// Optionally launches and cleanly stops each profile browser around the script,
/// streams stdout/stderr into a bounded ring buffer, and guarantees child process cleanup.
/// </summary>
public sealed class BatchAutomationRunner : IBatchAutomationRunner
{
    private readonly IProfileRepository _profileRepository;
    private readonly IBrowserLauncher? _browserLauncher;
    private readonly IBrowserCoreRepository? _coreRepository;
    private readonly IProxyRepository? _proxyRepository;
    private readonly IBrowserDependencyService? _dependencyService;
    private readonly Func<string?>? _apiUrlProvider;
    private readonly Func<string?>? _apiKeyProvider;

    private readonly object _logLock = new();
    private readonly Queue<BatchLogEntry> _logBuffer = new();
    private readonly object _runLock = new();
    private CancellationTokenSource? _activeRunCts;
    private int _isRunning;
    private int _maxLogLines = BatchAutomationRequest.DefaultMaxLogLines;

    public BatchAutomationRunner(
        IProfileRepository profileRepository,
        IBrowserLauncher? browserLauncher = null,
        IBrowserCoreRepository? coreRepository = null,
        IProxyRepository? proxyRepository = null,
        IBrowserDependencyService? dependencyService = null,
        Func<string?>? apiUrlProvider = null,
        Func<string?>? apiKeyProvider = null)
    {
        ArgumentNullException.ThrowIfNull(profileRepository);
        _profileRepository = profileRepository;
        _browserLauncher = browserLauncher;
        _coreRepository = coreRepository;
        _proxyRepository = proxyRepository;
        _dependencyService = dependencyService;
        _apiUrlProvider = apiUrlProvider;
        _apiKeyProvider = apiKeyProvider;
    }

    public event EventHandler<BatchProfileProgress>? ProfileStatusChanged;
    public event EventHandler<BatchLogEntry>? LogLineReceived;

    public bool IsRunning => Volatile.Read(ref _isRunning) != 0;

    public IReadOnlyList<BatchLogEntry> GetBufferedLogs()
    {
        lock (_logLock)
        {
            return _logBuffer.ToArray();
        }
    }

    public void ClearLogs()
    {
        lock (_logLock)
        {
            _logBuffer.Clear();
        }
    }

    public Task CancelAllAsync()
    {
        CancellationTokenSource? cts;
        lock (_runLock)
        {
            cts = _activeRunCts;
        }

        try { cts?.Cancel(); } catch { }
        return Task.CompletedTask;
    }

    public async Task<BatchAutomationSummary> RunAsync(
        BatchAutomationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ExecutablePath))
        {
            throw new ArgumentException("Vui lòng nhập tệp thực thi / trình thông dịch.", nameof(request));
        }

        var distinctIds = request.ProfileIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        if (distinctIds.Length == 0)
        {
            throw new ArgumentException("Vui lòng chọn ít nhất một hồ sơ để chạy.", nameof(request));
        }

        if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
        {
            throw new InvalidOperationException("Trình chạy Automation hàng loạt đang hoạt động.");
        }

        var totalStopwatch = Stopwatch.StartNew();
        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_runLock)
        {
            _activeRunCts = runCts;
            _maxLogLines = Math.Clamp(request.MaxLogLines, 100, 10000);
        }

        var maxConcurrency = Math.Clamp(
            request.MaxConcurrency,
            BatchAutomationRequest.MinConcurrency,
            BatchAutomationRequest.MaxAllowedConcurrency);
        var timeoutSeconds = Math.Clamp(
            request.TimeoutPerProfileSeconds,
            BatchAutomationRequest.MinTimeoutSeconds,
            BatchAutomationRequest.MaxTimeoutSeconds);
        var apiUrl = !string.IsNullOrWhiteSpace(request.ApiUrl) ? request.ApiUrl : (_apiUrlProvider?.Invoke() ?? string.Empty);
        var apiKey = request.ApiKey ?? _apiKeyProvider?.Invoke() ?? string.Empty;

        var results = new BatchProfileProgress[distinctIds.Length];
        using var semaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);

        try
        {
            var tasks = new Task[distinctIds.Length];
            for (var i = 0; i < distinctIds.Length; i++)
            {
                var idx = i;
                var profileId = distinctIds[i];
                tasks[i] = RunSingleProfileAsync(
                    idx,
                    profileId,
                    request,
                    timeoutSeconds,
                    apiUrl,
                    apiKey,
                    semaphore,
                    results,
                    runCts.Token);
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        finally
        {
            totalStopwatch.Stop();
            lock (_runLock)
            {
                _activeRunCts = null;
            }

            Interlocked.Exchange(ref _isRunning, 0);
        }

        var finalList = results.Where(r => r is not null).ToArray();
        return new BatchAutomationSummary(
            TotalCount: finalList.Length,
            SucceededCount: finalList.Count(r => r.Status == BatchProfileRunStatus.Succeeded),
            FailedCount: finalList.Count(r => r.Status == BatchProfileRunStatus.Failed),
            TimedOutCount: finalList.Count(r => r.Status == BatchProfileRunStatus.TimedOut),
            CancelledCount: finalList.Count(r => r.Status == BatchProfileRunStatus.Cancelled),
            TotalDuration: totalStopwatch.Elapsed,
            Profiles: finalList);
    }

    private async Task RunSingleProfileAsync(
        int resultIndex,
        Guid profileId,
        BatchAutomationRequest request,
        int timeoutSeconds,
        string apiUrl,
        string apiKey,
        SemaphoreSlim semaphore,
        BatchProfileProgress[] results,
        CancellationToken runToken)
    {
        var profileName = profileId.ToString("N")[..8];
        var sw = Stopwatch.StartNew();

        void EmitStatus(BatchProfileRunStatus status, int? exitCode = null, string? error = null)
        {
            var progress = new BatchProfileProgress(
                profileId,
                profileName,
                status,
                exitCode,
                sw.Elapsed,
                error,
                DateTimeOffset.UtcNow);
            results[resultIndex] = progress;
            ProfileStatusChanged?.Invoke(this, progress);
        }

        EmitStatus(BatchProfileRunStatus.Queued);

        var acquired = false;
        var startedBrowserByRunner = false;
        Process? process = null;

        try
        {
            await semaphore.WaitAsync(runToken).ConfigureAwait(false);
            acquired = true;
            sw.Restart();

            var profile = await _profileRepository.GetByIdAsync(profileId, runToken).ConfigureAwait(false);
            if (profile is null || profile.DeletedAtUtc.HasValue)
            {
                EmitStatus(BatchProfileRunStatus.Failed, error: "Hồ sơ không tồn tại hoặc đã nằm trong Thùng rác.");
                return;
            }

            profileName = profile.Name;
            int? debugPort = null;
            string? wsEndpoint = null;

            if (request.AutoStartAndStopProfile && _browserLauncher is not null)
            {
                var existing = _browserLauncher.GetSession(profile.Id);
                if (existing is not null)
                {
                    debugPort = existing.RemoteDebuggingPort;
                    wsEndpoint = existing.WebSocketDebuggerUrl;
                }
                else
                {
                    EmitStatus(BatchProfileRunStatus.StartingBrowser);
                    var session = await StartProfileBrowserAsync(profile, request.Headless, runToken).ConfigureAwait(false);
                    startedBrowserByRunner = true;
                    debugPort = session.RemoteDebuggingPort;
                    wsEndpoint = session.WebSocketDebuggerUrl;
                }
            }
            else if (_browserLauncher?.GetSession(profile.Id) is { } runningSession)
            {
                debugPort = runningSession.RemoteDebuggingPort;
                wsEndpoint = runningSession.WebSocketDebuggerUrl;
            }

            EmitStatus(BatchProfileRunStatus.RunningScript);

            var startInfo = new ProcessStartInfo
            {
                FileName = request.ExecutablePath.Trim(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            if (!string.IsNullOrWhiteSpace(request.WorkingDirectory))
            {
                startInfo.WorkingDirectory = request.WorkingDirectory.Trim();
            }

            foreach (var arg in BatchArgumentsTemplateHelper.ExpandAndTokenize(
                         request.ArgumentsTemplate,
                         profile.Id,
                         profile.Name,
                         debugPort,
                         wsEndpoint,
                         apiUrl))
            {
                startInfo.ArgumentList.Add(arg);
            }

            startInfo.Environment["MP_PROFILE_ID"] = profile.Id.ToString("D");
            startInfo.Environment["MP_PROFILE_NAME"] = profile.Name;
            startInfo.Environment["MP_API_URL"] = apiUrl;
            startInfo.Environment["MP_API_KEY"] = apiKey;
            startInfo.Environment["MP_DEBUG_PORT"] = debugPort?.ToString() ?? string.Empty;
            startInfo.Environment["MP_WS_ENDPOINT"] = wsEndpoint ?? string.Empty;

            process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Không thể khởi tạo tiến trình '{request.ExecutablePath}'.");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(runToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            var stdoutTask = PumpStreamAsync(process.StandardOutput, profile.Id, profile.Name, isError: false, CancellationToken.None);
            var stderrTask = PumpStreamAsync(process.StandardError, profile.Id, profile.Name, isError: true, CancellationToken.None);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKillProcessTree(process);
                await WaitDrainAsync(stdoutTask, stderrTask).ConfigureAwait(false);

                if (runToken.IsCancellationRequested)
                {
                    AppendLog(profile.Id, profile.Name, isError: true, "Đã hủy tiến trình do người dùng dừng.");
                    EmitStatus(BatchProfileRunStatus.Cancelled, error: "Đã hủy.");
                }
                else
                {
                    AppendLog(profile.Id, profile.Name, isError: true, $"Quá thời gian chờ ({timeoutSeconds}s); đã dừng tiến trình.");
                    EmitStatus(BatchProfileRunStatus.TimedOut, error: $"Quá thời gian chờ ({timeoutSeconds}s).");
                }

                return;
            }

            await WaitDrainAsync(stdoutTask, stderrTask).ConfigureAwait(false);

            var exitCode = process.ExitCode;
            if (exitCode == 0)
            {
                EmitStatus(BatchProfileRunStatus.Succeeded, exitCode: 0);
            }
            else
            {
                EmitStatus(BatchProfileRunStatus.Failed, exitCode: exitCode, error: $"Tiến trình thoát với mã {exitCode}.");
            }
        }
        catch (OperationCanceledException) when (runToken.IsCancellationRequested)
        {
            EmitStatus(BatchProfileRunStatus.Cancelled, error: "Đã hủy.");
        }
        catch (Exception ex)
        {
            AppendLog(profileId, profileName, isError: true, ex.Message);
            EmitStatus(BatchProfileRunStatus.Failed, error: ex.Message);
        }
        finally
        {
            if (process is not null)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        TryKillProcessTree(process);
                    }
                }
                catch
                {
                }

                process.Dispose();
            }

            if (startedBrowserByRunner && _browserLauncher is not null)
            {
                try
                {
                    await _browserLauncher.StopAsync(profileId, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort browser shutdown so cookies flush cleanly.
                }
            }

            if (acquired)
            {
                semaphore.Release();
            }
        }
    }

    private async Task<IBrowserLaunchSession> StartProfileBrowserAsync(
        Profile profile,
        bool headless,
        CancellationToken cancellationToken)
    {
        BrowserCore? core = null;
        if (_dependencyService is not null)
        {
            var dep = await _dependencyService.EnsureReadyAsync(profile, progress: null, cancellationToken).ConfigureAwait(false);
            if (!dep.Success || dep.Core is null)
            {
                throw new InvalidOperationException(dep.Message);
            }

            core = dep.Core;
        }
        else if (_coreRepository is not null)
        {
            if (profile.BrowserCoreId.HasValue)
            {
                var specific = await _coreRepository.GetByIdAsync(profile.BrowserCoreId.Value, cancellationToken).ConfigureAwait(false);
                if (specific is not null && specific.EngineType == profile.BrowserEngine)
                {
                    core = specific;
                }
            }

            core ??= await _coreRepository.GetDefaultAsync(profile.BrowserEngine, cancellationToken).ConfigureAwait(false);
            if (core is null)
            {
                var candidates = await _coreRepository.GetByEngineAsync(profile.BrowserEngine, cancellationToken).ConfigureAwait(false);
                core = candidates.FirstOrDefault(c => c.IsInstalled);
            }
        }

        if (core is null)
        {
            throw new InvalidOperationException($"Chưa cấu hình lõi trình duyệt cho '{profile.BrowserEngine}'.");
        }

        ProxyServer? proxy = null;
        if (profile.ProxyId.HasValue && _proxyRepository is not null)
        {
            proxy = await _proxyRepository.GetByIdAsync(profile.ProxyId.Value, cancellationToken).ConfigureAwait(false);
        }

        return await _browserLauncher!.LaunchAsync(new BrowserLaunchRequest
        {
            Profile = profile,
            BrowserCore = core,
            Proxy = proxy,
            Headless = headless,
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task PumpStreamAsync(
        StreamReader reader,
        Guid profileId,
        string profileName,
        bool isError,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                AppendLog(profileId, profileName, isError, line);
            }
        }
        catch
        {
            // Stream closed on process termination.
        }
    }

    private void AppendLog(Guid profileId, string profileName, bool isError, string line)
    {
        var entry = new BatchLogEntry(DateTimeOffset.UtcNow, profileId, profileName, isError, line);
        lock (_logLock)
        {
            _logBuffer.Enqueue(entry);
            while (_logBuffer.Count > _maxLogLines)
            {
                _logBuffer.Dequeue();
            }
        }

        LogLineReceived?.Invoke(this, entry);
    }

    private static async Task WaitDrainAsync(Task stdoutTask, Task stderrTask)
    {
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static void TryKillProcessTree(Process process)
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
        }
    }
}
