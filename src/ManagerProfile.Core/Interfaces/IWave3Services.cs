using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IBatchAutomationRunner
{
    event EventHandler<BatchProfileProgress>? ProfileStatusChanged;
    event EventHandler<BatchLogEntry>? LogLineReceived;

    bool IsRunning { get; }

    IReadOnlyList<BatchLogEntry> GetBufferedLogs();
    void ClearLogs();

    Task<BatchAutomationSummary> RunAsync(
        BatchAutomationRequest request,
        CancellationToken cancellationToken = default);

    Task CancelAllAsync();
}

public interface IDiagnosticsService
{
    string CrashLogPath { get; }

    Task<StaleLockScanResult> ScanStaleLocksAsync(CancellationToken cancellationToken = default);
    Task<StaleLockCleanResult> CleanStaleLocksAsync(CancellationToken cancellationToken = default);
    Task<string> ReadRecentLogsAsync(int maxLines = 200, CancellationToken cancellationToken = default);
    Task<int> ClearOldLogsAsync(CancellationToken cancellationToken = default);

    Task<EnvironmentDiagnosticsReport> BuildReportAsync(
        string appVersion,
        string apiStatus,
        string coresDirectory,
        int maxLogLines = 150,
        CancellationToken cancellationToken = default);
}

public interface IAppUpdateService
{
    string CurrentVersion { get; }

    Task<AppUpdateCheckResult> CheckForUpdatesAsync(
        string? githubRepoOverride = null,
        CancellationToken cancellationToken = default);
}
