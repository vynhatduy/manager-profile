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
    private static readonly TimeSpan DefaultInstallerTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan[] DefaultWindowsPostInstallRetryDelays =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(3),
    ];

    private readonly IBrowserDependencyCatalog _catalog;
    private readonly ICoreManager _coreManager;
    private readonly IBrowserDetector _browserDetector;
    private readonly IBrowserCoreRepository _coreRepository;
    private readonly IProfileStorageService _profileStorage;
    private readonly HttpClient _httpClient;
    private readonly IFileSystemProbe _fileSystemProbe;
    private readonly string? _explicitDownloadsDirectory;
    private readonly CoreManagerOptions? _coreManagerOptions;
    private readonly IBrowserInstallerRunner _installerRunner;
    private readonly IReadOnlyList<string>? _legacyDownloadsDirectories;
    private readonly TimeSpan _installerTimeout;
    private readonly IReadOnlyList<TimeSpan> _postInstallRetryDelays;

    public BrowserDependencyService(
        IBrowserDependencyCatalog catalog,
        ICoreManager coreManager,
        IBrowserDetector browserDetector,
        IBrowserCoreRepository coreRepository,
        IProfileStorageService profileStorage,
        HttpClient httpClient,
        IFileSystemProbe? fileSystemProbe = null,
        string? downloadsDirectory = null,
        CoreManagerOptions? coreManagerOptions = null,
        IBrowserInstallerRunner? installerRunner = null,
        IReadOnlyList<string>? legacyDownloadsDirectories = null,
        TimeSpan? installerTimeout = null,
        IReadOnlyList<TimeSpan>? postInstallRetryDelays = null)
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
        _explicitDownloadsDirectory = string.IsNullOrWhiteSpace(downloadsDirectory)
            ? null
            : Path.GetFullPath(downloadsDirectory);
        _coreManagerOptions = coreManagerOptions;
        _installerRunner = installerRunner ?? SystemBrowserInstallerRunner.Instance;
        _legacyDownloadsDirectories = legacyDownloadsDirectories;
        _installerTimeout = installerTimeout ?? DefaultInstallerTimeout;
        _postInstallRetryDelays = postInstallRetryDelays
            ?? (OperatingSystem.IsWindows() ? DefaultWindowsPostInstallRetryDelays : []);
    }

    public string ResolveDownloadsDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_explicitDownloadsDirectory))
        {
            return _explicitDownloadsDirectory;
        }

        var coresDir = _coreManagerOptions?.CoresDirectory;
        if (string.IsNullOrWhiteSpace(coresDir))
        {
            coresDir = _coreManager.CoresDirectory;
        }

        if (string.IsNullOrWhiteSpace(coresDir))
        {
            coresDir = CoreManagerOptions.GetDefaultCoresDirectory();
        }

        return BrowserDownloadCacheHelper.GetActiveDownloadsDirectory(coresDir);
    }

    private IReadOnlyList<string> ResolveLegacyDownloadsDirectories(string activeDownloadsDirectory)
    {
        if (_legacyDownloadsDirectories is not null)
        {
            return _legacyDownloadsDirectories;
        }

        if (!string.IsNullOrWhiteSpace(_explicitDownloadsDirectory))
        {
            return [];
        }

        return BrowserDownloadCacheHelper.GetLegacyDownloadDirectories(activeDownloadsDirectory);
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
            if (core is null)
            {
                // Auto-recover valid extracted binaries already sitting inside storage.cores_dir
                // even when BrowserCores SQLite is empty or out of sync.
                core = await TryRecoverOrphanCoreForEngineAsync(cores, engineType, cancellationToken).ConfigureAwait(false);
            }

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
        var downloadsDir = ResolveDownloadsDirectory();
        var legacyDirs = ResolveLegacyDownloadsDirectories(downloadsDir);
        Directory.CreateDirectory(downloadsDir);

        var fileName = BrowserDownloadCacheHelper.InferInstallerFileName(entry);
        var legacyFileNames = BrowserDownloadCacheHelper.GetLegacyInstallerFileNames(entry);
        var allCandidateNames = new List<string>(1 + legacyFileNames.Count) { fileName };
        foreach (var legacyName in legacyFileNames)
        {
            if (!allCandidateNames.Contains(legacyName, StringComparer.OrdinalIgnoreCase))
            {
                allCandidateNames.Add(legacyName);
            }
        }

        var finalPath = Path.Combine(downloadsDir, fileName);
        var partPath = $"{finalPath}.part";
        string installerPath = finalPath;
        var deleteInstallerOnSuccess = true;
        var reusedFromCache = false;
        long fileSize = 0;
        long? totalBytes = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Reuse previously downloaded installer from <cores_dir>/.downloads/ or legacy download folders
            // (downloads/browsers, downloads, dowload/browsers, dowload) instead of re-downloading 100+ MB.
            var cached = await BrowserDownloadCacheHelper.FindExistingCachedFileAsync(
                downloadsDir,
                legacyDirs,
                allCandidateNames,
                entry.ExpectedSha256,
                cancellationToken).ConfigureAwait(false);

            if (cached is not null)
            {
                installerPath = cached.FilePath;
                deleteInstallerOnSuccess = cached.IsInActiveDirectory;
                reusedFromCache = true;
                fileSize = new FileInfo(installerPath).Length;
                totalBytes = fileSize;
            }
            else
            {
                progress?.Report(new BrowserDependencyProgress(
                    entry.EngineType,
                    BrowserDependencyStage.Downloading,
                    0, null, 0,
                    $"Đang tải bộ cài {entry.DisplayName}..."));

                using var response = await _httpClient.GetAsync(entry.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                totalBytes = response.Content.Headers.ContentLength;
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
                            $"Đang tải xuống {entry.DisplayName}..."));
                    }

                    await file.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                if (totalBytes.HasValue && totalBytes.Value > 0 && received != totalBytes.Value)
                {
                    throw new IOException($"Tải xuống chưa đầy đủ: kỳ vọng {totalBytes.Value} bytes, nhận được {received} bytes.");
                }

                if (!string.IsNullOrWhiteSpace(entry.ExpectedSha256))
                {
                    progress?.Report(new BrowserDependencyProgress(
                        entry.EngineType,
                        BrowserDependencyStage.VerifyingChecksum,
                        received, totalBytes, 100,
                        "Đang xác minh mã kiểm tra SHA-256..."));
                    var expected = CorePathSafety.NormalizeSha256(entry.ExpectedSha256);
                    await using var verifyStream = File.OpenRead(partPath);
                    var actual = Convert.ToHexString(await SHA256.HashDataAsync(verifyStream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
                    if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"Mã SHA-256 không khớp (kỳ vọng {expected[..12]}..., thực tế {actual[..12]}...).");
                    }
                }

                File.Move(partPath, finalPath, overwrite: true);
                installerPath = finalPath;
                deleteInstallerOnSuccess = true;
                fileSize = received;
            }

            // Re-scan once before launching installer in case the browser is already present.
            await _browserDetector.SyncSystemBrowsersAsync(cancellationToken).ConfigureAwait(false);
            var preInstallStatus = await IsReadyAsync(profile, cancellationToken).ConfigureAwait(false);
            if (preInstallStatus.IsReady && preInstallStatus.Core is not null)
            {
                if (deleteInstallerOnSuccess)
                {
                    TryDeleteFile(installerPath);
                }

                await EnsureUserDataDirAsync(profile, cancellationToken).ConfigureAwait(false);
                progress?.Report(new BrowserDependencyProgress(entry.EngineType, BrowserDependencyStage.Completed, 0, null, 100, $"Đã sẵn sàng {entry.DisplayName}."));
                return new BrowserDependencyResult(true, preInstallStatus, preInstallStatus.Core, Message: preInstallStatus.Message);
            }

            // Execute the downloaded installer automatically when supported (Windows .exe/.msi).
            // Never run silent sudo on Linux/macOS.
            progress?.Report(new BrowserDependencyProgress(
                entry.EngineType,
                BrowserDependencyStage.Installing,
                0, null, null,
                $"Đang cài đặt {entry.DisplayName}... (vui lòng xác nhận hộp thoại UAC nếu Windows hỏi)"));

            BrowserInstallerRunResult runResult;
            try
            {
                runResult = await _installerRunner
                    .RunInstallerAsync(installerPath, entry.EngineType, _installerTimeout, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return BuildCancelled(entry.EngineType, entry.DisplayName, progress);
            }

            if (runResult.Status == BrowserInstallerStatus.UnsupportedPlatform)
            {
                var manualMsg = reusedFromCache
                    ? $"Bộ cài {entry.DisplayName} đã có sẵn tại '{installerPath}'. Vui lòng hoàn tất cài đặt trên máy rồi bấm Mở lại; app sẽ tự nhận diện trình duyệt đã cài."
                    : $"Đã tải bộ cài {entry.DisplayName} tại '{installerPath}'. Vui lòng hoàn tất cài đặt trên máy rồi bấm Mở lại; app sẽ tự nhận diện trình duyệt đã cài.";
                progress?.Report(new BrowserDependencyProgress(entry.EngineType, BrowserDependencyStage.RequiresManualInstall, fileSize, totalBytes, 100, manualMsg));
                return new BrowserDependencyResult(false, preInstallStatus, DownloadedFilePath: installerPath, RequiresManualInstall: true, Message: manualMsg);
            }

            progress?.Report(new BrowserDependencyProgress(
                entry.EngineType,
                BrowserDependencyStage.Checking,
                0, null, null,
                $"Đang kiểm tra {entry.DisplayName} sau khi cài đặt..."));

            var afterStatus = await RescanAfterInstallerAsync(profile, runResult.Status == BrowserInstallerStatus.Succeeded, cancellationToken)
                .ConfigureAwait(false);
            if (afterStatus.IsReady && afterStatus.Core is not null)
            {
                if (deleteInstallerOnSuccess)
                {
                    TryDeleteFile(installerPath);
                }

                await EnsureUserDataDirAsync(profile, cancellationToken).ConfigureAwait(false);
                progress?.Report(new BrowserDependencyProgress(entry.EngineType, BrowserDependencyStage.Completed, 0, null, 100, $"Đã cài đặt và sẵn sàng {entry.DisplayName}."));
                return new BrowserDependencyResult(true, afterStatus, afterStatus.Core, Message: $"Đã cài đặt và sẵn sàng {entry.DisplayName}.");
            }

            var failureMsg = BuildPostInstallFailureMessage(entry.DisplayName, installerPath, runResult);
            progress?.Report(new BrowserDependencyProgress(entry.EngineType, BrowserDependencyStage.RequiresManualInstall, fileSize, totalBytes, 100, failureMsg));
            return new BrowserDependencyResult(false, afterStatus, DownloadedFilePath: installerPath, RequiresManualInstall: true, Message: failureMsg);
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

    private async Task<BrowserDependencyStatus> RescanAfterInstallerAsync(
        Profile profile,
        bool allowShortPolling,
        CancellationToken cancellationToken)
    {
        try
        {
            await _browserDetector.SyncSystemBrowsersAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Continue to readiness check.
        }

        var status = await IsReadyAsync(profile, cancellationToken).ConfigureAwait(false);
        if (status.IsReady || !allowShortPolling || _postInstallRetryDelays.Count == 0)
        {
            return status;
        }

        foreach (var delay in _postInstallRetryDelays)
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                await _browserDetector.SyncSystemBrowsersAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Ignore transient scan error while installer finishes settling.
            }

            status = await IsReadyAsync(profile, cancellationToken).ConfigureAwait(false);
            if (status.IsReady)
            {
                return status;
            }
        }

        return status;
    }

    private static string BuildPostInstallFailureMessage(
        string displayName,
        string installerPath,
        BrowserInstallerRunResult runResult) => runResult.Status switch
    {
        BrowserInstallerStatus.UserCancelledUac =>
            $"Bạn đã hủy hộp thoại cấp quyền (UAC) khi cài {displayName}. File bộ cài vẫn được giữ tại '{installerPath}' (không cần tải lại). Bạn có thể bấm 'Chạy lại bộ cài', mở thư mục để cài thủ công, hoặc chọn file .exe trong Cài đặt.",
        BrowserInstallerStatus.TimedOut =>
            $"Quá thời gian chờ bộ cài {displayName} hoàn tất. File bộ cài vẫn được giữ tại '{installerPath}'. Nếu bộ cài đã chạy xong, hãy bấm 'Chạy lại bộ cài' để app quét lại, hoặc chọn file .exe thủ công trong Cài đặt.",
        BrowserInstallerStatus.Failed =>
            $"Bộ cài {displayName} không thể hoàn tất tự động{(string.IsNullOrWhiteSpace(runResult.ErrorMessage) ? string.Empty : $" ({runResult.ErrorMessage})")}. File bộ cài vẫn được giữ tại '{installerPath}' (không cần tải lại). Hãy bấm 'Mở thư mục chứa bộ cài' để cài thủ công, 'Chạy lại bộ cài', hoặc chọn file .exe trong Cài đặt.",
        _ =>
            $"Bộ cài {displayName} đã chạy xong nhưng app chưa tự tìm thấy file thực thi. File bộ cài vẫn được giữ tại '{installerPath}'. Hãy bấm 'Mở thư mục chứa bộ cài' để kiểm tra hoặc chọn file .exe thủ công trong Cài đặt.",
    };

    private async Task<BrowserCore?> TryRecoverOrphanCoreForEngineAsync(
        IReadOnlyList<BrowserCore> existingCores,
        BrowserEngineType engineType,
        CancellationToken cancellationToken)
    {
        var coresDir = _coreManagerOptions?.CoresDirectory;
        if (string.IsNullOrWhiteSpace(coresDir))
        {
            coresDir = _coreManager.CoresDirectory;
        }

        if (string.IsNullOrWhiteSpace(coresDir))
        {
            return null;
        }

        var matches = BrowserDownloadCacheHelper.FindCoreDirectoryMatches(coresDir, engineType, _fileSystemProbe);
        if (matches.Count == 0)
        {
            return null;
        }

        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var best = matches[0];
        _fileSystemProbe.EnsureExecutable(best.ExecutablePath);
        EnsureSiblingHelpersExecutable(best.ExecutablePath);

        if (!_fileSystemProbe.FileExists(best.ExecutablePath) || !_fileSystemProbe.IsExecutable(best.ExecutablePath))
        {
            return null;
        }

        var existing = existingCores.FirstOrDefault(c =>
            !c.IsSystemBrowser &&
            c.EngineType == engineType &&
            ((!string.IsNullOrWhiteSpace(c.InstallDirectory) &&
              string.Equals(Path.GetFullPath(c.InstallDirectory), best.InstallDirectory, pathComparison)) ||
             string.Equals(Path.GetFullPath(c.ExecutablePath), best.ExecutablePath, pathComparison)));

        if (existing is not null)
        {
            existing.ExecutablePath = best.ExecutablePath;
            existing.InstallDirectory = best.InstallDirectory;
            existing.IsInstalled = true;
            await _coreRepository.UpdateAsync(existing, cancellationToken).ConfigureAwait(false);
            return existing;
        }

        var hasDefault = existingCores.Any(c =>
            c.EngineType == engineType &&
            c.IsInstalled &&
            c.IsDefault &&
            !string.IsNullOrWhiteSpace(c.ExecutablePath) &&
            _fileSystemProbe.FileExists(c.ExecutablePath));

        return await _coreRepository.CreateAsync(new BrowserCore
        {
            Name = BrowserCoreAvailabilityMessages.GetEngineDisplayName(engineType),
            EngineType = engineType,
            Version = best.Version,
            ExecutablePath = best.ExecutablePath,
            InstallDirectory = best.InstallDirectory,
            IsSystemBrowser = false,
            IsDefault = !hasDefault,
            IsInstalled = true,
        }, cancellationToken).ConfigureAwait(false);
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
