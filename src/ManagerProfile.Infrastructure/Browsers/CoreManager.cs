using System.Security.Cryptography;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Platform.Browsers;

namespace ManagerProfile.Infrastructure.Browsers;

public sealed class CoreManager : ICoreManager
{
    private static readonly string[] DefaultExecutableCandidates =
    [
        "chrome",
        "chromium",
        "brave",
        "brave-browser",
        "opt/microsoft/msedge/msedge",
        "opt/microsoft/msedge/microsoft-edge",
        "opt/coccoc/browser/coccoc-browser",
        "opt/coccoc/browser/coccoc",
        "chrome-wrapper",
        "chrome.exe",
        "Chromium.app/Contents/MacOS/Chromium",
        "Google Chrome.app/Contents/MacOS/Google Chrome",
    ];

    private readonly CoreManagerOptions _options;
    private readonly IBrowserCoreRepository _coreRepository;
    private readonly HttpClient _httpClient;
    private readonly IFileSystemProbe _fileSystemProbe;
    private readonly CoreArchiveExtractor _archiveExtractor;
    private readonly IReadOnlyList<string>? _legacyDownloadsDirectories;

    public CoreManager(
        CoreManagerOptions options,
        IBrowserCoreRepository coreRepository,
        HttpClient httpClient,
        IFileSystemProbe? fileSystemProbe = null,
        IReadOnlyList<string>? legacyDownloadsDirectories = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(coreRepository);
        ArgumentNullException.ThrowIfNull(httpClient);

        _options = options;
        _coreRepository = coreRepository;
        _httpClient = httpClient;
        _fileSystemProbe = fileSystemProbe ?? new SystemFileSystemProbe();
        _archiveExtractor = new CoreArchiveExtractor(_fileSystemProbe);
        _legacyDownloadsDirectories = legacyDownloadsDirectories;
    }

    public string CoresDirectory => _options.CoresDirectory;

    public async Task<IReadOnlyList<BrowserCore>> ListInstalledCoresAsync(CancellationToken cancellationToken = default)
    {
        var all = await _coreRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        return all.Where(c => !c.IsSystemBrowser).ToArray();
    }

