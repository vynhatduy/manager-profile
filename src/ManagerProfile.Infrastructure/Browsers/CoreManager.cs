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

    public CoreManager(
        CoreManagerOptions options,
        IBrowserCoreRepository coreRepository,
        HttpClient httpClient,
        IFileSystemProbe? fileSystemProbe = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(coreRepository);
        ArgumentNullException.ThrowIfNull(httpClient);

        _options = options;
        _coreRepository = coreRepository;
        _httpClient = httpClient;
        _fileSystemProbe = fileSystemProbe ?? new SystemFileSystemProbe();
        _archiveExtractor = new CoreArchiveExtractor(_fileSystemProbe);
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

        if (!package.OverwriteExisting && (existingSameVersion is not null || Directory.Exists(targetDirectory)))
        {
            throw new InvalidOperationException($"Core '{package.EngineType}' version '{package.Version}' is already installed.");
        }

        var tempRoot = Path.Combine(CoresDirectory, ".tmp");
        Directory.CreateDirectory(CoresDirectory);
        Directory.CreateDirectory(tempRoot);

        var operationId = Guid.NewGuid().ToString("N");
        var archiveExtension = CoreArchiveFormatDetector.GetFileExtension(format);
        var tempArchivePath = Path.Combine(tempRoot, $"{operationId}{archiveExtension}");
        var tempExtractDirectory = Path.Combine(tempRoot, $"{operationId}-extract");
        string? backupDirectory = null;

        try
        {
            await DownloadArchiveAsync(package.DownloadUrl, tempArchivePath, progress, cancellationToken).ConfigureAwait(false);

            progress?.Report(new CoreDownloadProgress(CoreDownloadStage.VerifyingChecksum, 0, null, null, "Computing SHA-256 checksum..."));
            var actualSha256 = await ComputeSha256HexAsync(tempArchivePath, cancellationToken).ConfigureAwait(false);

            if (package.ExpectedSha256 is not null)
            {
                var expectedSha256 = CorePathSafety.NormalizeSha256(package.ExpectedSha256);
                if (!string.Equals(actualSha256, expectedSha256, StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        $"SHA-256 checksum mismatch for '{package.Name}' ({package.Version}). Expected '{expectedSha256}', got '{actualSha256}'.");
                }
            }

            progress?.Report(new CoreDownloadProgress(CoreDownloadStage.Extracting, 0, null, null, "Extracting archive..."));
            var extractedRoot = await _archiveExtractor
                .ExtractAsync(tempArchivePath, format, tempExtractDirectory, cancellationToken)
                .ConfigureAwait(false);

            var relativeExecutable = ResolveRelativeExecutablePath(extractedRoot, package.RelativeExecutablePath);
            var stagedExecutable = Path.GetFullPath(Path.Combine(extractedRoot, relativeExecutable));
            _fileSystemProbe.EnsureExecutable(stagedExecutable);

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

            progress?.Report(new CoreDownloadProgress(CoreDownloadStage.Completed, 0, null, 100.0, $"Installed {savedCore.Name} {savedCore.Version}."));
            return savedCore;
        }
        finally
        {
            TryDeleteFile(tempArchivePath);
            TryDeleteDirectory(tempExtractDirectory);
            if (backupDirectory is not null)
            {
                TryDeleteDirectory(backupDirectory);
            }

            TryDeleteEmptyDirectory(tempRoot);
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
        var portableCores = await ListInstalledCoresAsync(cancellationToken).ConfigureAwait(false);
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
    }

    private static async Task<string> ComputeSha256HexAsync(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string ResolveRelativeExecutablePath(string extractedRoot, string? requestedRelativePath)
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
