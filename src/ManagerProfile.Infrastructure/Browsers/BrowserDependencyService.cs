using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Platform.Browsers;

namespace ManagerProfile.Infrastructure.Browsers;

public sealed class BrowserDependencyService : IBrowserDependencyService
{
    private readonly IBrowserDependencyCatalog _catalog;
    private readonly ICoreManager _coreManager;
    private readonly IBrowserDetector _browserDetector;
    private readonly IBrowserCoreRepository _coreRepository;
    private readonly IProfileStorageService _profileStorage;
    private readonly HttpClient _httpClient;
    private readonly IFileSystemProbe _fileSystemProbe;
    private readonly string _downloadsDirectory;

    public BrowserDependencyService(
        IBrowserDependencyCatalog catalog,
        ICoreManager coreManager,
        IBrowserDetector browserDetector,
        IBrowserCoreRepository coreRepository,
        IProfileStorageService profileStorage,
        HttpClient httpClient,
        IFileSystemProbe? fileSystemProbe = null,
        string? downloadsDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(coreManager);
        ArgumentNullException.ThrowIfNull(browserDetector);
        ArgumentNullException.ThrowIfNull(coreRepository);
        ArgumentNullException.ThrowIfNull(profileStorage);
        ArgumentNullException.ThrowIfNull(httpClient);

        _catalog = catalog;
        _coreManager = coreManager;
        _browserDetector = browserDetector;
        _coreRepository = coreRepository;
        _profileStorage = profileStorage;
        _httpClient = httpClient;
        _fileSystemProbe = fileSystemProbe ?? new SystemFileSystemProbe();

        var baseDir = downloadsDirectory;
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = AppContext.BaseDirectory;
            }

