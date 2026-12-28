using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Browsers;
using ManagerProfile.Platform.Browsers;

namespace ManagerProfile.Infrastructure.Vpn;

public sealed class SingBoxEngineManager : ISingBoxEngineManager
{
    private readonly IAppSettingsRepository _settingsRepository;
    private readonly CoreManagerOptions _coreManagerOptions;
    private readonly HttpClient _httpClient;
    private readonly IFileSystemProbe _fileSystemProbe;
    private readonly CoreArchiveExtractor _archiveExtractor;
    private readonly SemaphoreSlim _installGate = new(1, 1);

    public SingBoxEngineManager(
        IAppSettingsRepository settingsRepository,
        CoreManagerOptions coreManagerOptions,
        HttpClient httpClient,
        IFileSystemProbe? fileSystemProbe = null,
        CoreArchiveExtractor? archiveExtractor = null)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);
        ArgumentNullException.ThrowIfNull(coreManagerOptions);
        ArgumentNullException.ThrowIfNull(httpClient);

        _settingsRepository = settingsRepository;
        _coreManagerOptions = coreManagerOptions;
        _httpClient = httpClient;
        _fileSystemProbe = fileSystemProbe ?? new SystemFileSystemProbe();
        _archiveExtractor = archiveExtractor ?? new CoreArchiveExtractor(_fileSystemProbe);
    }

    public string PinnedVersion => VpnSafetySettings.PinnedSingBoxVersion;

    public string GetCurrentRuntimeId()
    {
        if (OperatingSystem.IsWindows())
        {
            return "win-x64";
        }

        if (OperatingSystem.IsMacOS())
        {
            return RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
        }

        return "linux-x64";
    }

    public string GetInstallDirectory() =>
        Path.Combine(_coreManagerOptions.CoresDirectory, "vpn", "sing-box");

    public async Task<VpnBinaryStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        // 1. Explicit AppSettings path override
        var configuredPath = await _settingsRepository
            .GetAsync(VpnSafetySettings.SingBoxBinaryPathSettingKey, cancellationToken)
            .ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var trimmed = configuredPath.Trim();
            if (_fileSystemProbe.FileExists(trimmed))
            {
                _fileSystemProbe.EnsureExecutable(trimmed);
                return new VpnBinaryStatus(
                    IsReady: true,
                    BinaryPath: Path.GetFullPath(trimmed),
                    Source: "settings",
                    Version: null,
                    RequiresDownload: false,
                    Message: $"Đang dùng sing-box cấu hình sẵn: {trimmed}");
            }
        }

        // 2. Managed cores directory: <cores_dir>/vpn/sing-box/
        var managedPath = FindBinaryInDirectory(GetInstallDirectory());
        if (managedPath is not null)
        {
            _fileSystemProbe.EnsureExecutable(managedPath);
            return new VpnBinaryStatus(
                IsReady: true,
                BinaryPath: managedPath,
                Source: "managed",
                Version: PinnedVersion,
                RequiresDownload: false,
                Message: $"sing-box v{PinnedVersion} đã sẵn sàng.");
        }

        // 3. System PATH
        var pathBinary = FindBinaryOnPath();
        if (pathBinary is not null)
        {
            return new VpnBinaryStatus(
                IsReady: true,
                BinaryPath: pathBinary,
                Source: "path",
                Version: null,
                RequiresDownload: false,
                Message: $"Đang dùng sing-box từ hệ thống: {pathBinary}");
        }

        var descriptor = await ResolveDescriptorAsync(cancellationToken).ConfigureAwait(false);
        return new VpnBinaryStatus(
            IsReady: false,
            BinaryPath: null,
            Source: null,
            Version: descriptor.Version,
            RequiresDownload: true,
            Message: $"Chưa cài đặt lõi sing-box v{descriptor.Version} (sẽ tự tải khi mở hồ sơ VPN lần đầu).");
    }

    public async Task<VpnBinaryInstallResult> EnsureInstalledAsync(
        IProgress<VpnBinaryDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await _installGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? tempArchive = null;
        string? stagingDir = null;

        try
        {
            progress?.Report(new VpnBinaryDownloadProgress(
                CoreDownloadStage.Downloading, 0, null, 0, "Đang kiểm tra lõi sing-box..."));

            var existing = await GetStatusAsync(cancellationToken).ConfigureAwait(false);
            if (existing.IsReady && !string.IsNullOrWhiteSpace(existing.BinaryPath))
            {
                progress?.Report(new VpnBinaryDownloadProgress(
                    CoreDownloadStage.Completed, 0, null, 100, "Lõi sing-box đã sẵn sàng."));
                return new VpnBinaryInstallResult(true, existing.BinaryPath, false, existing.Message);
            }

            var descriptor = await ResolveDescriptorAsync(cancellationToken).ConfigureAwait(false);
            var installDir = GetInstallDirectory();
            var vpnRoot = Path.GetDirectoryName(installDir)!;
            Directory.CreateDirectory(vpnRoot);

            var ext = descriptor.ArchiveFormat == CoreArchiveFormat.Zip ? ".zip" : ".tar.gz";
            tempArchive = Path.Combine(vpnRoot, $"sing-box-{Guid.NewGuid():N}{ext}");
            stagingDir = Path.Combine(vpnRoot, $"sing-box-stage-{Guid.NewGuid():N}");

            progress?.Report(new VpnBinaryDownloadProgress(
                CoreDownloadStage.Downloading,
                0,
                null,
                0,
                $"Đang tải sing-box v{descriptor.Version} ({descriptor.RuntimeId})..."));

            using (var response = await _httpClient
                       .GetAsync(descriptor.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                       .ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var totalBytes = response.Content.Headers.ContentLength;
                long received = 0;

                await using var remote = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var file = new FileStream(tempArchive, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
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
                    double? pct = totalBytes.HasValue && totalBytes.Value > 0
                        ? Math.Clamp(received * 100d / totalBytes.Value, 0d, 100d)
                        : null;
                    progress?.Report(new VpnBinaryDownloadProgress(
                        CoreDownloadStage.Downloading,
                        received,
                        totalBytes,
                        pct,
                        $"Đang tải sing-box v{descriptor.Version}..."));
                }
            }

            if (!string.IsNullOrWhiteSpace(descriptor.ExpectedSha256))
            {
                progress?.Report(new VpnBinaryDownloadProgress(
                    CoreDownloadStage.VerifyingChecksum, 0, null, 100, "Đang xác minh SHA-256 của sing-box..."));
                var expected = CorePathSafety.NormalizeSha256(descriptor.ExpectedSha256);
                await using var verifyStream = File.OpenRead(tempArchive);
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(verifyStream, cancellationToken).ConfigureAwait(false))
                    .ToLowerInvariant();
                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        $"Mã SHA-256 của sing-box không khớp (kỳ vọng {expected[..12]}..., thực tế {actual[..12]}...).");
                }
            }

            progress?.Report(new VpnBinaryDownloadProgress(
                CoreDownloadStage.Extracting, 0, null, null, "Đang giải nén lõi sing-box..."));

            var contentRoot = await _archiveExtractor
                .ExtractAsync(tempArchive, descriptor.ArchiveFormat, stagingDir, cancellationToken)
                .ConfigureAwait(false);

            var extractedBinary = FindBinaryInDirectory(contentRoot);
            if (extractedBinary is null)
            {
                throw new FileNotFoundException(
                    $"Không tìm thấy tệp thực thi '{GetBinaryFileName()}' trong gói sing-box đã giải nén.");
            }

            Directory.CreateDirectory(installDir);
            var finalBinaryPath = Path.Combine(installDir, GetBinaryFileName());
            File.Copy(extractedBinary, finalBinaryPath, overwrite: true);
            _fileSystemProbe.EnsureExecutable(finalBinaryPath);

            progress?.Report(new VpnBinaryDownloadProgress(
                CoreDownloadStage.Completed, 0, null, 100, $"Đã cài đặt sing-box v{descriptor.Version}."));

            return new VpnBinaryInstallResult(
                Success: true,
                BinaryPath: finalBinaryPath,
                WasCancelled: false,
                Message: $"Đã cài đặt sing-box v{descriptor.Version} thành công.");
        }
        catch (OperationCanceledException)
        {
            const string cancelMsg = "Đã hủy tải lõi sing-box.";
            return new VpnBinaryInstallResult(false, null, true, cancelMsg);
        }
        catch (Exception ex)
        {
            var errMsg = $"Tải hoặc giải nén sing-box thất bại: {ex.Message}";
            return new VpnBinaryInstallResult(false, null, false, errMsg);
        }
        finally
        {
            TryDeleteFile(tempArchive);
            TryDeleteDirectory(stagingDir);
            _installGate.Release();
        }
    }

    public async Task<SingBoxPackageDescriptor> ResolveDescriptorAsync(CancellationToken cancellationToken = default)
    {
        var rid = GetCurrentRuntimeId();
        var builtIn = CreateBuiltInDescriptor(rid, PinnedVersion);

        var urlOverride = await _settingsRepository
            .GetAsync(VpnSafetySettings.SingBoxDownloadUrlSettingKey, cancellationToken)
            .ConfigureAwait(false);
        var shaOverride = await _settingsRepository
            .GetAsync(VpnSafetySettings.SingBoxSha256SettingKey, cancellationToken)
            .ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(urlOverride))
        {
            var trimmedUrl = urlOverride.Trim();
            var format = trimmedUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                ? CoreArchiveFormat.Zip
                : CoreArchiveFormat.TarGz;
            return builtIn with
            {
                DownloadUrl = trimmedUrl,
                ArchiveFormat = format,
                ExpectedSha256 = string.IsNullOrWhiteSpace(shaOverride) ? null : shaOverride.Trim(),
            };
        }

        if (!string.IsNullOrWhiteSpace(shaOverride))
        {
            return builtIn with { ExpectedSha256 = shaOverride.Trim() };
        }

        return builtIn;
    }

    public static SingBoxPackageDescriptor CreateBuiltInDescriptor(string runtimeId, string version = VpnSafetySettings.PinnedSingBoxVersion)
    {
        var rid = string.IsNullOrWhiteSpace(runtimeId) ? "linux-x64" : runtimeId.Trim().ToLowerInvariant();
        return rid switch
        {
            "win-x64" => new SingBoxPackageDescriptor(
                version,
                "win-x64",
                $"https://github.com/SagerNet/sing-box/releases/download/v{version}/sing-box-{version}-windows-amd64.zip",
                ExpectedSha256: null,
                CoreArchiveFormat.Zip,
                "sing-box.exe"),
            "osx-arm64" => new SingBoxPackageDescriptor(
                version,
                "osx-arm64",
                $"https://github.com/SagerNet/sing-box/releases/download/v{version}/sing-box-{version}-darwin-arm64.tar.gz",
                ExpectedSha256: null,
                CoreArchiveFormat.TarGz,
                "sing-box"),
            "osx-x64" => new SingBoxPackageDescriptor(
                version,
                "osx-x64",
                $"https://github.com/SagerNet/sing-box/releases/download/v{version}/sing-box-{version}-darwin-amd64.tar.gz",
                ExpectedSha256: null,
                CoreArchiveFormat.TarGz,
                "sing-box"),
            _ => new SingBoxPackageDescriptor(
                version,
                "linux-x64",
                $"https://github.com/SagerNet/sing-box/releases/download/v{version}/sing-box-{version}-linux-amd64.tar.gz",
                ExpectedSha256: null,
                CoreArchiveFormat.TarGz,
                "sing-box"),
        };
    }

    private static string GetBinaryFileName() =>
        OperatingSystem.IsWindows() ? "sing-box.exe" : "sing-box";

    private string? FindBinaryInDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        var binaryName = GetBinaryFileName();
        var direct = Path.Combine(directory, binaryName);
        if (_fileSystemProbe.FileExists(direct))
        {
            return Path.GetFullPath(direct);
        }

        try
        {
            foreach (var match in Directory.EnumerateFiles(directory, binaryName, SearchOption.AllDirectories))
            {
                if (_fileSystemProbe.FileExists(match))
                {
                    return Path.GetFullPath(match);
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private string? FindBinaryOnPath()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        var binaryName = GetBinaryFileName();
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, binaryName);
                if (_fileSystemProbe.FileExists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
            catch
            {
            }
        }

        return null;
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static void TryDeleteDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }
}
