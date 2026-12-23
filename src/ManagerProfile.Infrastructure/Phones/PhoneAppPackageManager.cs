using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Phones;

public sealed class PhoneAppPackageManager : IPhoneAppPackageManager
{
    private readonly IProfileStoragePathProvider _storagePathProvider;
    private readonly HttpClient _httpClient;

    public PhoneAppPackageManager(IProfileStoragePathProvider storagePathProvider, HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(storagePathProvider);
        ArgumentNullException.ThrowIfNull(httpClient);
        _storagePathProvider = storagePathProvider;
        _httpClient = httpClient;
    }

    public string GetCacheApkPath(string packageId, string versionName)
    {
        var safePkg = SanitizeSegment(packageId);
        var safeVer = SanitizeSegment(versionName);
        return Path.Combine(_storagePathProvider.ProfilesRootDirectory, "downloads", "apks", safePkg, safeVer, "app.apk");
    }

    public async Task<string> EnsureApkAvailableAsync(
        PhoneBootstrapAppSelection selection,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);

        // 1. Prefer user-provided local .apk if valid.
        if (!string.IsNullOrWhiteSpace(selection.LocalApkPath) && File.Exists(selection.LocalApkPath.Trim()))
        {
            progress?.Report(100.0);
            return Path.GetFullPath(selection.LocalApkPath.Trim());
        }

        // 2. Check shared cache at <profiles_root>/downloads/apks/<packageId>/<versionName>/app.apk.
        var cachePath = GetCacheApkPath(selection.PackageId, selection.VersionName);
        if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 0)
        {
            progress?.Report(100.0);
            return cachePath;
        }

        // 3. Download streaming from DownloadUrl to .part temp file, then atomically rename.
        if (string.IsNullOrWhiteSpace(selection.DownloadUrl) ||
            !Uri.TryCreate(selection.DownloadUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                $"Chưa có file APK cục bộ và URL tải không hợp lệ cho '{selection.DisplayName}' ({selection.VersionName}).");
        }

        var cacheDir = Path.GetDirectoryName(cachePath)!;
        Directory.CreateDirectory(cacheDir);
        var tempPartPath = $"{cachePath}.{Guid.NewGuid():N}.part";

        try
        {
            using var response = await _httpClient
                .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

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

            if (new FileInfo(tempPartPath).Length == 0)
            {
                throw new InvalidDataException($"File tải về rỗng cho '{selection.DisplayName}'.");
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
