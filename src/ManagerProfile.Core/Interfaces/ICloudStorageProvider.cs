using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface ICloudStorageProvider : IAsyncDisposable
{
    CloudStorageProviderKind ProviderKind { get; }

    Task PutObjectAsync(
        string key,
        Stream content,
        string contentType,
        IReadOnlyDictionary<string, string>? metadata = null,
        CancellationToken cancellationToken = default);

    Task<bool> GetObjectAsync(
        string key,
        Stream destination,
        CancellationToken cancellationToken = default);

    Task<CloudObjectInfo?> HeadObjectAsync(
        string key,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteObjectAsync(
        string key,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CloudObjectInfo>> ListObjectsAsync(
        string prefix,
        CancellationToken cancellationToken = default);

    Task<CloudConnectionTestResult> TestConnectionAsync(
        CancellationToken cancellationToken = default);
}

public interface ICloudStorageProviderFactory
{
    ICloudStorageProvider Create(CloudSyncSettings settings);
}