    public async Task<BrowserCore> InstallCoreAsync(
        CorePackageDescriptor package,
        IProgress<CoreDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        CorePathSafety.ValidatePackage(package);

        var format = package.ArchiveFormat ?? CoreArchiveFormatDetector.Detect(package.DownloadUrl);
        var versionSegment = CorePathSafety.SanitizeSegment(package.Version, nameof(package.Version));
        var engineSegment = package.EngineType.ToString().ToLowerInvariant();
        var folderName = $"{engineSegment}-{versionSegment}";
        var targetDirectory = Path.GetFullPath(Path.Combine(CoresDirectory, folderName));

        if (!CorePathSafety.IsPathInsideDirectory(targetDirectory, CoresDirectory))
        {
            throw new InvalidOperationException($"Resolved install path escapes cores directory: '{targetDirectory}'.");
        }

        var existingCores = await _coreRepository.GetByEngineAsync(package.EngineType, cancellationToken).ConfigureAwait(false);
        var existingSameVersion = existingCores.FirstOrDefault(c =>
            !c.IsSystemBrowser &&
            string.Equals(c.Version, package.Version.Trim(), StringComparison.OrdinalIgnoreCase));

        var downloadsRoot = BrowserDownloadCacheHelper.GetActiveDownloadsDirectory(CoresDirectory);
        var legacyDownloadDirs = _legacyDownloadsDirectories ?? BrowserDownloadCacheHelper.GetLegacyDownloadDirectories(downloadsRoot);
        var tempRoot = Path.Combine(CoresDirectory, ".tmp");
        Directory.CreateDirectory(CoresDirectory);
        Directory.CreateDirectory(downloadsRoot);
        Directory.CreateDirectory(tempRoot);

        // 1. Orphan directory recovery: if a valid executable already exists inside targetDirectory
        //    (e.g. previous run extracted cleanly before crashing prior to DB commit, or DB was reset),
        //    re-register it immediately with zero download and zero extraction.
        if (Directory.Exists(targetDirectory) &&
            (existingSameVersion is null || !existingSameVersion.IsInstalled || !_fileSystemProbe.FileExists(existingSameVersion.ExecutablePath)) &&
            TryResolveRelativeExecutablePath(targetDirectory, package.RelativeExecutablePath, package.EngineType, out var recoveredRelExe))
        {
            var recoveredExe = Path.GetFullPath(Path.Combine(targetDirectory, recoveredRelExe));
            _fileSystemProbe.EnsureExecutable(recoveredExe);
            EnsureSiblingHelpersExecutable(recoveredExe);

            var hasDefaultRec = await _coreRepository
                .GetDefaultAsync(package.EngineType, cancellationToken)
                .ConfigureAwait(false) is not null;

            BrowserCore recoveredCore;
            if (existingSameVersion is not null)
            {
                existingSameVersion.Name = package.Name.Trim();
                existingSameVersion.ExecutablePath = recoveredExe;
                existingSameVersion.InstallDirectory = targetDirectory;
                existingSameVersion.IsInstalled = true;
                existingSameVersion.IsSystemBrowser = false;
                if (package.SetAsDefault || !hasDefaultRec)
                {
                    existingSameVersion.IsDefault = true;
                }

                await _coreRepository.UpdateAsync(existingSameVersion, cancellationToken).ConfigureAwait(false);
                recoveredCore = existingSameVersion;
            }
            else
            {
                recoveredCore = await _coreRepository.CreateAsync(new BrowserCore
                {
                    Name = package.Name.Trim(),
                    EngineType = package.EngineType,
                    Version = package.Version.Trim(),
                    ExecutablePath = recoveredExe,
                    InstallDirectory = targetDirectory,
                    ChecksumSha256 = string.IsNullOrWhiteSpace(package.ExpectedSha256)
                        ? null
                        : CorePathSafety.NormalizeSha256(package.ExpectedSha256),
                    IsSystemBrowser = false,
                    IsDefault = package.SetAsDefault || !hasDefaultRec,
                    IsInstalled = true,
                }, cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(new CoreDownloadProgress(CoreDownloadStage.Completed, 0, null, 100.0, $"Recovered existing {recoveredCore.Name} {recoveredCore.Version}."));
            return recoveredCore;
        }

        if (!package.OverwriteExisting && (existingSameVersion is not null || Directory.Exists(targetDirectory)))
        {
            throw new InvalidOperationException($"Core '{package.EngineType}' version '{package.Version}' is already installed.");
        }

        var operationId = Guid.NewGuid().ToString("N");
        var archiveExtension = CoreArchiveFormatDetector.GetFileExtension(format);
        var archiveFileName = $"{folderName}{archiveExtension}";
        var cachedArchivePath = Path.Combine(downloadsRoot, archiveFileName);
        var partArchivePath = $"{cachedArchivePath}.part";
        var tempExtractDirectory = Path.Combine(tempRoot, $"{operationId}-extract");
        string? backupDirectory = null;
        string? archiveToExtract = null;
        var deleteCachedOnCommit = false;
        var committed = false;

        try
        {
            string actualSha256;
            var cachedMatch = await BrowserDownloadCacheHelper.FindExistingCachedFileAsync(
                downloadsRoot,
                legacyDownloadDirs,
                [archiveFileName],
                package.ExpectedSha256,
                cancellationToken).ConfigureAwait(false);

            if (cachedMatch is not null)
            {
                progress?.Report(new CoreDownloadProgress(CoreDownloadStage.VerifyingChecksum, 0, null, null, "Using cached archive..."));
                archiveToExtract = cachedMatch.FilePath;
                deleteCachedOnCommit = cachedMatch.IsInActiveDirectory;
                actualSha256 = await ComputeSha256HexAsync(archiveToExtract, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await DownloadArchiveAsync(package.DownloadUrl, partArchivePath, progress, cancellationToken).ConfigureAwait(false);

                progress?.Report(new CoreDownloadProgress(CoreDownloadStage.VerifyingChecksum, 0, null, null, "Computing SHA-256 checksum..."));
                actualSha256 = await ComputeSha256HexAsync(partArchivePath, cancellationToken).ConfigureAwait(false);

                if (package.ExpectedSha256 is not null)
                {
                    var expectedSha256 = CorePathSafety.NormalizeSha256(package.ExpectedSha256);
                    if (!string.Equals(actualSha256, expectedSha256, StringComparison.Ordinal))
                    {
                        TryDeleteFile(partArchivePath);
                        throw new InvalidDataException(
                            $"SHA-256 checksum mismatch for '{package.Name}' ({package.Version}). Expected '{expectedSha256}', got '{actualSha256}'.");
                    }
                }

                // Atomically promote verified .part download to persistent cache path.
                File.Move(partArchivePath, cachedArchivePath, overwrite: true);
                archiveToExtract = cachedArchivePath;
                deleteCachedOnCommit = true;
            }

            progress?.Report(new CoreDownloadProgress(CoreDownloadStage.Extracting, 0, null, null, "Extracting archive..."));
            var extractedRoot = await _archiveExtractor
                .ExtractAsync(archiveToExtract, format, tempExtractDirectory, cancellationToken)
                .ConfigureAwait(false);

            var relativeExecutable = ResolveRelativeExecutablePath(extractedRoot, package.RelativeExecutablePath, package.EngineType);
            var stagedExecutable = Path.GetFullPath(Path.Combine(extractedRoot, relativeExecutable));
            _fileSystemProbe.EnsureExecutable(stagedExecutable);
            EnsureSiblingHelpersExecutable(stagedExecutable);

            progress?.Report(new CoreDownloadProgress(CoreDownloadStage.Finalizing, 0, null, null, "Installing core files..."));
            if (Directory.Exists(targetDirectory))
            {
                backupDirectory = Path.Combine(tempRoot, $"{operationId}-backup");
                Directory.Move(targetDirectory, backupDirectory);
            }

            try
            {
                Directory.Move(extractedRoot, targetDirectory);
            }
            catch
            {
                if (backupDirectory is not null && Directory.Exists(backupDirectory) && !Directory.Exists(targetDirectory))
                {
                    Directory.Move(backupDirectory, targetDirectory);
                    backupDirectory = null;
                }

                throw;
            }

            var finalExecutablePath = Path.GetFullPath(Path.Combine(targetDirectory, relativeExecutable));
            _fileSystemProbe.EnsureExecutable(finalExecutablePath);
            EnsureSiblingHelpersExecutable(finalExecutablePath);

            var hasDefault = await _coreRepository
                .GetDefaultAsync(package.EngineType, cancellationToken)
                .ConfigureAwait(false) is not null;

            BrowserCore savedCore;
            if (existingSameVersion is not null)
            {
                existingSameVersion.Name = package.Name.Trim();
                existingSameVersion.Version = package.Version.Trim();
                existingSameVersion.ExecutablePath = finalExecutablePath;
                existingSameVersion.InstallDirectory = targetDirectory;
                existingSameVersion.ChecksumSha256 = actualSha256;
                existingSameVersion.IsInstalled = true;
                existingSameVersion.IsSystemBrowser = false;
                if (package.SetAsDefault || !hasDefault)
                {
                    existingSameVersion.IsDefault = true;
                }

                await _coreRepository.UpdateAsync(existingSameVersion, cancellationToken).ConfigureAwait(false);
                savedCore = existingSameVersion;
            }
            else
            {
                savedCore = await _coreRepository.CreateAsync(new BrowserCore
                {
                    Name = package.Name.Trim(),
                    EngineType = package.EngineType,
                    Version = package.Version.Trim(),
                    ExecutablePath = finalExecutablePath,
                    InstallDirectory = targetDirectory,
                    ChecksumSha256 = actualSha256,
                    IsSystemBrowser = false,
                    IsDefault = package.SetAsDefault || !hasDefault,
                    IsInstalled = true,
                }, cancellationToken).ConfigureAwait(false);
            }

            committed = true;
            progress?.Report(new CoreDownloadProgress(CoreDownloadStage.Completed, 0, null, 100.0, $"Installed {savedCore.Name} {savedCore.Version}."));
            return savedCore;
        }
        finally
        {
            TryDeleteFile(partArchivePath);
            if (committed && deleteCachedOnCommit && archiveToExtract is not null)
            {
                // Delete cached archive ONLY after extraction and SQLite commit succeed.
                TryDeleteFile(archiveToExtract);
            }

            TryDeleteDirectory(tempExtractDirectory);
            if (backupDirectory is not null)
            {
                TryDeleteDirectory(backupDirectory);
            }

            TryDeleteEmptyDirectory(tempRoot);
            TryDeleteEmptyDirectory(downloadsRoot);
        }
    }

    public async Task<bool> SetDefaultCoreAsync(Guid coreId, CancellationToken cancellationToken = default)
    {
        var core = await _coreRepository.GetByIdAsync(coreId, cancellationToken).ConfigureAwait(false);
        if (core is null)
        {
            return false;
        }

        core.IsDefault = true;
        return await _coreRepository.UpdateAsync(core, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> UninstallCoreAsync(Guid coreId, bool deleteFiles = true, CancellationToken cancellationToken = default)
    {
        var core = await _coreRepository.GetByIdAsync(coreId, cancellationToken).ConfigureAwait(false);
        if (core is null)
        {
            return false;
        }

        if (core.IsSystemBrowser)
        {
            throw new InvalidOperationException($"Cannot uninstall system browser core '{core.Name}'.");
        }

        if (deleteFiles && !string.IsNullOrWhiteSpace(core.InstallDirectory))
        {
            var fullInstallDir = Path.GetFullPath(core.InstallDirectory);
            if (!CorePathSafety.IsPathInsideDirectory(fullInstallDir, CoresDirectory))
            {
                throw new InvalidOperationException($"Refusing to delete directory outside cores root: '{fullInstallDir}'.");
            }

            if (Directory.Exists(fullInstallDir))
            {
                Directory.Delete(fullInstallDir, recursive: true);
            }
        }

        return await _coreRepository.DeleteAsync(coreId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> VerifyChecksumAsync(string filePath, string expectedSha256, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"File not found for checksum verification: '{filePath}'.", filePath);
        }

        var normalizedExpected = CorePathSafety.NormalizeSha256(expectedSha256);
        var actual = await ComputeSha256HexAsync(filePath, cancellationToken).ConfigureAwait(false);
        return string.Equals(actual, normalizedExpected, StringComparison.Ordinal);
    }

    public async Task<int> ReconcileInstalledCoresAsync(CancellationToken cancellationToken = default)
    {
        var allCores = (await _coreRepository.GetAllAsync(cancellationToken).ConfigureAwait(false)).ToList();
        var portableCores = allCores.Where(c => !c.IsSystemBrowser).ToList();
        var updatedCount = 0;

        foreach (var core in portableCores)
        {
            var exists = _fileSystemProbe.FileExists(core.ExecutablePath);
            if (core.IsInstalled != exists)
            {
                core.IsInstalled = exists;
                await _coreRepository.UpdateAsync(core, cancellationToken).ConfigureAwait(false);
                updatedCount++;
            }
        }

        // Discover orphan extracted cores in CoresDirectory (e.g. after DB reset or copying cores/ from another machine).
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var discovered = BrowserDownloadCacheHelper.FindCoreDirectoryMatches(CoresDirectory, engineFilter: null, _fileSystemProbe);
        foreach (var match in discovered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _fileSystemProbe.EnsureExecutable(match.ExecutablePath);
            EnsureSiblingHelpersExecutable(match.ExecutablePath);

            var existing = portableCores.FirstOrDefault(c =>
                (!string.IsNullOrWhiteSpace(c.InstallDirectory) &&
                 string.Equals(Path.GetFullPath(c.InstallDirectory), match.InstallDirectory, pathComparison)) ||
                string.Equals(Path.GetFullPath(c.ExecutablePath), match.ExecutablePath, pathComparison));

            if (existing is not null)
            {
                if (!existing.IsInstalled ||
                    !string.Equals(existing.ExecutablePath, match.ExecutablePath, pathComparison) ||
                    string.IsNullOrWhiteSpace(existing.InstallDirectory))
                {
                    existing.ExecutablePath = match.ExecutablePath;
                    existing.InstallDirectory = match.InstallDirectory;
                    existing.IsInstalled = true;
                    await _coreRepository.UpdateAsync(existing, cancellationToken).ConfigureAwait(false);
                    updatedCount++;
                }

                continue;
            }

            var hasDefault = allCores.Any(c => c.EngineType == match.EngineType && c.IsInstalled && c.IsDefault);
            var created = await _coreRepository.CreateAsync(new BrowserCore
            {
                Name = DefaultBrowserPaths.GetDisplayName(match.EngineType),
                EngineType = match.EngineType,
                Version = match.Version,
                ExecutablePath = match.ExecutablePath,
                InstallDirectory = match.InstallDirectory,
                IsSystemBrowser = false,
                IsDefault = !hasDefault,
                IsInstalled = true,
            }, cancellationToken).ConfigureAwait(false);
            allCores.Add(created);
            portableCores.Add(created);
            updatedCount++;
        }

        return updatedCount;
    }

    private async Task DownloadArchiveAsync(
        string downloadUrl,
        string destinationFilePath,
        IProgress<CoreDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient
            .GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var destinationStream = new FileStream(
            destinationFilePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            _options.DownloadBufferSize,
            useAsync: true);

        var buffer = new byte[_options.DownloadBufferSize];
        long totalRead = 0;

        progress?.Report(new CoreDownloadProgress(CoreDownloadStage.Downloading, 0, totalBytes, totalBytes > 0 ? 0 : null, "Downloading core archive..."));

        int bytesRead;
        while ((bytesRead = await sourceStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await destinationStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
            totalRead += bytesRead;
            double? pct = totalBytes is > 0 ? Math.Min(100.0, totalRead * 100.0 / totalBytes.Value) : null;
            progress?.Report(new CoreDownloadProgress(CoreDownloadStage.Downloading, totalRead, totalBytes, pct, "Downloading core archive..."));
        }

        await destinationStream.FlushAsync(cancellationToken).ConfigureAwait(false);

        if (totalBytes.HasValue && totalBytes.Value > 0 && totalRead != totalBytes.Value)
        {
            throw new IOException($"Incomplete download: expected {totalBytes.Value} bytes, received {totalRead} bytes.");
        }
    }

    private void EnsureSiblingHelpersExecutable(string executablePath)
    {
        var dir = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrWhiteSpace(dir))
        {
            return;
        }

        foreach (var helperName in new[]
                 {
                     "chrome_crashpad_handler",
                     "chrome_sandbox",
                     "chrome-sandbox",
                     "coccoc-browser",
                     "msedge",
                     "brave",
                     "brave-browser",
                 })
        {
            var helperPath = Path.Combine(dir, helperName);
            if (_fileSystemProbe.FileExists(helperPath))
            {
                _fileSystemProbe.EnsureExecutable(helperPath);
            }
        }
    }

    private bool TryResolveRelativeExecutablePath(
        string extractedRoot,
        string? requestedRelativePath,
        BrowserEngineType? engineType,
        out string relativeExecutable)
    {
        try
        {
            relativeExecutable = ResolveRelativeExecutablePath(extractedRoot, requestedRelativePath, engineType);
            return true;
        }
        catch
        {
            relativeExecutable = string.Empty;
            return false;
        }
    }

    private static async Task<string> ComputeSha256HexAsync(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private string ResolveRelativeExecutablePath(
        string extractedRoot,
        string? requestedRelativePath,
        BrowserEngineType? engineType = null)
    {
        if (!string.IsNullOrWhiteSpace(requestedRelativePath))
        {
            CorePathSafety.ValidateRelativePath(requestedRelativePath, nameof(requestedRelativePath));
            var normalized = requestedRelativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            var candidate = Path.GetFullPath(Path.Combine(extractedRoot, normalized));
            if (!CorePathSafety.IsPathInsideDirectory(candidate, extractedRoot))
            {
                throw new InvalidDataException($"Executable path escapes extracted core directory: '{requestedRelativePath}'.");
            }

            if (!File.Exists(candidate))
            {
                throw new FileNotFoundException($"Expected executable '{requestedRelativePath}' was not found inside extracted core archive.", candidate);
            }

            return normalized;
        }

        foreach (var candidateRel in DefaultExecutableCandidates)
        {
            var normalized = candidateRel.Replace('/', Path.DirectorySeparatorChar);
            var candidate = Path.GetFullPath(Path.Combine(extractedRoot, normalized));
            if (File.Exists(candidate))
            {
                return normalized;
            }
        }

        if (BrowserDownloadCacheHelper.TryFindExecutableInDirectory(extractedRoot, engineType, _fileSystemProbe, out var nestedRel))
        {
            return nestedRel;
        }

        throw new FileNotFoundException($"Could not locate a supported browser executable inside extracted archive at '{extractedRoot}'.");
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of temp files.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp directories.
        }
    }

    private static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).FirstOrDefault() is null)
            {
                Directory.Delete(path, recursive: false);
            }
        }
        catch
        {
            // Best-effort cleanup when other operations may concurrently use .tmp.
        }
    }
}
