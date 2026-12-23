using System.Net.Http.Headers;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Phones;

public sealed class PhoneAppPackageManager : IPhoneAppPackageManager
{
    public const long MinValidApkSizeBytes = 51_200; // 50 KB
    public const string DefaultBrowserUserAgent =
        "Mozilla/5.0 (Linux; Android 13; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36";

    private static readonly byte[] ZipMagicBytes = [0x50, 0x4B, 0x03, 0x04];
    private static readonly string[] SupportedExtensions = [".apk", ".xapk", ".apkm"];

    private readonly IProfileStoragePathProvider _storagePathProvider;
    private readonly HttpClient _httpClient;

    public PhoneAppPackageManager(IProfileStoragePathProvider storagePathProvider, HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(storagePathProvider);
        ArgumentNullException.ThrowIfNull(httpClient);
        _storagePathProvider = storagePathProvider;
        _httpClient = httpClient;
    }

    public string SharedApkRootDirectory =>
        Path.Combine(_storagePathProvider.ProfilesRootDirectory, "downloads", "apks");

    public string GetPackageApkDirectory(string packageId) =>
        Path.Combine(SharedApkRootDirectory, SanitizeSegment(packageId));

    public string GetCacheApkPath(string packageId, string versionName) =>
        Path.Combine(GetPackageApkDirectory(packageId), SanitizeSegment(versionName), "app.apk");

    public string? FindLocalSharedPackage(string packageId, string? preferredVersionName = null)
    {
        var pkgDir = GetPackageApkDirectory(packageId);
        if (!Directory.Exists(pkgDir))
        {
            return null;
        }

        // 1. Prefer exact version subfolder when provided.
        if (!string.IsNullOrWhiteSpace(preferredVersionName))
        {
            var versionDir = Path.Combine(pkgDir, SanitizeSegment(preferredVersionName));
            var fromVersionDir = FindNewestValidPackageInDirectory(versionDir, SearchOption.TopDirectoryOnly);
            if (fromVersionDir is not null)
            {
                return fromVersionDir;
            }
        }

        // 2. Check package root first (user dropped Chrome.apk / TikTok.xapk directly into downloads/apks/<pkg>/).
        var fromRoot = FindNewestValidPackageInDirectory(pkgDir, SearchOption.TopDirectoryOnly);
        if (fromRoot is not null)
        {
            return fromRoot;
        }

        // 3. Fallback to any version subfolder inside downloads/apks/<pkg>/.
        return FindNewestValidPackageInDirectory(pkgDir, SearchOption.AllDirectories);
    }

    public async Task<string> EnsureApkAvailableAsync(
        PhoneBootstrapAppSelection selection,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);

        // 1. Prefer user-provided local .apk/.xapk/.apkm if specified.
        if (!string.IsNullOrWhiteSpace(selection.LocalApkPath))
        {
            var localPath = selection.LocalApkPath.Trim();
            if (!File.Exists(localPath))
            {
                throw new FileNotFoundException(
                    $"Không tìm thấy file cục bộ cho '{selection.DisplayName}': {localPath}",
                    localPath);
            }

            if (!IsValidPackageFile(localPath, requireMinSize: false))
            {
                throw new InvalidDataException(
                    $"File cục bộ cho '{selection.DisplayName}' không phải định dạng APK/XAPK/APKM hợp lệ (thiếu header ZIP/PK).");
            }

            progress?.Report(100.0);
            return Path.GetFullPath(localPath);
        }

        // 2. Check exact version cache at <profiles_root>/downloads/apks/<packageId>/<versionName>/app.apk.
        var cachePath = GetCacheApkPath(selection.PackageId, selection.VersionName);
        if (File.Exists(cachePath))
        {
            if (IsValidPackageFile(cachePath, requireMinSize: true))
            {
                progress?.Report(100.0);
                return cachePath;
            }

            // Purge corrupted/HTML garbage left in managed cache by previous runs.
            TryDeleteFile(cachePath);
        }

        // 3. Auto-detect any valid .apk/.xapk/.apkm placed in shared store <profiles_root>/downloads/apks/<packageId>/.
        var sharedPackage = FindLocalSharedPackage(selection.PackageId, selection.VersionName);
        if (sharedPackage is not null)
        {
            progress?.Report(100.0);
            return sharedPackage;
        }

