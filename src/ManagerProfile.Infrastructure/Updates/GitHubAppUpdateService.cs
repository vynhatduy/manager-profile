using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Versioning;
using ManagerProfile.Infrastructure.Browsers;

namespace ManagerProfile.Infrastructure.Updates;

/// <summary>
/// Checks GitHub Releases API, downloads update packages with streaming progress and SHA-256 verification,
/// and prepares safe platform-specific update application without touching user data directories.
/// </summary>
public sealed partial class GitHubAppUpdateService : IAppUpdateService
{
    internal const string ChecksumMismatchErrorMessage = "Xác minh SHA-256 thất bại, tệp tải về không toàn vẹn.";

    private const int DownloadBufferSize = 81920;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ProgressReportInterval = TimeSpan.FromMilliseconds(100);

    private readonly HttpClient _httpClient;
    private readonly IAppSettingsRepository? _settingsRepository;
    private readonly string _currentVersion;
    private readonly string _updatesRootDirectory;
    private readonly IAppUpdateEnvironmentProbe _env;
    private readonly CoreArchiveExtractor _archiveExtractor;

    public GitHubAppUpdateService(
        HttpClient httpClient,
        IAppSettingsRepository? settingsRepository = null,
        string? currentVersion = null,
        string? updatesRootDirectory = null,
        IAppUpdateEnvironmentProbe? environmentProbe = null,
        CoreArchiveExtractor? archiveExtractor = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;
        _settingsRepository = settingsRepository;
        var normalizedCurrent = AppVersionComparer.Normalize(currentVersion ?? ReadAssemblyVersion());
        _currentVersion = string.IsNullOrWhiteSpace(normalizedCurrent) ? "1.0.0" : normalizedCurrent;
        _updatesRootDirectory = string.IsNullOrWhiteSpace(updatesRootDirectory)
            ? GetDefaultUpdatesDirectory()
            : Path.GetFullPath(updatesRootDirectory.Trim());
        _env = environmentProbe ?? new SystemAppUpdateEnvironmentProbe();
        _archiveExtractor = archiveExtractor ?? new CoreArchiveExtractor();
    }

