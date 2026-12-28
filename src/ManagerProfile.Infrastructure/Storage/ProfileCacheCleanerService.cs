using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Storage;

namespace ManagerProfile.Infrastructure.Storage;

/// <summary>
/// Safely purges Chromium cache directories and stale lock files defined by <see cref="ProfileArchiveExcludeRules"/>
/// while skipping running profiles and preserving all sensitive user session data.
/// </summary>
public sealed class ProfileCacheCleanerService : IProfileCacheCleanerService
{
    private readonly IProfileRepository _profileRepository;
    private readonly IProfileStorageService _profileStorage;
    private readonly IBrowserLauncher? _browserLauncher;

    public ProfileCacheCleanerService(
        IProfileRepository profileRepository,
        IProfileStorageService profileStorage,
        IBrowserLauncher? browserLauncher = null)
    {
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(profileStorage);

        _profileRepository = profileRepository;
        _profileStorage = profileStorage;
        _browserLauncher = browserLauncher;
    }

    public async Task<CacheCleanResult> CleanProfileAsync(
        Guid profileId,
        CancellationToken cancellationToken = default)
    {
        var profile = await _profileRepository.GetByIdAsync(profileId, cancellationToken).ConfigureAwait(false);
        if (profile is null || profile.DeletedAtUtc.HasValue)
        {
            return new CacheCleanResult(0, 0, 0, 0);
        }

        if (IsProfileRunning(profile))
        {
            return new CacheCleanResult(0, 1, 0, 0);
        }

        var (deletedFiles, freedBytes) = CleanProfileDirectory(profile, cancellationToken);
        return new CacheCleanResult(1, 0, deletedFiles, freedBytes);
    }

    public async Task<CacheCleanResult> CleanProfilesAsync(
        IEnumerable<Guid>? profileIds = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<Profile> targets;
        if (profileIds is null)
        {
            targets = await _profileRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var idSet = profileIds.Where(id => id != Guid.Empty).Distinct().ToHashSet();
            if (idSet.Count == 0)
            {
                return new CacheCleanResult(0, 0, 0, 0);
            }

            var list = new List<Profile>(idSet.Count);
            foreach (var id in idSet)
            {
                var profile = await _profileRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
                if (profile is not null && !profile.DeletedAtUtc.HasValue)
                {
                    list.Add(profile);
                }
            }

            targets = list;
        }

        var cleanedProfiles = 0;
        var skippedRunning = 0;
        var totalDeletedFiles = 0;
        var totalFreedBytes = 0L;

        foreach (var profile in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsProfileRunning(profile))
            {
                skippedRunning++;
                continue;
            }

            var (deletedFiles, freedBytes) = CleanProfileDirectory(profile, cancellationToken);
            cleanedProfiles++;
            totalDeletedFiles += deletedFiles;
            totalFreedBytes += freedBytes;
        }

        return new CacheCleanResult(cleanedProfiles, skippedRunning, totalDeletedFiles, totalFreedBytes);
    }

    private bool IsProfileRunning(Profile profile) =>
        profile.Status == ProfileStatus.Running ||
        _browserLauncher?.GetSession(profile.Id) is not null;

    private (int DeletedFiles, long FreedBytes) CleanProfileDirectory(
        Profile profile,
        CancellationToken cancellationToken)
    {
        var rootDir = ResolveUserDataDirectory(profile);
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
        {
            return (0, 0);
        }

        var fullRoot = Path.GetFullPath(rootDir);
        var state = new CleanAccumulator();
        WalkDirectory(fullRoot, fullRoot, insideExcludedDir: false, state, cancellationToken);
        return (state.DeletedFiles, state.FreedBytes);
    }

    private string? ResolveUserDataDirectory(Profile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.UserDataDir) && Directory.Exists(profile.UserDataDir))
        {
            return profile.UserDataDir;
        }

        try
        {
            var fallback = _profileStorage.GetUserDataDirectory(profile.Id, profile.BrowserEngine);
            return Directory.Exists(fallback) ? fallback : null;
        }
        catch
        {
            return null;
        }
    }

    private static void WalkDirectory(
        string fullRoot,
        string currentDir,
        bool insideExcludedDir,
        CleanAccumulator state,
        CancellationToken cancellationToken)
    {
        IEnumerable<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(currentDir).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var entryPath in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fullEntry = Path.GetFullPath(entryPath);
            if (!CorePathSafety.IsPathInsideDirectory(fullEntry, fullRoot))
            {
                continue;
            }

            var relativePath = Path.GetRelativePath(fullRoot, fullEntry);
            var fileName = Path.GetFileName(fullEntry);

            // Detect symlinks/reparse points BEFORE querying attributes or file size so dangling lock symlinks are handled safely.
            bool isSymlink;
            try
            {
                var info = new FileInfo(fullEntry);
                isSymlink = info.LinkTarget is not null;
            }
            catch
            {
                continue;
            }

            if (isSymlink)
            {
                var isManifest = string.Equals(fileName, ProfileArchiveExcludeRules.ManifestEntryName, StringComparison.OrdinalIgnoreCase);
                if (!isManifest && (insideExcludedDir || ProfileArchiveExcludeRules.IsExcludedFile(relativePath)))
                {
                    TryDeleteFileOrSymlink(fullEntry, knownSize: 0, state);
                }

                continue;
            }

            FileAttributes attrs;
            try
            {
                attrs = File.GetAttributes(fullEntry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if ((attrs & FileAttributes.Directory) != 0)
            {
                var isExcluded = insideExcludedDir || ProfileArchiveExcludeRules.IsExcludedDirectory(relativePath);
                WalkDirectory(fullRoot, fullEntry, isExcluded, state, cancellationToken);

                if (isExcluded)
                {
                    TryDeleteEmptyDirectory(fullEntry);
                }
            }
            else
            {
                var isManifest = string.Equals(fileName, ProfileArchiveExcludeRules.ManifestEntryName, StringComparison.OrdinalIgnoreCase);
                if (isManifest)
                {
                    continue;
                }

                if (insideExcludedDir || ProfileArchiveExcludeRules.IsExcludedFile(relativePath))
                {
                    long fileSize = 0;
                    try
                    {
                        fileSize = new FileInfo(fullEntry).Length;
                    }
                    catch
                    {
                        // Leave size at 0 if metadata lookup fails concurrently.
                    }

                    TryDeleteFileOrSymlink(fullEntry, fileSize, state);
                }
            }
        }
    }

    private static void TryDeleteFileOrSymlink(string fullPath, long knownSize, CleanAccumulator state)
    {
        try
        {
            File.Delete(fullPath);
            state.DeletedFiles++;
            state.FreedBytes += Math.Max(0L, knownSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Skip locked or protected file gracefully without aborting the batch.
        }
    }

    private static void TryDeleteEmptyDirectory(string fullDir)
    {
        try
        {
            if (Directory.Exists(fullDir) && !Directory.EnumerateFileSystemEntries(fullDir).Any())
            {
                Directory.Delete(fullDir, recursive: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leave directory in place if a locked file remains.
        }
    }

    private sealed class CleanAccumulator
    {
        public int DeletedFiles { get; set; }
        public long FreedBytes { get; set; }
    }
}
