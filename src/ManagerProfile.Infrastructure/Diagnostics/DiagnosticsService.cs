using System.Runtime.InteropServices;
using System.Text;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Diagnostics;

/// <summary>
/// Diagnostics center service: inspects <c>CrashLogger</c> logs, safely detects/cleans stale
/// Chromium lock files on stopped profiles, and builds environment summary reports.
/// </summary>
public sealed class DiagnosticsService : IDiagnosticsService
{
    private readonly IProfileRepository _profileRepository;
    private readonly IProfileStorageService _profileStorage;
    private readonly IBrowserLauncher? _browserLauncher;

    public DiagnosticsService(
        IProfileRepository profileRepository,
        IProfileStorageService profileStorage,
        IBrowserLauncher? browserLauncher = null,
        string? crashLogPath = null)
    {
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(profileStorage);

        _profileRepository = profileRepository;
        _profileStorage = profileStorage;
        _browserLauncher = browserLauncher;
        CrashLogPath = string.IsNullOrWhiteSpace(crashLogPath) ? GetDefaultCrashLogPath() : Path.GetFullPath(crashLogPath);
    }

    public string CrashLogPath { get; }

    public static string GetDefaultCrashLogPath()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = AppContext.BaseDirectory;
        }

        return Path.Combine(baseDir, "ManagerProfile", "crash.log");
    }

    public async Task<StaleLockScanResult> ScanStaleLocksAsync(CancellationToken cancellationToken = default)
    {
        var profiles = await _profileRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var entries = new List<StaleLockFileEntry>();
        var scanned = 0;
        var skippedRunning = 0;

        foreach (var profile in profiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsProfileRunning(profile))
            {
                skippedRunning++;
                continue;
            }

            scanned++;
            var rootDir = ResolveUserDataDirectory(profile);
            if (string.IsNullOrWhiteSpace(rootDir))
            {
                continue;
            }

            foreach (var lockPath in EnumerateCandidateLockFiles(rootDir))
            {
                var size = GetSafeFileSize(lockPath);
                entries.Add(new StaleLockFileEntry(profile.Id, profile.Name, lockPath, size));
            }
        }

        return new StaleLockScanResult(scanned, skippedRunning, entries);
    }

    public async Task<StaleLockCleanResult> CleanStaleLocksAsync(CancellationToken cancellationToken = default)
    {
        var scan = await ScanStaleLocksAsync(cancellationToken).ConfigureAwait(false);
        var deleted = 0;
        var failed = 0;

        foreach (var entry in scan.LockFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Delete(entry.FilePath);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
            }
        }

        return new StaleLockCleanResult(deleted, scan.SkippedRunningCount, failed);
    }

    public async Task<string> ReadRecentLogsAsync(int maxLines = 200, CancellationToken cancellationToken = default)
    {
        var limit = Math.Clamp(maxLines, 1, 2000);
        var logFiles = DiscoverLogFiles();
        if (logFiles.Count == 0)
        {
            return string.Empty;
        }

        var collected = new List<string>();
        foreach (var file in logFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var normalizedText = text.TrimEnd('\r', '\n');
                if (string.IsNullOrEmpty(normalizedText))
                {
                    continue;
                }

                var lines = normalizedText.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
                var start = Math.Max(0, lines.Length - limit);
                for (var i = start; i < lines.Length; i++)
                {
                    collected.Add(lines[i]);
                }

                if (collected.Count >= limit)
                {
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                collected.Add($"[Không đọc được '{Path.GetFileName(file)}': {ex.Message}]");
            }
        }

        if (collected.Count > limit)
        {
            collected = collected.GetRange(collected.Count - limit, limit);
        }

        return string.Join(Environment.NewLine, collected).TrimEnd();
    }

    public Task<int> ClearOldLogsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var deleted = 0;

        foreach (var file in DiscoverLogFiles())
        {
            try
            {
                File.Delete(file);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return Task.FromResult(deleted);
    }

    public async Task<EnvironmentDiagnosticsReport> BuildReportAsync(
        string appVersion,
        string apiStatus,
        string coresDirectory,
        int maxLogLines = 150,
        CancellationToken cancellationToken = default)
    {
        var profiles = await _profileRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var runningCount = profiles.Count(IsProfileRunning);
        var profilesRoot = _profileStorage.ProfilesRootDirectory;
        var freeBytes = TryGetAvailableDiskBytes(profilesRoot);
        var logSize = File.Exists(CrashLogPath) ? GetSafeFileSize(CrashLogPath) : 0L;
        var recentLogs = await ReadRecentLogsAsync(maxLogLines, cancellationToken).ConfigureAwait(false);

        return new EnvironmentDiagnosticsReport(
            AppVersion: string.IsNullOrWhiteSpace(appVersion) ? "1.0.0" : appVersion.Trim(),
            OsDescription: RuntimeInformation.OSDescription,
            Architecture: RuntimeInformation.ProcessArchitecture.ToString(),
            ApiStatus: string.IsNullOrWhiteSpace(apiStatus) ? "Không rõ" : apiStatus,
            ProfilesRootDirectory: profilesRoot,
            ProfilesDiskFreeBytes: freeBytes,
            CoresDirectory: coresDirectory ?? string.Empty,
            TotalProfilesCount: profiles.Count,
            RunningProfilesCount: runningCount,
            CrashLogPath: CrashLogPath,
            CrashLogSizeBytes: logSize,
            RecentLogsText: recentLogs);
    }

    private bool IsProfileRunning(Profile profile) =>
        profile.Status == ProfileStatus.Running ||
        _browserLauncher?.GetSession(profile.Id) is not null;

    private string? ResolveUserDataDirectory(Profile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.UserDataDir) && Directory.Exists(profile.UserDataDir))
        {
            return Path.GetFullPath(profile.UserDataDir);
        }

        try
        {
            var fallback = _profileStorage.GetUserDataDirectory(profile.Id, profile.BrowserEngine);
            return Directory.Exists(fallback) ? Path.GetFullPath(fallback) : null;
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> EnumerateCandidateLockFiles(string fullRoot)
    {
        string[] candidateDirs = [fullRoot, Path.Combine(fullRoot, "Default")];
        foreach (var dir in candidateDirs)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                var fullPath = Path.GetFullPath(entry);
                if (!CorePathSafety.IsPathInsideDirectory(fullPath, fullRoot))
                {
                    continue;
                }

                var fileName = Path.GetFileName(fullPath);
                if (StaleLockFileRules.IsLockFileName(fileName))
                {
                    yield return fullPath;
                }
            }
        }
    }

    private List<string> DiscoverLogFiles()
    {
        var files = new List<string>();
        var dir = Path.GetDirectoryName(CrashLogPath);
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            try
            {
                files.AddRange(Directory.EnumerateFiles(dir, "*.log")
                    .OrderByDescending(File.GetLastWriteTimeUtc));
            }
            catch
            {
            }
        }
        else if (File.Exists(CrashLogPath))
        {
            files.Add(CrashLogPath);
        }

        return files;
    }

    private static long GetSafeFileSize(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null)
            {
                return 0L;
            }

            return info.Exists ? info.Length : 0L;
        }
        catch
        {
            return 0L;
        }
    }

    private static long? TryGetAvailableDiskBytes(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(root))
            {
                return null;
            }

            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch
        {
            return null;
        }
    }
}
