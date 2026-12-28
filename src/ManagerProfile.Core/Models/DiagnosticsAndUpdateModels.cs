namespace ManagerProfile.Core.Models;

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
