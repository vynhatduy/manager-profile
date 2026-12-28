namespace ManagerProfile.Core.Models;

public static class UpdateSettings
{
    public const string AutoCheckEnabledSettingKey = "update.auto_check_enabled";
    public const string FeedUrlSettingKey = "update.feed_url";
    public const string SkippedVersionSettingKey = "update.skipped_version";
    public const string LastCheckedUtcSettingKey = "update.last_checked_utc";
    public const string IncludePrereleaseSettingKey = "update.include_prerelease";
    public const string AutoApplyAfterDownloadSettingKey = "update.auto_apply_after_download";

    public const string DefaultAutoCheckEnabled = "true";
    public const string DefaultIncludePrerelease = "false";
    public const string DefaultAutoApplyAfterDownload = "true";
    public const string DefaultGitHubRepo = "vynhatduy/manager-profile";
    public const string DefaultFeedUrl = "https://api.github.com/repos/vynhatduy/manager-profile/releases/latest";

    // Legacy Wave 3 setting keys read only as fallback when new update.* keys are absent.
    public const string LegacyAutoCheckEnabledSettingKey = "updates.auto_check_enabled";
    public const string LegacyGitHubRepoSettingKey = "updates.github_repo";
}

public enum AppUpdatePackageKind
{
    LinuxAppImage = 0,
    LinuxTarGz = 1,
    WindowsSetupExe = 2,
    WindowsPortableZip = 3,
}

public enum AppUpdateDownloadStage
{
    Downloading = 0,
    VerifyingChecksum = 1,
    Ready = 2,
    Cancelled = 3,
    Failed = 4,
}

public sealed record AppUpdateInfo(
    string CurrentVersion,
    string LatestVersion,
    string TagName,
    string ReleaseName,
    string ReleaseNotes,
    string ReleasePageUrl,
    DateTimeOffset? PublishedAtUtc,
    string? AssetName,
    string? DownloadUrl,
    long AssetSizeBytes,
    string? ExpectedSha256,
    AppUpdatePackageKind? PackageKind,
    bool IsUpdateAvailable);

public sealed record AppUpdateCheckResult(
    bool Succeeded,
    AppUpdateInfo? UpdateInfo,
    bool IsSkipped,
    string? ErrorMessage,
    DateTimeOffset CheckedAtUtc);

public sealed record AppUpdateDownloadProgress(
    long BytesDownloaded,
    long TotalBytes,
    double Percentage,
    double BytesPerSecond,
    AppUpdateDownloadStage Stage);

public sealed record AppUpdateDownloadResult(
    bool Succeeded,
    bool WasCancelled,
    string? DownloadedFilePath,
    string? VerifiedSha256,
    string? ErrorMessage);

public sealed record AppUpdateApplyResult(
    bool Succeeded,
    bool RequiresAppShutdown,
    string ActionSummary,
    string? ErrorMessage);
