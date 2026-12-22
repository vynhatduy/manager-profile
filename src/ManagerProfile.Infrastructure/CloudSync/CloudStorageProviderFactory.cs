using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.CloudSync;

public sealed class CloudStorageProviderFactory : ICloudStorageProviderFactory
{
    private readonly HttpClient? _sharedHttpClient;
    private readonly Func<DateTimeOffset>? _utcNow;

    public CloudStorageProviderFactory(HttpClient? sharedHttpClient = null, Func<DateTimeOffset>? utcNow = null)
    {
        _sharedHttpClient = sharedHttpClient;
        _utcNow = utcNow;
    }

    public ICloudStorageProvider Create(CloudSyncSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return settings.ProviderKind switch
        {
            CloudStorageProviderKind.S3Compatible => new S3CompatibleStorageProvider(settings, _sharedHttpClient, _utcNow),
            CloudStorageProviderKind.Sftp => new SftpStorageProvider(settings),
            _ => throw new NotSupportedException($"Unsupported cloud storage provider: '{settings.ProviderKind}'."),
        };
    }
}
