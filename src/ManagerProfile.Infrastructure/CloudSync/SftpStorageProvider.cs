using System.Diagnostics;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace ManagerProfile.Infrastructure.CloudSync;

public sealed class SftpStorageProvider : ICloudStorageProvider
{
    private readonly CloudSyncSettings _settings;

    public SftpStorageProvider(CloudSyncSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.ProviderKind != CloudStorageProviderKind.Sftp)
        {
            throw new ArgumentException($"Expected Sftp provider settings, got '{settings.ProviderKind}'.", nameof(settings));
        }

        var errors = settings.Validate(requireEnabled: false);
        if (errors.Count > 0)
        {
            throw new ArgumentException($"Invalid SFTP settings: {string.Join(" ", errors)}", nameof(settings));
        }

        _settings = settings.Clone();
    }

    public CloudStorageProviderKind ProviderKind => CloudStorageProviderKind.Sftp;

    public Task PutObjectAsync(
        string key,
        Stream content,
        string contentType,
        IReadOnlyDictionary<string, string>? metadata = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(content);

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var client = CreateAndConnect();
            var remotePath = ResolveRemotePath(_settings.SftpBasePath, key);
            var parentDir = GetParentDirectory(remotePath);
            EnsureDirectoryRecursive(client, parentDir);

            var tempPath = $"{remotePath}.tmp-{Guid.NewGuid():N}";
            try
            {
                client.UploadFile(content, tempPath, canOverride: true);
                if (client.Exists(remotePath))
                {
                    client.DeleteFile(remotePath);
                }

                client.RenameFile(tempPath, remotePath);
            }
            catch
            {
                TryDeleteRemoteFile(client, tempPath);
                throw;
            }
        }, cancellationToken);
    }

    public Task<bool> GetObjectAsync(
        string key,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(destination);

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var client = CreateAndConnect();
            var remotePath = ResolveRemotePath(_settings.SftpBasePath, key);
            if (!client.Exists(remotePath))
            {
                return false;
            }

            client.DownloadFile(remotePath, destination);
            return true;
        }, cancellationToken);
    }

    public Task<CloudObjectInfo?> HeadObjectAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        return Task.Run<CloudObjectInfo?>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var client = CreateAndConnect();
            var remotePath = ResolveRemotePath(_settings.SftpBasePath, key);
            if (!client.Exists(remotePath))
            {
                return null;
            }

            var attrs = client.GetAttributes(remotePath);
            return new CloudObjectInfo(
                S3CompatibleStorageProvider.NormalizeKey(key),
                attrs.Size,
                new DateTimeOffset(attrs.LastWriteTimeUtc, TimeSpan.Zero),
                ETag: null);
        }, cancellationToken);
    }

    public Task<bool> DeleteObjectAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var client = CreateAndConnect();
            var remotePath = ResolveRemotePath(_settings.SftpBasePath, key);
            if (!client.Exists(remotePath))
            {
                return false;
            }

            client.DeleteFile(remotePath);
            return true;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<CloudObjectInfo>> ListObjectsAsync(
        string prefix,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<CloudObjectInfo>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var client = CreateAndConnect();
            var baseRoot = NormalizeBasePath(_settings.SftpBasePath);
            var cleanPrefix = S3CompatibleStorageProvider.NormalizeKey(prefix);
            var targetDir = string.IsNullOrEmpty(cleanPrefix)
                ? baseRoot
                : $"{baseRoot}/{cleanPrefix}".Replace("//", "/", StringComparison.Ordinal);

            var results = new List<CloudObjectInfo>();
            if (!client.Exists(targetDir))
            {
                return results;
            }

            ListRecursive(client, baseRoot, targetDir, results, cancellationToken);
            return results;
        }, cancellationToken);
    }

    public async Task<CloudConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var count = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var client = CreateAndConnect();
                var baseRoot = NormalizeBasePath(_settings.SftpBasePath);
                EnsureDirectoryRecursive(client, baseRoot);
                var entries = client.ListDirectory(baseRoot)
                    .Count(e => e.Name is not ("." or "..") && !e.IsDirectory);
                return entries;
            }, cancellationToken).ConfigureAwait(false);

            sw.Stop();
            return new CloudConnectionTestResult(
                true,
                $"Connected to SFTP {_settings.SftpHost}:{_settings.SftpPort} ({sw.ElapsedMilliseconds} ms).",
                sw.ElapsedMilliseconds,
                count);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new CloudConnectionTestResult(false, $"SFTP connection failed: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    internal static string ResolveRemotePath(string basePath, string key)
    {
        var cleanBase = NormalizeBasePath(basePath);
        var cleanKey = S3CompatibleStorageProvider.NormalizeKey(key);
        if (string.IsNullOrEmpty(cleanKey))
        {
            throw new ArgumentException("SFTP object key cannot be empty.", nameof(key));
        }

        return cleanBase == "/" ? $"/{cleanKey}" : $"{cleanBase}/{cleanKey}";
    }

    private static string NormalizeBasePath(string basePath)
    {
        if (string.IsNullOrWhiteSpace(basePath) || basePath.Contains('\0'))
        {
            throw new ArgumentException($"Invalid SFTP base path: '{basePath}'.", nameof(basePath));
        }

        var normalized = basePath.Replace('\\', '/').Trim();
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s is ".." or "."))
        {
            throw new ArgumentException($"SFTP base path cannot contain traversal segments: '{basePath}'.", nameof(basePath));
        }

        return segments.Length == 0 ? "/" : "/" + string.Join('/', segments);
    }

    private static string GetParentDirectory(string remotePath)
    {
        var lastSlash = remotePath.LastIndexOf('/');
        return lastSlash <= 0 ? "/" : remotePath[..lastSlash];
    }

    private static void EnsureDirectoryRecursive(SftpClient client, string directory)
    {
        if (directory == "/")
        {
            return;
        }

        var segments = directory.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = string.Empty;
        foreach (var seg in segments)
        {
            current += "/" + seg;
            if (!client.Exists(current))
            {
                try
                {
                    client.CreateDirectory(current);
                }
                catch (SftpPathNotFoundException)
                {
                    throw;
                }
                catch (SshException)
                {
                    if (!client.Exists(current))
                    {
                        throw;
                    }
                }
            }
        }
    }

    private static void ListRecursive(
        SftpClient client,
        string baseRoot,
        string currentDir,
        List<CloudObjectInfo> results,
        CancellationToken cancellationToken)
    {
        foreach (var item in client.ListDirectory(currentDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Name is "." or "..")
            {
                continue;
            }

            if (item.IsDirectory)
            {
                ListRecursive(client, baseRoot, item.FullName, results, cancellationToken);
            }
            else if (item.IsRegularFile)
            {
                var full = item.FullName.Replace('\\', '/');
                var relative = baseRoot == "/"
                    ? full.TrimStart('/')
                    : full.StartsWith(baseRoot + "/", StringComparison.Ordinal)
                        ? full[(baseRoot.Length + 1)..]
                        : full;
                results.Add(new CloudObjectInfo(
                    relative,
                    item.Length,
                    new DateTimeOffset(item.LastWriteTimeUtc, TimeSpan.Zero),
                    ETag: null));
            }
        }
    }

    private SftpClient CreateAndConnect()
    {
        var authMethods = new List<AuthenticationMethod>();
        if (!string.IsNullOrWhiteSpace(_settings.SftpPrivateKeyPath))
        {
            var keyPath = _settings.SftpPrivateKeyPath.Trim();
            if (!File.Exists(keyPath))
            {
                throw new FileNotFoundException($"SFTP private key file not found: '{keyPath}'.", keyPath);
            }

            var keyFile = string.IsNullOrEmpty(_settings.SftpPrivateKeyPassphrase)
                ? new PrivateKeyFile(keyPath)
                : new PrivateKeyFile(keyPath, _settings.SftpPrivateKeyPassphrase);
            authMethods.Add(new PrivateKeyAuthenticationMethod(_settings.SftpUsername.Trim(), keyFile));
        }

        if (!string.IsNullOrEmpty(_settings.SftpPassword))
        {
            authMethods.Add(new PasswordAuthenticationMethod(_settings.SftpUsername.Trim(), _settings.SftpPassword));
        }

        var connInfo = new ConnectionInfo(
            _settings.SftpHost.Trim(),
            _settings.SftpPort,
            _settings.SftpUsername.Trim(),
            [.. authMethods])
        {
            Timeout = TimeSpan.FromSeconds(30),
        };

        var client = new SftpClient(connInfo);
        try
        {
            client.Connect();
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static void TryDeleteRemoteFile(SftpClient client, string path)
    {
        try
        {
            if (client.Exists(path))
            {
                client.DeleteFile(path);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