    public static string GetDefaultUpdatesDirectory()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = AppContext.BaseDirectory;
        }

        return Path.GetFullPath(Path.Combine(baseDir, "ManagerProfile", "updates"));
    }

    public string GetCurrentVersion() => _currentVersion;

    public async Task<AppUpdateCheckResult> CheckForUpdateAsync(
        bool ignoreSkippedVersion = false,
        CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var feedUrl = await ResolveFeedUrlAsync(ct).ConfigureAwait(false);
        var includePrerelease = await ReadBoolSettingAsync(UpdateSettings.IncludePrereleaseSettingKey, fallback: false, ct)
            .ConfigureAwait(false);
        var skippedVersion = ignoreSkippedVersion
            ? null
            : await SafeGetSettingAsync(UpdateSettings.SkippedVersionSettingKey, ct).ConfigureAwait(false);

        if (!TryValidateHttpUrl(feedUrl, out var feedUri))
        {
            await SaveLastCheckedUtcAsync(now, ct).ConfigureAwait(false);
            return CheckFailure($"URL nguồn cập nhật không hợp lệ: '{feedUrl}'.", now);
        }

        feedUri = AdjustFeedUriForPrerelease(feedUri, includePrerelease);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(RequestTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, feedUri);
            request.Headers.TryAddWithoutValidation("User-Agent", $"ManagerProfile/{_currentVersion}");
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            await SaveLastCheckedUtcAsync(now, ct).ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return CheckFailure("Đã vượt giới hạn gọi GitHub API (rate-limit). Vui lòng thử lại sau.", now);
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return CheckFailure("Chưa tìm thấy bản phát hành nào trên nguồn cập nhật.", now);
            }

            if (!response.IsSuccessStatusCode)
            {
                return CheckFailure($"GitHub API trả về mã HTTP {(int)response.StatusCode}.", now);
            }

            var json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var selectedRelease = SelectReleaseElement(doc.RootElement, includePrerelease);
            if (selectedRelease is null)
            {
                return CheckFailure("Không tìm thấy bản phát hành phù hợp trong dữ liệu phản hồi.", now);
            }

            var root = selectedRelease.Value;
            var tagName = GetStringProperty(root, "tag_name");
            if (string.IsNullOrWhiteSpace(tagName))
            {
                return CheckFailure("Phản hồi GitHub Releases thiếu trường 'tag_name'.", now);
            }

            var latestVersion = AppVersionComparer.Normalize(tagName);
            if (string.IsNullOrWhiteSpace(latestVersion))
            {
                latestVersion = tagName.Trim();
            }

            var releaseName = GetStringProperty(root, "name");
            if (string.IsNullOrWhiteSpace(releaseName))
            {
                releaseName = $"ManagerProfile {tagName}";
            }

            var releaseNotes = GetStringProperty(root, "body") ?? string.Empty;
            var releasePageUrl = GetStringProperty(root, "html_url") ?? string.Empty;
            DateTimeOffset? publishedAtUtc = null;
            var publishedRaw = GetStringProperty(root, "published_at");
            if (!string.IsNullOrWhiteSpace(publishedRaw) &&
                DateTimeOffset.TryParse(publishedRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedDate))
            {
                publishedAtUtc = parsedDate.ToUniversalTime();
            }

            var assets = ParseAssets(root);
            var selectedAsset = PickAsset(assets);
            string? expectedSha256 = null;

            if (selectedAsset is not null)
            {
                var checksumsAsset = assets.FirstOrDefault(a =>
                    string.Equals(a.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
                if (checksumsAsset is not null && TryValidateHttpUrl(checksumsAsset.DownloadUrl, out var checksumsUri))
                {
                    expectedSha256 = await TryFetchExpectedSha256Async(checksumsUri, selectedAsset.Asset.Name, timeoutCts.Token)
                        .ConfigureAwait(false);
                }
            }

            var isUpdateAvailable = AppVersionComparer.IsNewer(latestVersion, _currentVersion);
            var isSkipped = isUpdateAvailable &&
                            !ignoreSkippedVersion &&
                            !string.IsNullOrWhiteSpace(skippedVersion) &&
                            AppVersionComparer.IsSameVersion(skippedVersion, latestVersion);

            var info = new AppUpdateInfo(
                CurrentVersion: _currentVersion,
                LatestVersion: latestVersion,
                TagName: tagName,
                ReleaseName: releaseName,
                ReleaseNotes: releaseNotes,
                ReleasePageUrl: releasePageUrl,
                PublishedAtUtc: publishedAtUtc,
                AssetName: selectedAsset?.Asset.Name,
                DownloadUrl: selectedAsset?.Asset.DownloadUrl,
                AssetSizeBytes: selectedAsset?.Asset.SizeBytes ?? 0L,
                ExpectedSha256: expectedSha256,
                PackageKind: selectedAsset?.PackageKind,
                IsUpdateAvailable: isUpdateAvailable);

            return new AppUpdateCheckResult(
                Succeeded: true,
                UpdateInfo: info,
                IsSkipped: isSkipped,
                ErrorMessage: null,
                CheckedAtUtc: now);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await SaveLastCheckedUtcAsync(now, CancellationToken.None).ConfigureAwait(false);
            return CheckFailure("Đã hủy kiểm tra cập nhật.", now);
        }
        catch (OperationCanceledException)
        {
            await SaveLastCheckedUtcAsync(now, CancellationToken.None).ConfigureAwait(false);
            return CheckFailure("Quá thời gian chờ kết nối GitHub Releases (15s).", now);
        }
        catch (HttpRequestException ex)
        {
            await SaveLastCheckedUtcAsync(now, CancellationToken.None).ConfigureAwait(false);
            return CheckFailure($"Không thể kết nối GitHub Releases: {ex.Message}", now);
        }
        catch (JsonException ex)
        {
            await SaveLastCheckedUtcAsync(now, CancellationToken.None).ConfigureAwait(false);
            return CheckFailure($"Dữ liệu phản hồi GitHub Releases không hợp lệ: {ex.Message}", now);
        }
        catch (Exception ex)
        {
            await SaveLastCheckedUtcAsync(now, CancellationToken.None).ConfigureAwait(false);
            return CheckFailure($"Lỗi kiểm tra cập nhật: {ex.Message}", now);
        }
    }

    public async Task<AppUpdateDownloadResult> DownloadUpdateAsync(
        AppUpdateInfo updateInfo,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(updateInfo);

        if (string.IsNullOrWhiteSpace(updateInfo.AssetName) || string.IsNullOrWhiteSpace(updateInfo.DownloadUrl))
        {
            progress?.Report(new AppUpdateDownloadProgress(0, 0, 0, 0, AppUpdateDownloadStage.Failed));
            return new AppUpdateDownloadResult(
                Succeeded: false,
                WasCancelled: false,
                DownloadedFilePath: null,
                VerifiedSha256: null,
                ErrorMessage: "Bản phát hành không có gói cài đặt phù hợp với hệ điều hành hiện tại.");
        }

        if (!TryValidateHttpUrl(updateInfo.DownloadUrl, out var downloadUri))
        {
            progress?.Report(new AppUpdateDownloadProgress(0, 0, 0, 0, AppUpdateDownloadStage.Failed));
            return new AppUpdateDownloadResult(
                Succeeded: false,
                WasCancelled: false,
                DownloadedFilePath: null,
                VerifiedSha256: null,
                ErrorMessage: "URL tải gói cập nhật không hợp lệ.");
        }

        var safeAssetName = Path.GetFileName(updateInfo.AssetName.Trim());
        if (string.IsNullOrWhiteSpace(safeAssetName) || safeAssetName is "." or "..")
        {
            progress?.Report(new AppUpdateDownloadProgress(0, 0, 0, 0, AppUpdateDownloadStage.Failed));
            return new AppUpdateDownloadResult(
                Succeeded: false,
                WasCancelled: false,
                DownloadedFilePath: null,
                VerifiedSha256: null,
                ErrorMessage: "Tên tệp gói cập nhật không hợp lệ.");
        }

        var versionDirName = AppVersionComparer.SanitizeForPath(updateInfo.LatestVersion);
        var versionDirectory = Path.GetFullPath(Path.Combine(_updatesRootDirectory, versionDirName));
        var targetPath = Path.GetFullPath(Path.Combine(versionDirectory, safeAssetName));
        var rootTrimmed = Path.GetFullPath(_updatesRootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!CorePathSafety.IsPathInsideDirectory(targetPath, rootTrimmed))
        {
            progress?.Report(new AppUpdateDownloadProgress(0, 0, 0, 0, AppUpdateDownloadStage.Failed));
            return new AppUpdateDownloadResult(
                Succeeded: false,
                WasCancelled: false,
                DownloadedFilePath: null,
                VerifiedSha256: null,
                ErrorMessage: "Đường dẫn lưu bản cập nhật không hợp lệ.");
        }

        Directory.CreateDirectory(versionDirectory);

        // Reuse already downloaded verified package if present and intact.
        if (File.Exists(targetPath))
        {
            try
            {
                var existingLength = new FileInfo(targetPath).Length;
                var existingHash = await ComputeSha256Async(targetPath, ct).ConfigureAwait(false);
                var hasExpected = !string.IsNullOrWhiteSpace(updateInfo.ExpectedSha256);
                var expectedNormalized = NormalizeHexHash(updateInfo.ExpectedSha256);

                var canReuse = hasExpected
                    ? expectedNormalized is not null && string.Equals(existingHash, expectedNormalized, StringComparison.OrdinalIgnoreCase)
                    : updateInfo.AssetSizeBytes > 0 && existingLength == updateInfo.AssetSizeBytes;

                if (canReuse)
                {
                    progress?.Report(new AppUpdateDownloadProgress(
                        existingLength,
                        existingLength,
                        100d,
                        0d,
                        AppUpdateDownloadStage.Ready));
                    return new AppUpdateDownloadResult(
                        Succeeded: true,
                        WasCancelled: false,
                        DownloadedFilePath: targetPath,
                        VerifiedSha256: existingHash,
                        ErrorMessage: null);
                }

                DeleteFileQuietly(targetPath);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                progress?.Report(new AppUpdateDownloadProgress(0, updateInfo.AssetSizeBytes, 0, 0, AppUpdateDownloadStage.Cancelled));
                return new AppUpdateDownloadResult(false, true, null, null, "Đã hủy tải bản cập nhật.");
            }
            catch
            {
                DeleteFileQuietly(targetPath);
            }
        }

        var partPath = $"{targetPath}.part";
        DeleteFileQuietly(partPath);
        long bytesDownloaded = 0;
        long totalBytes = Math.Max(0, updateInfo.AssetSizeBytes);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, downloadUri);
            request.Headers.TryAddWithoutValidation("User-Agent", $"ManagerProfile/{_currentVersion}");

            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                progress?.Report(new AppUpdateDownloadProgress(0, totalBytes, 0, 0, AppUpdateDownloadStage.Failed));
                return new AppUpdateDownloadResult(
                    Succeeded: false,
                    WasCancelled: false,
                    DownloadedFilePath: null,
                    VerifiedSha256: null,
                    ErrorMessage: $"Không tải được bản cập nhật (HTTP {(int)response.StatusCode}).");
            }

            if (response.Content.Headers.ContentLength is { } contentLen && contentLen > 0)
            {
                totalBytes = contentLen;
            }

            var stopwatch = Stopwatch.StartNew();
            var lastReportAt = TimeSpan.Zero;
            var buffer = new byte[DownloadBufferSize];

            await using (var remoteStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, DownloadBufferSize, useAsync: true))
            {
                int read;
                while ((read = await remoteStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    bytesDownloaded += read;

                    var elapsed = stopwatch.Elapsed;
                    if (progress is not null && (elapsed - lastReportAt >= ProgressReportInterval || bytesDownloaded == read))
                    {
                        lastReportAt = elapsed;
                        ReportDownloading(progress, bytesDownloaded, totalBytes, elapsed.TotalSeconds);
                    }
                }

                await fileStream.FlushAsync(ct).ConfigureAwait(false);
            }

            ReportDownloading(progress, bytesDownloaded, totalBytes > 0 ? totalBytes : bytesDownloaded, stopwatch.Elapsed.TotalSeconds);

            var verifyTotal = totalBytes > 0 ? totalBytes : bytesDownloaded;
            progress?.Report(new AppUpdateDownloadProgress(
                bytesDownloaded,
                verifyTotal,
                ComputePercentage(bytesDownloaded, verifyTotal),
                0d,
                AppUpdateDownloadStage.VerifyingChecksum));

            var actualSha256 = await ComputeSha256Async(partPath, ct).ConfigureAwait(false);
            var hasExpected = !string.IsNullOrWhiteSpace(updateInfo.ExpectedSha256);
            var expectedSha256 = NormalizeHexHash(updateInfo.ExpectedSha256);

            if (hasExpected && (expectedSha256 is null || !string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase)))
            {
                DeleteFileQuietly(partPath);
                progress?.Report(new AppUpdateDownloadProgress(bytesDownloaded, verifyTotal, 0, 0, AppUpdateDownloadStage.Failed));
                return new AppUpdateDownloadResult(
                    Succeeded: false,
                    WasCancelled: false,
                    DownloadedFilePath: null,
                    VerifiedSha256: null,
                    ErrorMessage: ChecksumMismatchErrorMessage);
            }

            File.Move(partPath, targetPath, overwrite: true);
            progress?.Report(new AppUpdateDownloadProgress(
                bytesDownloaded,
                bytesDownloaded,
                100d,
                0d,
                AppUpdateDownloadStage.Ready));

            return new AppUpdateDownloadResult(
                Succeeded: true,
                WasCancelled: false,
                DownloadedFilePath: targetPath,
                VerifiedSha256: actualSha256,
                ErrorMessage: null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            DeleteFileQuietly(partPath);
            progress?.Report(new AppUpdateDownloadProgress(bytesDownloaded, totalBytes, ComputePercentage(bytesDownloaded, totalBytes), 0, AppUpdateDownloadStage.Cancelled));
            return new AppUpdateDownloadResult(
                Succeeded: false,
                WasCancelled: true,
                DownloadedFilePath: null,
                VerifiedSha256: null,
                ErrorMessage: "Đã hủy tải bản cập nhật.");
        }
        catch (Exception ex)
        {
            DeleteFileQuietly(partPath);
            progress?.Report(new AppUpdateDownloadProgress(bytesDownloaded, totalBytes, ComputePercentage(bytesDownloaded, totalBytes), 0, AppUpdateDownloadStage.Failed));
            return new AppUpdateDownloadResult(
                Succeeded: false,
                WasCancelled: false,
                DownloadedFilePath: null,
                VerifiedSha256: null,
                ErrorMessage: $"Lỗi tải bản cập nhật: {ex.Message}");
        }
    }

    public async Task<AppUpdateApplyResult> PrepareAndLaunchUpdateAsync(
        AppUpdateInfo updateInfo,
        string downloadedFilePath,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(updateInfo);

        if (string.IsNullOrWhiteSpace(downloadedFilePath))
        {
            return new AppUpdateApplyResult(false, false, string.Empty, "Đường dẫn tệp cập nhật trống.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(downloadedFilePath.Trim());
        }
        catch (Exception ex)
        {
            return new AppUpdateApplyResult(false, false, string.Empty, $"Đường dẫn tệp cập nhật không hợp lệ: {ex.Message}");
        }

        if (!File.Exists(fullPath))
        {
            return new AppUpdateApplyResult(false, false, string.Empty, $"Không tìm thấy tệp cập nhật tại '{fullPath}'.");
        }

        var fileInfo = new FileInfo(fullPath);
        if (fileInfo.Length <= 0)
        {
            return new AppUpdateApplyResult(false, false, string.Empty, "Tệp cập nhật rỗng hoặc bị lỗi.");
        }

        // Re-verify SHA-256 right before applying to guard against tampering between download and install.
        var hasExpected = !string.IsNullOrWhiteSpace(updateInfo.ExpectedSha256);
        if (hasExpected)
        {
            var expectedSha256 = NormalizeHexHash(updateInfo.ExpectedSha256);
            var actualSha256 = await ComputeSha256Async(fullPath, ct).ConfigureAwait(false);
            if (expectedSha256 is null || !string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                return new AppUpdateApplyResult(false, false, string.Empty, ChecksumMismatchErrorMessage);
            }
        }

        var kind = updateInfo.PackageKind ?? InferPackageKind(fullPath);
        return kind switch
        {
            AppUpdatePackageKind.WindowsSetupExe => LaunchWindowsSetup(fullPath),
            AppUpdatePackageKind.LinuxAppImage => await PrepareAndLaunchLinuxAppImageAsync(fullPath, ct).ConfigureAwait(false),
            AppUpdatePackageKind.LinuxTarGz => await PrepareArchiveUpdateAsync(fullPath, CoreArchiveFormat.TarGz, isWindows: false, ct).ConfigureAwait(false),
            AppUpdatePackageKind.WindowsPortableZip => await PrepareArchiveUpdateAsync(fullPath, CoreArchiveFormat.Zip, isWindows: true, ct).ConfigureAwait(false),
            _ => new AppUpdateApplyResult(
                Succeeded: false,
                RequiresAppShutdown: false,
                ActionSummary: string.Empty,
                ErrorMessage: "Không nhận diện được định dạng gói cập nhật."),
        };
    }

    public async Task SkipVersionAsync(string version, CancellationToken ct = default)
    {
        if (_settingsRepository is null)
        {
            return;
        }

        var normalized = AppVersionComparer.Normalize(version);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return;
        }

        await _settingsRepository
            .SetAsync(UpdateSettings.SkippedVersionSettingKey, normalized, ct)
            .ConfigureAwait(false);
    }

    internal static string? ParseSha256FromSums(string content, string assetName)
    {
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(assetName))
        {
            return null;
        }

        var targetName = Path.GetFileName(assetName.Trim());
        var lines = content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var line in lines)
        {
            if (line.StartsWith('#'))
            {
                continue;
            }

            var match = Sha256LineRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var rawFile = match.Groups["file"].Value.Trim();
            while (rawFile.StartsWith("./", StringComparison.Ordinal) || rawFile.StartsWith(".\\", StringComparison.Ordinal))
            {
                rawFile = rawFile[2..];
            }

            var candidateName = Path.GetFileName(rawFile);
            if (string.Equals(candidateName, targetName, StringComparison.OrdinalIgnoreCase))
            {
                return match.Groups["hash"].Value.ToLowerInvariant();
            }
        }

        return null;
    }

    internal static string BuildLinuxAppImageUpdateScript(
        int currentProcessId,
        string targetAppImagePath,
        string newAppImagePath,
        string? logFilePath = null)
    {
        var backupPath = $"{targetAppImagePath}.bak";
        var effectiveLog = string.IsNullOrWhiteSpace(logFilePath)
            ? Path.Combine(Path.GetDirectoryName(newAppImagePath) ?? Path.GetTempPath(), "apply-update.log")
            : logFilePath;
        return $$"""
            #!/bin/sh
            set -u
            TARGET_PID={{currentProcessId}}
            TARGET={{QuotePosix(targetAppImagePath)}}
            NEW_FILE={{QuotePosix(newAppImagePath)}}
            BACKUP={{QuotePosix(backupPath)}}
            LOG_FILE={{QuotePosix(effectiveLog)}}

            exec >>"$LOG_FILE" 2>&1
            echo "[$(date -u '+%Y-%m-%dT%H:%M:%SZ')] Starting AppImage update for PID $TARGET_PID -> $TARGET"

            i=0
            while [ "$i" -lt 80 ]; do
              if ! kill -0 "$TARGET_PID" 2>/dev/null; then
                break
              fi
              sleep 0.25
              i=$((i + 1))
            done

            if [ -f "$TARGET" ]; then
              mv -f "$TARGET" "$BACKUP" || { echo "Backup failed"; exit 1; }
            fi

            if ! (mv -f "$NEW_FILE" "$TARGET" 2>/dev/null || (cp -f "$NEW_FILE" "$TARGET" && rm -f "$NEW_FILE")); then
              echo "Replace failed, restoring backup"
              if [ -f "$BACKUP" ]; then
                mv -f "$BACKUP" "$TARGET" 2>/dev/null || true
              fi
              exit 1
            fi

            chmod +x "$TARGET" 2>/dev/null || true
            unset APPIMAGE APPDIR ARGV0 OWD
            echo "[$(date -u '+%Y-%m-%dT%H:%M:%SZ')] Launching updated AppImage: $TARGET"
            nohup "$TARGET" >/dev/null 2>&1 &
            """.ReplaceLineEndings("\n") + "\n";
    }

    internal static string BuildLinuxPortableUpdateScript(
        int currentProcessId,
        string targetAppDir,
        string desktopSourceDir,
        string? nodeTargetDir,
        string? nodeSourceDir,
        string? launchScriptPath,
        string logFilePath)
    {
        var desktopExe = Path.Combine(targetAppDir, "ManagerProfile.Desktop");
        var nodeBlock = !string.IsNullOrWhiteSpace(nodeTargetDir) && !string.IsNullOrWhiteSpace(nodeSourceDir)
            ? $"""

            NODE_TARGET={QuotePosix(nodeTargetDir)}
            NODE_SOURCE={QuotePosix(nodeSourceDir)}
            if [ -d "$NODE_SOURCE" ]; then
              mkdir -p "$NODE_TARGET"
              copy_tree_safe "$NODE_SOURCE" "$NODE_TARGET"
              chmod +x "$NODE_TARGET/ManagerProfile.Node" 2>/dev/null || true
            fi
            """
            : string.Empty;
        var launchBlock = !string.IsNullOrWhiteSpace(launchScriptPath)
            ? $"""
            LAUNCH_SCRIPT={QuotePosix(launchScriptPath)}
            if [ -f "$LAUNCH_SCRIPT" ]; then
              chmod +x "$LAUNCH_SCRIPT" 2>/dev/null || true
              echo "[$(date -u '+%Y-%m-%dT%H:%M:%SZ')] Launching via script: $LAUNCH_SCRIPT"
              nohup "$LAUNCH_SCRIPT" >/dev/null 2>&1 &
            elif [ -f "$DESKTOP_EXE" ]; then
              echo "[$(date -u '+%Y-%m-%dT%H:%M:%SZ')] Launching binary: $DESKTOP_EXE"
              nohup "$DESKTOP_EXE" >/dev/null 2>&1 &
            fi
            """
            : $"""
            if [ -f "$DESKTOP_EXE" ]; then
              echo "[$(date -u '+%Y-%m-%dT%H:%M:%SZ')] Launching binary: $DESKTOP_EXE"
              nohup "$DESKTOP_EXE" >/dev/null 2>&1 &
            fi
            """;

        return $$"""
            #!/bin/sh
            set -u
            TARGET_PID={{currentProcessId}}
            DESKTOP_TARGET={{QuotePosix(targetAppDir)}}
            DESKTOP_SOURCE={{QuotePosix(desktopSourceDir)}}
            DESKTOP_EXE={{QuotePosix(desktopExe)}}
            LOG_FILE={{QuotePosix(logFilePath)}}

            exec >>"$LOG_FILE" 2>&1
            echo "[$(date -u '+%Y-%m-%dT%H:%M:%SZ')] Starting portable update for PID $TARGET_PID -> $DESKTOP_TARGET"

            i=0
            while [ "$i" -lt 80 ]; do
              if ! kill -0 "$TARGET_PID" 2>/dev/null; then
                break
              fi
              sleep 0.25
              i=$((i + 1))
            done

            copy_tree_safe() {
              src="$1"
              dst="$2"
              mkdir -p "$dst"
              for entry in "$src"/* "$src"/.[!.]* "$src"/..?*; do
                [ -e "$entry" ] || [ -L "$entry" ] || continue
                name=$(basename "$entry")
                case "$name" in
                  profiles|phones|updates|database.db|database.db-wal|database.db-shm|manager_profile.db|manager_profile.db-wal|manager_profile.db-shm|.secret.key|apply-update.sh|apply-update.log)
                    continue
                    ;;
                esac
                cp -af "$entry" "$dst/" || echo "WARN: failed copying $entry"
              done
            }

            if [ -d "$DESKTOP_SOURCE" ]; then
              copy_tree_safe "$DESKTOP_SOURCE" "$DESKTOP_TARGET"
              chmod +x "$DESKTOP_EXE" 2>/dev/null || true
            else
              echo "ERROR: missing desktop source directory: $DESKTOP_SOURCE"
              exit 1
            fi
            {{nodeBlock}}
            {{launchBlock}}
            """.ReplaceLineEndings("\n") + "\n";
    }

    internal static string BuildWindowsPortableUpdateScript(
        int currentProcessId,
        string targetAppDir,
        string desktopSourceDir,
        string? nodeTargetDir,
        string? nodeSourceDir,
        string logFilePath)
    {
        var desktopExe = Path.Combine(targetAppDir, "ManagerProfile.Desktop.exe");
        var nodeBlock = !string.IsNullOrWhiteSpace(nodeTargetDir) && !string.IsNullOrWhiteSpace(nodeSourceDir)
            ? $"""

            if exist "{nodeSourceDir}" (
              if not exist "{nodeTargetDir}" mkdir "{nodeTargetDir}"
              robocopy "{nodeSourceDir}" "{nodeTargetDir}" /E /IS /IT /R:5 /W:1 /XD profiles phones updates /XF database.db database.db-wal database.db-shm manager_profile.db manager_profile.db-wal manager_profile.db-shm .secret.key apply-update.cmd apply-update.log >> "{logFilePath}" 2>&1
            )
            """
            : string.Empty;

        return $"""
            @echo off
            setlocal enabledelayedexpansion
            set TARGET_PID={currentProcessId}
            set /a TRIES=0
            echo Starting portable update for PID %TARGET_PID% >> "{logFilePath}"

            :waitloop
            tasklist /FI "PID eq %TARGET_PID%" 2>NUL | find /I "%TARGET_PID%" >NUL
            if not errorlevel 1 (
              set /a TRIES+=1
              if !TRIES! GEQ 20 goto donewait
              ping -n 2 127.0.0.1 >NUL
              goto waitloop
            )
            :donewait

            if exist "{desktopSourceDir}" (
              if not exist "{targetAppDir}" mkdir "{targetAppDir}"
              robocopy "{desktopSourceDir}" "{targetAppDir}" /E /IS /IT /R:5 /W:1 /XD profiles phones updates /XF database.db database.db-wal database.db-shm manager_profile.db manager_profile.db-wal manager_profile.db-shm .secret.key apply-update.cmd apply-update.log >> "{logFilePath}" 2>&1
              if errorlevel 8 (
                echo ERROR: robocopy failed with exit code !ERRORLEVEL! >> "{logFilePath}"
                exit /b 1
              )
            ) else (
              echo ERROR: missing desktop source directory "{desktopSourceDir}" >> "{logFilePath}"
              exit /b 1
            )
            {nodeBlock}

            if exist "{desktopExe}" (
              echo Launching "{desktopExe}" >> "{logFilePath}"
              start "" "{desktopExe}"
            )
            """.ReplaceLineEndings("\r\n") + "\r\n";
    }

    private AppUpdateApplyResult LaunchWindowsSetup(string installerPath)
    {
        var started = _env.StartDetachedProcess(installerPath, [], useShellExecute: true);
        if (!started)
        {
            return new AppUpdateApplyResult(
                Succeeded: false,
                RequiresAppShutdown: false,
                ActionSummary: string.Empty,
                ErrorMessage: $"Không thể khởi chạy bộ cài đặt tại '{installerPath}'.");
        }

        return new AppUpdateApplyResult(
            Succeeded: true,
            RequiresAppShutdown: true,
            ActionSummary: "Đã khởi chạy bộ cài đặt. Ứng dụng sẽ đóng sạch để hoàn tất nâng cấp.",
            ErrorMessage: null);
    }

    private async Task<AppUpdateApplyResult> PrepareAndLaunchLinuxAppImageAsync(string newAppImagePath, CancellationToken ct)
    {
        _env.MakeExecutable(newAppImagePath);

        var targetAppImage = _env.GetEnvironmentVariable("APPIMAGE")?.Trim();
        if (string.IsNullOrWhiteSpace(targetAppImage) || !_env.FileExists(targetAppImage))
        {
            return new AppUpdateApplyResult(
                Succeeded: true,
                RequiresAppShutdown: false,
                ActionSummary: $"Đã sẵn sàng tệp AppImage mới (đã cấp quyền thực thi) tại '{newAppImagePath}'. Vui lòng mở thư mục tải về để thay thế thủ công.",
                ErrorMessage: null);
        }

        var fullTarget = Path.GetFullPath(targetAppImage);
        var targetDir = Path.GetDirectoryName(fullTarget);
        if (string.IsNullOrWhiteSpace(targetDir) || !_env.IsDirectoryWritable(targetDir))
        {
            return new AppUpdateApplyResult(
                Succeeded: true,
                RequiresAppShutdown: false,
                ActionSummary: $"Thư mục chứa AppImage hiện tại ('{targetDir}') chỉ có quyền đọc. Gói mới đã xác minh nằm tại '{newAppImagePath}' — vui lòng mở thư mục tải về và thay thế thủ công.",
                ErrorMessage: null);
        }

        var scriptDir = Path.GetDirectoryName(newAppImagePath) ?? _updatesRootDirectory;
        var scriptPath = Path.Combine(scriptDir, "apply-update.sh");
        var logPath = Path.Combine(scriptDir, "apply-update.log");
        var scriptContent = BuildLinuxAppImageUpdateScript(_env.CurrentProcessId, fullTarget, newAppImagePath, logPath);
        await File.WriteAllTextAsync(scriptPath, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct)
            .ConfigureAwait(false);
        _env.MakeExecutable(scriptPath);

        if (!LaunchLinuxDetachedScript(scriptPath, logPath))
        {
            return new AppUpdateApplyResult(
                Succeeded: false,
                RequiresAppShutdown: false,
                ActionSummary: string.Empty,
                ErrorMessage: "Không thể khởi chạy kịch bản áp dụng cập nhật AppImage.");
        }

        return new AppUpdateApplyResult(
            Succeeded: true,
            RequiresAppShutdown: true,
            ActionSummary: "Đã chuẩn bị cập nhật AppImage. Ứng dụng sẽ đóng sạch, sao lưu bản cũ (.bak) và tự khởi động lại bản mới.",
            ErrorMessage: null);
    }

    private async Task<AppUpdateApplyResult> PrepareArchiveUpdateAsync(
        string archivePath,
        CoreArchiveFormat format,
        bool isWindows,
        CancellationToken ct)
    {
        var packageDir = Path.GetDirectoryName(archivePath) ?? _updatesRootDirectory;
        var stagingDir = Path.Combine(packageDir, "staging");

        try
        {
            if (Directory.Exists(stagingDir))
            {
                Directory.Delete(stagingDir, recursive: true);
            }

            Directory.CreateDirectory(stagingDir);
        }
        catch (Exception ex)
        {
            return new AppUpdateApplyResult(
                Succeeded: false,
                RequiresAppShutdown: false,
                ActionSummary: string.Empty,
                ErrorMessage: $"Không thể tạo thư mục giải nén tạm: {ex.Message}");
        }

        string contentRoot;
        try
        {
            contentRoot = await _archiveExtractor
                .ExtractAsync(archivePath, format, stagingDir, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new AppUpdateApplyResult(
                Succeeded: false,
                RequiresAppShutdown: false,
                ActionSummary: string.Empty,
                ErrorMessage: $"Giải nén gói cập nhật thất bại: {ex.Message}");
        }

        var sourceLayout = ResolveArchiveSourceLayout(contentRoot, isWindows);
        if (sourceLayout is null)
        {
            return new AppUpdateApplyResult(
                Succeeded: true,
                RequiresAppShutdown: false,
                ActionSummary: $"Đã giải nén bản cập nhật vào '{contentRoot}' nhưng không nhận diện được tệp thực thi chính. Vui lòng mở thư mục tải về để kiểm tra thủ công.",
                ErrorMessage: null);
        }

        var targetAppDir = Path.GetFullPath(_env.BaseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(targetAppDir) || !_env.IsDirectoryWritable(targetAppDir))
        {
            return new AppUpdateApplyResult(
                Succeeded: true,
                RequiresAppShutdown: false,
                ActionSummary: $"Thư mục cài đặt hiện tại ('{targetAppDir}') chỉ có quyền đọc nên không thể tự ghi đè. Bản mới đã được xác minh và giải nén tại '{contentRoot}' — vui lòng mở thư mục tải về để thay thế thủ công.",
                ErrorMessage: null);
        }

        string? nodeTargetDir = null;
        string? launchScriptPath = null;
        if (string.Equals(Path.GetFileName(targetAppDir), "desktop", StringComparison.OrdinalIgnoreCase))
        {
            var installParent = Directory.GetParent(targetAppDir)?.FullName;
            if (!string.IsNullOrWhiteSpace(installParent))
            {
                if (!string.IsNullOrWhiteSpace(sourceLayout.NodeSourceDir) &&
                    Directory.Exists(sourceLayout.NodeSourceDir) &&
                    _env.IsDirectoryWritable(installParent))
                {
                    nodeTargetDir = Path.Combine(installParent, "node");
                }

                if (!isWindows)
                {
                    var candidateLaunch = Path.Combine(installParent, "run-manager-profile.sh");
                    if (File.Exists(candidateLaunch))
                    {
                        launchScriptPath = candidateLaunch;
                    }
                }
            }
        }

        var logPath = Path.Combine(packageDir, "apply-update.log");
        if (isWindows)
        {
            var scriptPath = Path.Combine(packageDir, "apply-update.cmd");
            var scriptContent = BuildWindowsPortableUpdateScript(
                _env.CurrentProcessId,
                targetAppDir,
                sourceLayout.DesktopSourceDir,
                nodeTargetDir,
                sourceLayout.NodeSourceDir,
                logPath);
            await File.WriteAllTextAsync(scriptPath, scriptContent, Encoding.UTF8, ct).ConfigureAwait(false);

            var started = _env.StartDetachedProcess("cmd.exe", ["/c", scriptPath], useShellExecute: false);
            if (!started)
            {
                return new AppUpdateApplyResult(
                    Succeeded: true,
                    RequiresAppShutdown: false,
                    ActionSummary: $"Đã giải nén bản cập nhật vào '{contentRoot}' nhưng không tự khởi chạy được script cập nhật. Vui lòng mở thư mục tải về để thay thế thủ công.",
                    ErrorMessage: null);
            }

            return new AppUpdateApplyResult(
                Succeeded: true,
                RequiresAppShutdown: true,
                ActionSummary: "Đã chuẩn bị áp dụng bản cập nhật portable. Ứng dụng sẽ đóng sạch và tự khởi động lại phiên bản mới.",
                ErrorMessage: null);
        }
        else
        {
            var scriptPath = Path.Combine(packageDir, "apply-update.sh");
            var scriptContent = BuildLinuxPortableUpdateScript(
                _env.CurrentProcessId,
                targetAppDir,
                sourceLayout.DesktopSourceDir,
                nodeTargetDir,
                sourceLayout.NodeSourceDir,
                launchScriptPath,
                logPath);
            await File.WriteAllTextAsync(scriptPath, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct)
                .ConfigureAwait(false);
            _env.MakeExecutable(scriptPath);

            if (!LaunchLinuxDetachedScript(scriptPath, logPath))
            {
                return new AppUpdateApplyResult(
                    Succeeded: true,
                    RequiresAppShutdown: false,
                    ActionSummary: $"Đã giải nén bản cập nhật vào '{contentRoot}' nhưng không tự khởi chạy được script cập nhật. Vui lòng mở thư mục tải về để thay thế thủ công.",
                    ErrorMessage: null);
            }

            return new AppUpdateApplyResult(
                Succeeded: true,
                RequiresAppShutdown: true,
                ActionSummary: "Đã chuẩn bị áp dụng bản cập nhật. Ứng dụng sẽ đóng sạch và tự khởi động lại phiên bản mới.",
                ErrorMessage: null);
        }
    }

    private bool LaunchLinuxDetachedScript(string scriptPath, string logPath)
    {
        var command = $"nohup /bin/sh {QuotePosix(scriptPath)} >>{QuotePosix(logPath)} 2>&1 &";
        return _env.StartDetachedProcess("/bin/sh", ["-c", command], useShellExecute: false);
    }

    internal static ArchiveSourceLayout? ResolveArchiveSourceLayout(string extractedContentRoot, bool isWindows)
    {
        var exeName = isWindows ? "ManagerProfile.Desktop.exe" : "ManagerProfile.Desktop";

        // 1. Nested release bundle layout: <root>/desktop/ManagerProfile.Desktop (+ optional <root>/node/)
        var nestedDesktop = Path.Combine(extractedContentRoot, "desktop");
        if (File.Exists(Path.Combine(nestedDesktop, exeName)))
        {
            var nestedNode = Path.Combine(extractedContentRoot, "node");
            return new ArchiveSourceLayout(
                DesktopSourceDir: nestedDesktop,
                NodeSourceDir: Directory.Exists(nestedNode) ? nestedNode : null);
        }

        // 2. Flat publish layout: <root>/ManagerProfile.Desktop
        if (File.Exists(Path.Combine(extractedContentRoot, exeName)))
        {
            return new ArchiveSourceLayout(
                DesktopSourceDir: extractedContentRoot,
                NodeSourceDir: null);
        }

        return null;
    }

    internal sealed record ArchiveSourceLayout(string DesktopSourceDir, string? NodeSourceDir);

    private async Task<string> ResolveFeedUrlAsync(CancellationToken ct)
    {
        var configuredFeed = (await SafeGetSettingAsync(UpdateSettings.FeedUrlSettingKey, ct).ConfigureAwait(false))?.Trim();
        if (!string.IsNullOrWhiteSpace(configuredFeed))
        {
            return configuredFeed;
        }

        var legacyRepo = (await SafeGetSettingAsync(UpdateSettings.LegacyGitHubRepoSettingKey, ct).ConfigureAwait(false))?.Trim();
        if (!string.IsNullOrWhiteSpace(legacyRepo) && RepoRegex().IsMatch(legacyRepo))
        {
            return $"https://api.github.com/repos/{legacyRepo}/releases/latest";
        }

        return UpdateSettings.DefaultFeedUrl;
    }

    private async Task<bool> ReadBoolSettingAsync(string key, bool fallback, CancellationToken ct)
    {
        var raw = await SafeGetSettingAsync(key, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        return string.Equals(raw.Trim(), "true", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string?> SafeGetSettingAsync(string key, CancellationToken ct)
    {
        if (_settingsRepository is null)
        {
            return null;
        }

        try
        {
            return await _settingsRepository.GetAsync(key, ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private async Task SaveLastCheckedUtcAsync(DateTimeOffset checkedAtUtc, CancellationToken ct)
    {
        if (_settingsRepository is null)
        {
            return;
        }

        try
        {
            await _settingsRepository
                .SetAsync(UpdateSettings.LastCheckedUtcSettingKey, checkedAtUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), ct)
                .ConfigureAwait(false);
        }
        catch
        {
            // Non-fatal; never fail an update check because persisting timestamp failed.
        }
    }

    private async Task<string?> TryFetchExpectedSha256Async(Uri checksumsUri, string assetName, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, checksumsUri);
            request.Headers.TryAddWithoutValidation("User-Agent", $"ManagerProfile/{_currentVersion}");

            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var content = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseSha256FromSums(content, assetName);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private SelectedAsset? PickAsset(IReadOnlyList<RawReleaseAsset> assets)
    {
        if (assets.Count == 0)
        {
            return null;
        }

        var arch = _env.Architecture;
        if (_env.IsWindows)
        {
            var rid = $"win-{arch}";
            var setup = FindAsset(assets, rid, "-setup.exe") ?? FindAsset(assets, "win-x64", "-setup.exe");
            if (setup is not null)
            {
                return new SelectedAsset(setup, AppUpdatePackageKind.WindowsSetupExe);
            }

            var portable = FindAsset(assets, rid, "-portable.zip") ?? FindAsset(assets, "win-x64", "-portable.zip");
            if (portable is not null)
            {
                return new SelectedAsset(portable, AppUpdatePackageKind.WindowsPortableZip);
            }

            return null;
        }

        if (_env.IsLinux)
        {
            var rid = $"linux-{arch}";
            var appImageEnv = _env.GetEnvironmentVariable("APPIMAGE");
            var runningAsAppImage = !string.IsNullOrWhiteSpace(appImageEnv) && _env.FileExists(appImageEnv.Trim());

            if (runningAsAppImage)
            {
                var appImage = FindAsset(assets, rid, ".AppImage") ?? FindAsset(assets, "linux-x64", ".AppImage");
                if (appImage is not null)
                {
                    return new SelectedAsset(appImage, AppUpdatePackageKind.LinuxAppImage);
                }

                var tarFallback = FindAsset(assets, rid, ".tar.gz") ?? FindAsset(assets, "linux-x64", ".tar.gz");
                return tarFallback is not null ? new SelectedAsset(tarFallback, AppUpdatePackageKind.LinuxTarGz) : null;
            }
            else
            {
                var tarGz = FindAsset(assets, rid, ".tar.gz") ?? FindAsset(assets, "linux-x64", ".tar.gz");
                if (tarGz is not null)
                {
                    return new SelectedAsset(tarGz, AppUpdatePackageKind.LinuxTarGz);
                }

                var appImageFallback = FindAsset(assets, rid, ".AppImage") ?? FindAsset(assets, "linux-x64", ".AppImage");
                return appImageFallback is not null ? new SelectedAsset(appImageFallback, AppUpdatePackageKind.LinuxAppImage) : null;
            }
        }

        return null;
    }

    private static RawReleaseAsset? FindAsset(IReadOnlyList<RawReleaseAsset> assets, string rid, string suffix) =>
        assets.FirstOrDefault(a =>
            a.Name.Contains(rid, StringComparison.OrdinalIgnoreCase) &&
            a.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

    private static JsonElement? SelectReleaseElement(JsonElement root, bool includePrerelease)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            return root;
        }

        if (root.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        JsonElement? best = null;
        string? bestTag = null;

        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (GetBoolProperty(item, "draft"))
            {
                continue;
            }

            if (!includePrerelease && GetBoolProperty(item, "prerelease"))
            {
                continue;
            }

            var tag = GetStringProperty(item, "tag_name");
            if (string.IsNullOrWhiteSpace(tag))
            {
                continue;
            }

            if (best is null || AppVersionComparer.Compare(tag, bestTag) > 0)
            {
                best = item;
                bestTag = tag;
            }
        }

        return best;
    }

    private static List<RawReleaseAsset> ParseAssets(JsonElement releaseElement)
    {
        var list = new List<RawReleaseAsset>();
        if (!releaseElement.TryGetProperty("assets", out var assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in assetsEl.EnumerateArray())
        {
            var name = GetStringProperty(item, "name");
            var downloadUrl = GetStringProperty(item, "browser_download_url");
            var size = item.TryGetProperty("size", out var sEl) && sEl.ValueKind == JsonValueKind.Number && sEl.TryGetInt64(out var parsed)
                ? parsed
                : 0L;

            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(downloadUrl))
            {
                list.Add(new RawReleaseAsset(name, downloadUrl, size));
            }
        }

        return list;
    }

    private static Uri AdjustFeedUriForPrerelease(Uri feedUri, bool includePrerelease)
    {
        if (!includePrerelease)
        {
            return feedUri;
        }

        var path = feedUri.AbsolutePath.TrimEnd('/');
        if (!path.EndsWith("/releases/latest", StringComparison.OrdinalIgnoreCase))
        {
            return feedUri;
        }

        var builder = new UriBuilder(feedUri)
        {
            Path = path[..^"/latest".Length],
        };
        return builder.Uri;
    }

    private static AppUpdatePackageKind? InferPackageKind(string filePath)
    {
        if (filePath.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)) return AppUpdatePackageKind.LinuxAppImage;
        if (filePath.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)) return AppUpdatePackageKind.LinuxTarGz;
        if (filePath.EndsWith("setup.exe", StringComparison.OrdinalIgnoreCase)) return AppUpdatePackageKind.WindowsSetupExe;
        if (filePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return AppUpdatePackageKind.WindowsPortableZip;
        return null;
    }

    private static void ReportDownloading(
        IProgress<AppUpdateDownloadProgress>? progress,
        long bytesDownloaded,
        long totalBytes,
        double elapsedSeconds)
    {
        if (progress is null)
        {
            return;
        }

        var speed = elapsedSeconds > 0.001 ? bytesDownloaded / elapsedSeconds : 0d;
        progress.Report(new AppUpdateDownloadProgress(
            BytesDownloaded: bytesDownloaded,
            TotalBytes: totalBytes,
            Percentage: ComputePercentage(bytesDownloaded, totalBytes),
            BytesPerSecond: speed,
            Stage: AppUpdateDownloadStage.Downloading));
    }

    private static double ComputePercentage(long downloaded, long total)
    {
        if (total <= 0)
        {
            return 0d;
        }

        return Math.Clamp((double)downloaded / total * 100d, 0d, 100d);
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, DownloadBufferSize, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string? NormalizeHexHash(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        return Sha256HexOnlyRegex().IsMatch(trimmed) ? trimmed.ToLowerInvariant() : null;
    }

    private static bool TryValidateHttpUrl(string? url, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    private static string? GetStringProperty(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool GetBoolProperty(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.True;

    private static string QuotePosix(string value) =>
        "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static void DeleteFileQuietly(string path)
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
            // Best-effort cleanup.
        }
    }

    private static string ReadAssemblyVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            return info;
        }

        var ver = assembly.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "1.0.0";
    }

    private static AppUpdateCheckResult CheckFailure(string message, DateTimeOffset checkedAtUtc) =>
        new(
            Succeeded: false,
            UpdateInfo: null,
            IsSkipped: false,
            ErrorMessage: message,
            CheckedAtUtc: checkedAtUtc);

    private sealed record RawReleaseAsset(string Name, string DownloadUrl, long SizeBytes);

    private sealed record SelectedAsset(RawReleaseAsset Asset, AppUpdatePackageKind PackageKind);

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")]
    private static partial Regex RepoRegex();

    [GeneratedRegex(@"^(?<hash>[0-9a-fA-F]{64})\s+\*?(?<file>.+)$")]
    private static partial Regex Sha256LineRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256HexOnlyRegex();
}