        // 4. Download streaming from DownloadUrl when available.
        var pkgDir = GetPackageApkDirectory(selection.PackageId);
        if (string.IsNullOrWhiteSpace(selection.DownloadUrl) ||
            !Uri.TryCreate(selection.DownloadUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                $"Chưa có nguồn tải trực tiếp cho '{selection.DisplayName}' ({selection.VersionName}). Hãy chọn file .apk/.xapk cục bộ, chép vào '{pkgDir}' hoặc cài qua Aurora Store / F-Droid.");
        }

        var cacheDir = Path.GetDirectoryName(cachePath)!;
        Directory.CreateDirectory(cacheDir);
        var tempPartPath = $"{cachePath}.{Guid.NewGuid():N}.part";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd(DefaultBrowserUserAgent);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.android.package-archive"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/zip"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.8));

            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var statusCode = (int)response.StatusCode;
                throw new HttpRequestException(
                    $"Không tải được {selection.DisplayName} (HTTP {statusCode} hoặc nguồn chặn tải tự động). Hãy chọn file .apk cục bộ hoặc cài qua Aurora Store / F-Droid.",
                    inner: null,
                    statusCode: response.StatusCode);
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrWhiteSpace(mediaType) &&
                (mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase) ||
                 mediaType.Contains("application/xhtml", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException(
                    $"Không tải được {selection.DisplayName} (nguồn trả về trang HTML/Cloudflare thay vì file APK). Hãy chọn file .apk cục bộ hoặc cài qua Aurora Store / F-Droid.");
            }

            var totalBytes = response.Content.Headers.ContentLength;
            await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var destStream = new FileStream(tempPartPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long readTotal = 0;
                int bytesRead;
                while ((bytesRead = await sourceStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await destStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                    readTotal += bytesRead;
                    if (totalBytes is > 0)
                    {
                        progress?.Report(Math.Clamp((double)readTotal / totalBytes.Value * 100.0, 0, 99.0));
                    }
                }
            }

            var info = new FileInfo(tempPartPath);
            if (!HasZipMagicHeader(tempPartPath))
            {
                throw new InvalidDataException(
                    $"Không tải được {selection.DisplayName} (file tải về không phải APK/ZIP hợp lệ — có thể bị Cloudflare/HTML chặn). Hãy chọn file .apk cục bộ hoặc cài qua Aurora Store / F-Droid.");
            }

            if (info.Length <= MinValidApkSizeBytes)
            {
                throw new InvalidDataException(
                    $"Không tải được {selection.DisplayName} (kích thước file quá nhỏ: {info.Length / 1024.0:0.#} KB <= 50 KB, file không hợp lệ). Hãy chọn file .apk cục bộ hoặc cài qua Aurora Store / F-Droid.");
            }

            File.Move(tempPartPath, cachePath, overwrite: true);
            progress?.Report(100.0);
            return cachePath;
        }
        catch
        {
            TryDeleteFile(tempPartPath);
            throw;
        }
    }

    public static bool HasZipMagicHeader(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> header = stackalloc byte[4];
            var read = fs.Read(header);
            return read == 4 && header.SequenceEqual(ZipMagicBytes);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsValidPackageFile(string filePath, bool requireMinSize)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length == 0)
            {
                return false;
            }

            if (requireMinSize && info.Length <= MinValidApkSizeBytes)
            {
                return false;
            }

            return HasZipMagicHeader(filePath);
        }
        catch
        {
            return false;
        }
    }

    private static string? FindNewestValidPackageInDirectory(string directory, SearchOption searchOption)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        try
        {
            return Directory.EnumerateFiles(directory, "*", searchOption)
                .Where(f => SupportedExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Select(f => new FileInfo(f))
                .Where(fi => fi.Exists && fi.Length > MinValidApkSizeBytes && HasZipMagicHeader(fi.FullName))
                .OrderByDescending(fi => fi.LastWriteTimeUtc)
                .Select(fi => fi.FullName)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static string SanitizeSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "unknown";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var chars = value.Trim().Select(c => invalid.Contains(c) || c is '/' or '\\' or ' ' ? '_' : c).ToArray();
        var result = new string(chars);
        return result is "." or ".." ? "_" : result;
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
        }
    }
}
