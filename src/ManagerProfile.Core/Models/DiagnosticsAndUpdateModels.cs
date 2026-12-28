namespace ManagerProfile.Core.Models;

public static class UpdateSettings
{
    public const string AutoCheckEnabledSettingKey = "updates.auto_check_enabled";
    public const string GitHubRepoSettingKey = "updates.github_repo";
    public const string DefaultGitHubRepo = "vynhatduy/manager-profile";
}

public static class StaleLockFileRules
{
    public static readonly IReadOnlySet<string> LockFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "SingletonLock",
        "SingletonSocket",
        "SingletonCookie",
        "lockfile",
    };

    public static bool IsLockFileName(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName) && LockFileNames.Contains(fileName.Trim());
}

public sealed record StaleLockFileEntry(
    Guid ProfileId,
    string ProfileName,
    string FilePath,
    long SizeBytes);

public sealed record StaleLockScanResult(
    int ScannedProfilesCount,
    int SkippedRunningCount,
    IReadOnlyList<StaleLockFileEntry> LockFiles);

public sealed record StaleLockCleanResult(
    int DeletedCount,
    int SkippedRunningCount,
    int FailedCount);

public sealed record EnvironmentDiagnosticsReport(
    string AppVersion,
    string OsDescription,
    string Architecture,
    string ApiStatus,
    string ProfilesRootDirectory,
    long? ProfilesDiskFreeBytes,
    string CoresDirectory,
    int TotalProfilesCount,
    int RunningProfilesCount,
    string CrashLogPath,
    long CrashLogSizeBytes,
    string RecentLogsText);

public sealed record ReleaseAssetInfo(
    string Name,
    string DownloadUrl,
    long SizeBytes);

public sealed record AppUpdateCheckResult(
    bool Success,
    bool IsUpdateAvailable,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    string? ReleaseNotes,
    ReleaseAssetInfo? MatchingAsset,
    ReleaseAssetInfo? ChecksumsAsset,
    string? ErrorMessage,
    DateTimeOffset CheckedAtUtc);
