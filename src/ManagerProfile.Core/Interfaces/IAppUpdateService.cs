using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IAppUpdateService
{
    string GetCurrentVersion();

    Task<AppUpdateCheckResult> CheckForUpdateAsync(
        bool ignoreSkippedVersion = false,
        CancellationToken ct = default);

    Task<AppUpdateDownloadResult> DownloadUpdateAsync(
        AppUpdateInfo updateInfo,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        CancellationToken ct = default);

    Task<AppUpdateApplyResult> PrepareAndLaunchUpdateAsync(
        AppUpdateInfo updateInfo,
        string downloadedFilePath,
        CancellationToken ct = default);

    Task SkipVersionAsync(
        string version,
        CancellationToken ct = default);
}