            baseDir = Path.Combine(localAppData, "ManagerProfile", "downloads", "browsers");
        }

        _downloadsDirectory = Path.GetFullPath(baseDir);
    }

    public async Task<BrowserDependencyStatus> IsReadyAsync(Profile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return await IsEngineReadyAsync(profile.BrowserEngine, profile.BrowserCoreId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<BrowserDependencyStatus> IsEngineReadyAsync(
        BrowserEngineType engineType,
        Guid? preferredCoreId = null,
        CancellationToken cancellationToken = default)
    {
        var displayName = BrowserCoreAvailabilityMessages.GetEngineDisplayName(engineType);
        try
        {
            var cores = await _coreRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
            var core = ResolveUsableCore(cores, engineType, preferredCoreId);
            if (core is not null)
            {
                return new BrowserDependencyStatus(
                    IsReady: true,
                    EngineType: engineType,
                    Core: core,
                    RequiresDownload: false,
                    Message: "Đã sẵn sàng trên máy.");
            }

            var entry = await _catalog.ResolveAsync(engineType, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (entry is null || string.IsNullOrWhiteSpace(entry.DownloadUrl))
            {
                return new BrowserDependencyStatus(
                    IsReady: false,
                    EngineType: engineType,
                    Core: null,
                    RequiresDownload: false,
                    Message: $"Chưa có gói tài nguyên tải tự động cho {displayName} trên nền tảng '{_catalog.GetCurrentRuntimeId()}'. Bạn có thể cài {displayName} trên máy hoặc cấu hình mirror trong AppSettings.");
            }

            return new BrowserDependencyStatus(
                IsReady: false,
                EngineType: engineType,
                Core: null,
                RequiresDownload: true,
                Message: $"Chưa tải gói tài nguyên {displayName} — sẽ tự tải khi mở hồ sơ lần đầu.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new BrowserDependencyStatus(
                IsReady: false,
                EngineType: engineType,
                Core: null,
                RequiresDownload: false,
                Message: $"Không thể kiểm tra trạng thái {displayName}: {ex.Message}");
        }
    }

    public async Task<BrowserDependencyResult> EnsureReadyAsync(
        Profile profile,
        IProgress<BrowserDependencyProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var displayName = BrowserCoreAvailabilityMessages.GetEngineDisplayName(profile.BrowserEngine);

        try
        {
            progress?.Report(new BrowserDependencyProgress(
                profile.BrowserEngine,
                BrowserDependencyStage.Checking,
                0, null, 0,
                $"Đang kiểm tra {displayName}..."));

            var initialStatus = await IsReadyAsync(profile, cancellationToken).ConfigureAwait(false);
            if (initialStatus.IsReady && initialStatus.Core is not null)
            {
                await EnsureUserDataDirAsync(profile, cancellationToken).ConfigureAwait(false);
                progress?.Report(new BrowserDependencyProgress(
                    profile.BrowserEngine,
                    BrowserDependencyStage.Completed,
                    0, null, 100,
                    $"{displayName} đã sẵn sàng."));
                return new BrowserDependencyResult(true, initialStatus, initialStatus.Core, Message: initialStatus.Message);
            }

            // For system browsers, always re-scan first before attempting download.
            if (profile.BrowserEngine != BrowserEngineType.PortableChromium)
            {
                try
                {
                    await _browserDetector.SyncSystemBrowsersAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return BuildCancelled(profile.BrowserEngine, displayName, progress);
                }
                catch
                {
                    // Continue to catalog download fallback.
                }

                var rescannedStatus = await IsReadyAsync(profile, cancellationToken).ConfigureAwait(false);
                if (rescannedStatus.IsReady && rescannedStatus.Core is not null)
                {
                    await EnsureUserDataDirAsync(profile, cancellationToken).ConfigureAwait(false);
                    progress?.Report(new BrowserDependencyProgress(
                        profile.BrowserEngine,
                        BrowserDependencyStage.Completed,
                        0, null, 100,
                        $"Đã tìm thấy {displayName} trên máy."));
                    return new BrowserDependencyResult(true, rescannedStatus, rescannedStatus.Core, Message: rescannedStatus.Message);
                }
            }

            var entry = await _catalog.ResolveAsync(profile.BrowserEngine, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (entry is null || string.IsNullOrWhiteSpace(entry.DownloadUrl))
            {
                var msg = $"Chưa có gói tài nguyên tải tự động cho {displayName} trên nền tảng '{_catalog.GetCurrentRuntimeId()}'. Hãy cài {displayName} trên máy rồi mở lại hồ sơ, hoặc cấu hình mirror trong AppSettings.";
                var missingStatus = new BrowserDependencyStatus(
                    IsReady: false,
                    EngineType: profile.BrowserEngine,
                    Core: null,
                    RequiresDownload: false,
                    Message: msg);
                progress?.Report(new BrowserDependencyProgress(profile.BrowserEngine, BrowserDependencyStage.Failed, 0, null, null, msg));
                return new BrowserDependencyResult(false, missingStatus, Message: msg);
            }

            if (entry.PackageKind == BrowserDependencyPackageKind.PortableArchive)
            {
                return await InstallPortableArchiveAsync(profile, entry, progress, cancellationToken).ConfigureAwait(false);
            }

            return await DownloadSystemInstallerAsync(profile, entry, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return BuildCancelled(profile.BrowserEngine, displayName, progress);
        }
        catch (Exception ex)
        {
            var msg = FormatDownloadFailureMessage($"Không thể chuẩn bị tài nguyên cho {displayName}", ex);
            progress?.Report(new BrowserDependencyProgress(profile.BrowserEngine, BrowserDependencyStage.Failed, 0, null, null, msg));
            var failedStatus = new BrowserDependencyStatus(false, profile.BrowserEngine, null, false, msg);
            return new BrowserDependencyResult(false, failedStatus, Message: msg);
        }
    }

    private async Task<BrowserDependencyResult> InstallPortableArchiveAsync(
        Profile profile,
        BrowserDependencyEntry entry,
        IProgress<BrowserDependencyProgress>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            var coreProgress = new Progress<CoreDownloadProgress>(p =>
            {
                var stage = p.Stage switch
                {
                    CoreDownloadStage.Downloading => BrowserDependencyStage.Downloading,
                    CoreDownloadStage.VerifyingChecksum => BrowserDependencyStage.VerifyingChecksum,
                    CoreDownloadStage.Extracting => BrowserDependencyStage.Extracting,
                    CoreDownloadStage.Finalizing => BrowserDependencyStage.Registering,
                    CoreDownloadStage.Completed => BrowserDependencyStage.Completed,
                    _ => BrowserDependencyStage.Downloading,
                };
                var label = stage switch
                {
                    BrowserDependencyStage.Downloading => "Đang tải xuống...",
                    BrowserDependencyStage.VerifyingChecksum => "Đang xác minh mã kiểm tra SHA-256...",
                    BrowserDependencyStage.Extracting => "Đang giải nén gói trình duyệt...",
                    BrowserDependencyStage.Registering => "Đang đăng ký gói trình duyệt...",
                    BrowserDependencyStage.Completed => $"Hoàn tất cài đặt {entry.DisplayName}.",
                    _ => p.Message ?? "Đang xử lý...",
                };

                var isDownload = stage == BrowserDependencyStage.Downloading;
                progress?.Report(new BrowserDependencyProgress(
                    entry.EngineType,
                    stage,
                    isDownload ? p.BytesReceived : 0,
                    isDownload ? p.TotalBytes : null,
                    isDownload ? p.Percentage : null,
                    label));
            });

            BrowserCore installed;
            try
            {
                installed = await _coreManager.InstallCoreAsync(new CorePackageDescriptor
                {
                    Name = entry.DisplayName,
                    Version = entry.Version,
                    DownloadUrl = entry.DownloadUrl,
                    ExpectedSha256 = entry.ExpectedSha256,
                    ArchiveFormat = entry.ArchiveFormat,
                    RelativeExecutablePath = entry.RelativeExecutablePath,
                    EngineType = entry.EngineType,
                    SetAsDefault = true,
                    OverwriteExisting = true,
                }, coreProgress, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                var fallbackEntry = await TryResolveLatestLinuxDebEntryAsync(entry, cancellationToken).ConfigureAwait(false);
                if (fallbackEntry is null)
                {
                    throw;
                }

                progress?.Report(new BrowserDependencyProgress(
                    fallbackEntry.EngineType,
                    BrowserDependencyStage.Downloading,
                    0, null, 0,
                    $"Đang thử bản {fallbackEntry.DisplayName} mới nhất ({fallbackEntry.Version})..."));

                installed = await _coreManager.InstallCoreAsync(new CorePackageDescriptor
                {
                    Name = fallbackEntry.DisplayName,
                    Version = fallbackEntry.Version,
                    DownloadUrl = fallbackEntry.DownloadUrl,
                    ExpectedSha256 = fallbackEntry.ExpectedSha256,
                    ArchiveFormat = fallbackEntry.ArchiveFormat,
                    RelativeExecutablePath = fallbackEntry.RelativeExecutablePath,
                    EngineType = fallbackEntry.EngineType,
                    SetAsDefault = true,
                    OverwriteExisting = true,
                }, coreProgress, cancellationToken).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(installed.ExecutablePath) ||
                !_fileSystemProbe.FileExists(installed.ExecutablePath))
            {
                throw new InvalidOperationException($"Đã giải nén nhưng không tìm thấy tệp thực thi cho {entry.DisplayName}.");
            }

            _fileSystemProbe.EnsureExecutable(installed.ExecutablePath);
            EnsureSiblingHelpersExecutable(installed.ExecutablePath);
            await EnsureUserDataDirAsync(profile, cancellationToken).ConfigureAwait(false);

            var readyStatus = new BrowserDependencyStatus(true, entry.EngineType, installed, false, "Đã sẵn sàng trên máy.");
            progress?.Report(new BrowserDependencyProgress(entry.EngineType, BrowserDependencyStage.Completed, 0, null, 100, $"Đã sẵn sàng {entry.DisplayName}."));
            return new BrowserDependencyResult(true, readyStatus, installed, Message: $"Đã tải và chuẩn bị xong {entry.DisplayName}.");
        }
        catch (OperationCanceledException)
        {
            return BuildCancelled(entry.EngineType, entry.DisplayName, progress);
        }
        catch (Exception ex)
        {
            var msg = FormatDownloadFailureMessage($"Tải hoặc giải nén {entry.DisplayName} thất bại", ex);
            progress?.Report(new BrowserDependencyProgress(entry.EngineType, BrowserDependencyStage.Failed, 0, null, null, msg));
            var failedStatus = new BrowserDependencyStatus(false, entry.EngineType, null, true, msg);
            return new BrowserDependencyResult(false, failedStatus, Message: msg);
        }
    }

    private async Task<BrowserDependencyResult> DownloadSystemInstallerAsync(
        Profile profile,
        BrowserDependencyEntry entry,
        IProgress<BrowserDependencyProgress>? progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_downloadsDirectory);
        var fileName = InferInstallerFileName(entry);
        var finalPath = Path.Combine(_downloadsDirectory, fileName);
        var partPath = $"{finalPath}.part-{Guid.NewGuid():N}";

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Reuse previously downloaded installer when present (and valid against ExpectedSha256 if pinned)
            // instead of re-downloading 100+ MB on every click.
            if (await IsReusableInstallerAsync(finalPath, entry.ExpectedSha256, cancellationToken).ConfigureAwait(false))
            {
                var cachedSize = new FileInfo(finalPath).Length;
                await _browserDetector.SyncSystemBrowsersAsync(cancellationToken).ConfigureAwait(false);
                var cachedStatus = await IsReadyAsync(profile, cancellationToken).ConfigureAwait(false);
                if (cachedStatus.IsReady && cachedStatus.Core is not null)
                {
                    await EnsureUserDataDirAsync(profile, cancellationToken).ConfigureAwait(false);
                    return new BrowserDependencyResult(true, cachedStatus, cachedStatus.Core, finalPath, Message: cachedStatus.Message);
                }

                var reuseMsg = $"Bộ cài {entry.DisplayName} đã có sẵn tại '{finalPath}'. Vui lòng hoàn tất cài đặt trên máy rồi bấm Mở lại; app sẽ tự nhận diện trình duyệt đã cài.";
                progress?.Report(new BrowserDependencyProgress(entry.EngineType, BrowserDependencyStage.RequiresManualInstall, cachedSize, cachedSize, 100, reuseMsg));
                return new BrowserDependencyResult(false, cachedStatus, DownloadedFilePath: finalPath, RequiresManualInstall: true, Message: reuseMsg);
            }

            progress?.Report(new BrowserDependencyProgress(entry.EngineType, BrowserDependencyStage.Downloading, 0, null, 0, $"Đang tải bộ cài {entry.DisplayName}..."));

            using var response = await _httpClient.GetAsync(entry.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength;
            long received = 0;

            await using (var remote = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var file = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                while (true)
                {
                    var read = await remote.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    received += read;
                    double? percent = totalBytes.HasValue && totalBytes.Value > 0
                        ? Math.Clamp(received * 100d / totalBytes.Value, 0d, 100d)
                        : null;
                    progress?.Report(new BrowserDependencyProgress(
                        entry.EngineType,
                        BrowserDependencyStage.Downloading,
                        received,
                        totalBytes,
                        percent,
                        $"Đang tải {entry.DisplayName}..."));
                }
            }

            if (!string.IsNullOrWhiteSpace(entry.ExpectedSha256))
            {
                progress?.Report(new BrowserDependencyProgress(entry.EngineType, BrowserDependencyStage.VerifyingChecksum, received, totalBytes, 100, "Đang xác minh mã kiểm tra SHA-256..."));
                var expected = CorePathSafety.NormalizeSha256(entry.ExpectedSha256);
                await using var verifyStream = File.OpenRead(partPath);
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(verifyStream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Mã SHA-256 không khớp (kỳ vọng {expected[..12]}..., thực tế {actual[..12]}...).");
                }
            }

            File.Move(partPath, finalPath, overwrite: true);

            // Re-scan once in case system already has it; otherwise instruct user to finish installing manually (never silent sudo).
            await _browserDetector.SyncSystemBrowsersAsync(cancellationToken).ConfigureAwait(false);
            var afterStatus = await IsReadyAsync(profile, cancellationToken).ConfigureAwait(false);
            if (afterStatus.IsReady && afterStatus.Core is not null)
            {
                await EnsureUserDataDirAsync(profile, cancellationToken).ConfigureAwait(false);
                return new BrowserDependencyResult(true, afterStatus, afterStatus.Core, finalPath, Message: afterStatus.Message);
            }

            var manualMsg = $"Đã tải bộ cài {entry.DisplayName} tại '{finalPath}'. Vui lòng hoàn tất cài đặt trên máy rồi bấm Mở lại; app sẽ tự nhận diện trình duyệt đã cài.";
            progress?.Report(new BrowserDependencyProgress(entry.EngineType, BrowserDependencyStage.RequiresManualInstall, received, totalBytes, 100, manualMsg));
            return new BrowserDependencyResult(false, afterStatus, DownloadedFilePath: finalPath, RequiresManualInstall: true, Message: manualMsg);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(partPath);
            return BuildCancelled(entry.EngineType, entry.DisplayName, progress);
        }
        catch (Exception ex)
        {
            TryDeleteFile(partPath);
            var msg = FormatDownloadFailureMessage($"Tải bộ cài {entry.DisplayName} thất bại", ex);
            progress?.Report(new BrowserDependencyProgress(entry.EngineType, BrowserDependencyStage.Failed, 0, null, null, msg));
            var failedStatus = new BrowserDependencyStatus(false, entry.EngineType, null, true, msg);
            return new BrowserDependencyResult(false, failedStatus, Message: msg);
        }
    }

    private BrowserCore? ResolveUsableCore(
        IReadOnlyList<BrowserCore> cores,
        BrowserEngineType engineType,
        Guid? preferredCoreId)
    {
        bool IsUsable(BrowserCore c) =>
            c.IsInstalled &&
            !string.IsNullOrWhiteSpace(c.ExecutablePath) &&
            _fileSystemProbe.FileExists(c.ExecutablePath) &&
            _fileSystemProbe.IsExecutable(c.ExecutablePath);

        if (preferredCoreId.HasValue)
        {
            var specific = cores.FirstOrDefault(c => c.Id == preferredCoreId.Value && c.EngineType == engineType && IsUsable(c));
            if (specific is not null)
            {
                return specific;
            }
        }

        return cores.FirstOrDefault(c => c.EngineType == engineType && c.IsDefault && IsUsable(c))
               ?? cores.FirstOrDefault(c => c.EngineType == engineType && IsUsable(c));
    }

    private async Task EnsureUserDataDirAsync(Profile profile, CancellationToken cancellationToken)
    {
        await _profileStorage.CreateUserDataDirectoryAsync(profile.Id, profile.BrowserEngine, cancellationToken)
            .ConfigureAwait(false);
    }

    private static BrowserDependencyResult BuildCancelled(
        BrowserEngineType engineType,
        string displayName,
        IProgress<BrowserDependencyProgress>? progress)
    {
        var msg = $"Đã hủy tải tài nguyên cho {displayName}. Profile chưa được mở.";
        progress?.Report(new BrowserDependencyProgress(engineType, BrowserDependencyStage.Cancelled, 0, null, null, msg));
        var status = new BrowserDependencyStatus(false, engineType, null, true, msg);
        return new BrowserDependencyResult(false, status, WasCancelled: true, Message: msg);
    }

    private static string InferInstallerFileName(BrowserDependencyEntry entry)
    {
        var uriPath = Uri.TryCreate(entry.DownloadUrl, UriKind.Absolute, out var uri)
            ? uri.AbsolutePath
            : string.Empty;
        var ext = Path.GetExtension(uriPath);
        if (string.IsNullOrWhiteSpace(ext) || ext.Length > 10)
        {
            ext = entry.RuntimeId.StartsWith("win", StringComparison.OrdinalIgnoreCase)
                ? ".exe"
                : entry.RuntimeId.StartsWith("osx", StringComparison.OrdinalIgnoreCase)
                    ? ".dmg"
                    : ".deb";
        }

        return $"{entry.EngineType.ToString().ToLowerInvariant()}-{entry.RuntimeId}{ext}";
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
            // Best-effort temp cleanup.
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

    private static async Task<bool> IsReusableInstallerAsync(
        string filePath,
        string? expectedSha256,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath))
        {
            return false;
        }

        var info = new FileInfo(filePath);
        if (info.Length == 0)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(expectedSha256))
        {
            return true;
        }

        try
        {
            var expected = CorePathSafety.NormalizeSha256(expectedSha256);
            await using var stream = File.OpenRead(filePath);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
            return string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private async Task<BrowserDependencyEntry?> TryResolveLatestLinuxDebEntryAsync(
        BrowserDependencyEntry entry,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(entry.RuntimeId, "linux-x64", StringComparison.OrdinalIgnoreCase) ||
            entry.ArchiveFormat != CoreArchiveFormat.Deb)
        {
            return null;
        }

        try
        {
            if (entry.EngineType == BrowserEngineType.Edge)
            {
                const string indexUrl = "https://packages.microsoft.com/repos/edge/dists/stable/main/binary-amd64/Packages.gz";
                await using var gz = await _httpClient.GetStreamAsync(indexUrl, cancellationToken).ConfigureAwait(false);
                await using var decompressed = new GZipStream(gz, CompressionMode.Decompress);
                using var reader = new StreamReader(decompressed);
                var content = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                return ParseEdgePackagesIndex(entry, content);
            }

            if (entry.EngineType == BrowserEngineType.CocCoc)
            {
                const string poolUrl = "https://browser-linux.coccoc.com/deb/pool/main/";
                var html = await _httpClient.GetStringAsync(poolUrl, cancellationToken).ConfigureAwait(false);
                return ParseCocCocPoolIndex(entry, html);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Fall through to report the original download error cleanly.
        }

        return null;
    }

    internal static BrowserDependencyEntry? ParseEdgePackagesIndex(BrowserDependencyEntry baseEntry, string packagesText)
    {
        string? latestVersion = null;
        string? latestFilename = null;
        string? currentPackage = null;
        string? currentVersion = null;
        string? currentFilename = null;

        void Flush()
        {
            if (string.Equals(currentPackage, "microsoft-edge-stable", StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(currentVersion) &&
                !string.IsNullOrWhiteSpace(currentFilename))
            {
                latestVersion = currentVersion;
                latestFilename = currentFilename;
            }
        }

        foreach (var rawLine in packagesText.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                Flush();
                currentPackage = null;
                currentVersion = null;
                currentFilename = null;
                continue;
            }

            if (line.StartsWith("Package:", StringComparison.Ordinal))
            {
                currentPackage = line["Package:".Length..].Trim();
            }
            else if (line.StartsWith("Version:", StringComparison.Ordinal))
            {
                currentVersion = line["Version:".Length..].Trim();
            }
            else if (line.StartsWith("Filename:", StringComparison.Ordinal))
            {
                currentFilename = line["Filename:".Length..].Trim().TrimStart('/');
            }
        }

        Flush();

        if (string.IsNullOrWhiteSpace(latestVersion) || string.IsNullOrWhiteSpace(latestFilename))
        {
            return null;
        }

        return baseEntry with
        {
            Version = latestVersion,
            DownloadUrl = $"https://packages.microsoft.com/repos/edge/{latestFilename}",
            ExpectedSha256 = null,
        };
    }

    internal static BrowserDependencyEntry? ParseCocCocPoolIndex(BrowserDependencyEntry baseEntry, string poolHtml)
    {
        var matches = Regex.Matches(poolHtml, @"coccoc-browser-stable_([0-9][0-9A-Za-z.\-+~]*)_amd64\.deb");
        if (matches.Count == 0)
        {
            return null;
        }

        var best = matches
            .Select(m => (FileName: m.Value, Version: m.Groups[1].Value))
            .DistinctBy(x => x.FileName, StringComparer.Ordinal)
            .OrderByDescending(x => x.Version, Comparer<string>.Create(CompareDebianVersion))
            .First();

        return baseEntry with
        {
            Version = best.Version,
            DownloadUrl = $"https://browser-linux.coccoc.com/deb/pool/main/{best.FileName}",
            ExpectedSha256 = null,
        };
    }

    private static int CompareDebianVersion(string a, string b)
    {
        var pa = a.Split('.', '-', '+');
        var pb = b.Split('.', '-', '+');
        var len = Math.Max(pa.Length, pb.Length);
        for (var i = 0; i < len; i++)
        {
            var sa = i < pa.Length ? pa[i] : "0";
            var sb = i < pb.Length ? pb[i] : "0";
            if (int.TryParse(sa, out var na) && int.TryParse(sb, out var nb))
            {
                if (na != nb) return na.CompareTo(nb);
            }
            else
            {
                var cmp = string.CompareOrdinal(sa, sb);
                if (cmp != 0) return cmp;
            }
        }

        return 0;
    }

    private static string FormatDownloadFailureMessage(string prefix, Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } =>
            $"{prefix}: không tìm thấy gói trên máy chủ (HTTP 404). URL gói tài nguyên có thể đã lỗi thời hoặc đã bị gỡ; bạn có thể cài thủ công hoặc ghi đè URL qua AppSettings.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden } =>
            $"{prefix}: máy chủ từ chối truy cập (HTTP 403). Vui lòng kiểm tra mạng, proxy hoặc cấu hình mirror.",
        HttpRequestException { StatusCode: { } status } =>
            $"{prefix}: lỗi HTTP {(int)status} ({status}).",
        TaskCanceledException =>
            $"{prefix}: quá thời gian chờ kết nối hoặc phản hồi từ máy chủ.",
        _ => $"{prefix}: {ex.Message}",
    };
}
