using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Models;

public enum CloudStorageProviderKind
{
    S3Compatible = 0,
    Sftp = 1,
}

public enum ProfileCloudSyncState
{
    NotConfigured = 0,
    NotSynced = 1,
    Synced = 2,
    LockedByMe = 3,
    LockedByOther = 4,
    LockExpired = 5,
    Syncing = 6,
    Error = 7,
}

public sealed class CloudSyncSettings
{
    public const string EnabledKey = "cloud.enabled";
    public const string ProviderKey = "cloud.provider";
    public const string MachineIdKey = "cloud.machine_id";
    public const string LockLeaseSecondsKey = "cloud.lock_lease_seconds";
    public const string EnableClientEncryptionKey = "cloud.encryption.enabled";
    public const string EncryptionPassphraseKey = "cloud.encryption.passphrase";

    public const string S3EndpointKey = "cloud.s3.endpoint";
    public const string S3RegionKey = "cloud.s3.region";
    public const string S3BucketKey = "cloud.s3.bucket";
    public const string S3KeyPrefixKey = "cloud.s3.key_prefix";
    public const string S3AccessKeyIdKey = "cloud.s3.access_key_id";
    public const string S3SecretAccessKeyKey = "cloud.s3.secret_access_key";
    public const string S3SessionTokenKey = "cloud.s3.session_token";
    public const string S3UsePathStyleKey = "cloud.s3.use_path_style";

    public const string SftpHostKey = "cloud.sftp.host";
    public const string SftpPortKey = "cloud.sftp.port";
    public const string SftpUsernameKey = "cloud.sftp.username";
    public const string SftpPasswordKey = "cloud.sftp.password";
    public const string SftpPrivateKeyPathKey = "cloud.sftp.private_key_path";
    public const string SftpPrivateKeyPassphraseKey = "cloud.sftp.private_key_passphrase";
    public const string SftpBasePathKey = "cloud.sftp.base_path";

    public const int DefaultLockLeaseSeconds = 300;
    public const int MinLockLeaseSeconds = 30;
    public const int MaxLockLeaseSeconds = 86400;
    public const int DefaultSftpPort = 22;

    public bool Enabled { get; set; }
    public CloudStorageProviderKind ProviderKind { get; set; } = CloudStorageProviderKind.S3Compatible;
    public string MachineId { get; set; } = string.Empty;
    public int LockLeaseSeconds { get; set; } = DefaultLockLeaseSeconds;
    public bool EnableClientEncryption { get; set; }
    public string EncryptionPassphrase { get; set; } = string.Empty;

    // S3 / Cloudflare R2 / MinIO
    public string S3Endpoint { get; set; } = string.Empty;
    public string S3Region { get; set; } = "auto";
    public string S3Bucket { get; set; } = string.Empty;
    public string S3KeyPrefix { get; set; } = string.Empty;
    public string S3AccessKeyId { get; set; } = string.Empty;
    public string S3SecretAccessKey { get; set; } = string.Empty;
    public string S3SessionToken { get; set; } = string.Empty;
    public bool S3UsePathStyle { get; set; } = true;

    // SFTP / VPS
    public string SftpHost { get; set; } = string.Empty;
    public int SftpPort { get; set; } = DefaultSftpPort;
    public string SftpUsername { get; set; } = string.Empty;
    public string SftpPassword { get; set; } = string.Empty;
    public string SftpPrivateKeyPath { get; set; } = string.Empty;
    public string SftpPrivateKeyPassphrase { get; set; } = string.Empty;
    public string SftpBasePath { get; set; } = "/manager-profile";

    public TimeSpan LockLeaseDuration => TimeSpan.FromSeconds(Math.Clamp(LockLeaseSeconds, MinLockLeaseSeconds, MaxLockLeaseSeconds));

    public IReadOnlyList<string> Validate(bool requireEnabled = false)
    {
        var errors = new List<string>();

        if (requireEnabled && !Enabled)
        {
            errors.Add("Cloud Sync is disabled. Enable it in Settings first.");
            return errors;
        }

        if (LockLeaseSeconds is < MinLockLeaseSeconds or > MaxLockLeaseSeconds)
        {
            errors.Add($"Lock lease duration must be between {MinLockLeaseSeconds} and {MaxLockLeaseSeconds} seconds.");
        }

        if (EnableClientEncryption && string.IsNullOrWhiteSpace(EncryptionPassphrase))
        {
            errors.Add("Encryption passphrase is required when Cloud Sync E2E encryption is enabled.");
        }

        if (!Enum.IsDefined(ProviderKind))
        {
            errors.Add($"Unsupported cloud storage provider: '{ProviderKind}'.");
            return errors;
        }

        if (ProviderKind == CloudStorageProviderKind.S3Compatible)
        {
            if (string.IsNullOrWhiteSpace(S3Endpoint))
            {
                errors.Add("S3 endpoint URL is required.");
            }
            else if (!Uri.TryCreate(S3Endpoint.Trim(), UriKind.Absolute, out var uri) ||
                     (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                errors.Add("S3 endpoint must be an absolute HTTP or HTTPS URL.");
            }

            if (string.IsNullOrWhiteSpace(S3Bucket))
            {
                errors.Add("S3 bucket name is required.");
            }
            else if (S3Bucket.Contains('/') || S3Bucket.Contains('\\') || S3Bucket.Contains("..", StringComparison.Ordinal))
            {
                errors.Add("S3 bucket name contains invalid characters.");
            }

            if (string.IsNullOrWhiteSpace(S3Region))
            {
                errors.Add("S3 region is required (use 'auto' for Cloudflare R2).");
            }

            if (string.IsNullOrWhiteSpace(S3AccessKeyId))
            {
                errors.Add("S3 Access Key ID is required.");
            }

            if (string.IsNullOrWhiteSpace(S3SecretAccessKey))
            {
                errors.Add("S3 Secret Access Key is required.");
            }

            if (!string.IsNullOrWhiteSpace(S3KeyPrefix) && S3KeyPrefix.Contains("..", StringComparison.Ordinal))
            {
                errors.Add("S3 key prefix cannot contain '..'.");
            }
        }
        else if (ProviderKind == CloudStorageProviderKind.Sftp)
        {
            if (string.IsNullOrWhiteSpace(SftpHost))
            {
                errors.Add("SFTP host is required.");
            }

            if (SftpPort is < 1 or > 65535)
            {
                errors.Add("SFTP port must be between 1 and 65535.");
            }

            if (string.IsNullOrWhiteSpace(SftpUsername))
            {
                errors.Add("SFTP username is required.");
            }

            if (string.IsNullOrWhiteSpace(SftpPassword) && string.IsNullOrWhiteSpace(SftpPrivateKeyPath))
            {
                errors.Add("Provide either an SFTP password or a private key path.");
            }

            if (string.IsNullOrWhiteSpace(SftpBasePath))
            {
                errors.Add("SFTP base path is required.");
            }
            else if (SftpBasePath.Contains("..", StringComparison.Ordinal))
            {
                errors.Add("SFTP base path cannot contain '..'.");
            }
        }

        return errors;
    }

    public CloudSyncSettings Clone() => new()
    {
        Enabled = Enabled,
        ProviderKind = ProviderKind,
        MachineId = MachineId,
        LockLeaseSeconds = LockLeaseSeconds,
        EnableClientEncryption = EnableClientEncryption,
        EncryptionPassphrase = EncryptionPassphrase,
        S3Endpoint = S3Endpoint,
        S3Region = S3Region,
        S3Bucket = S3Bucket,
        S3KeyPrefix = S3KeyPrefix,
        S3AccessKeyId = S3AccessKeyId,
        S3SecretAccessKey = S3SecretAccessKey,
        S3SessionToken = S3SessionToken,
        S3UsePathStyle = S3UsePathStyle,
        SftpHost = SftpHost,
        SftpPort = SftpPort,
        SftpUsername = SftpUsername,
        SftpPassword = SftpPassword,
        SftpPrivateKeyPath = SftpPrivateKeyPath,
        SftpPrivateKeyPassphrase = SftpPrivateKeyPassphrase,
        SftpBasePath = SftpBasePath,
    };
}

public sealed record ProfileArchiveManifest(
    Guid ProfileId,
    BrowserEngineType BrowserEngineType,
    DateTimeOffset SyncedAtUtc,
    string MachineId,
    string Sha256,
    CoreArchiveFormat ArchiveFormat,
    long OriginalSizeBytes,
    int FileCount,
    int ExcludedEntriesCount);

public sealed record ProfileArchiveResult(
    string ArchivePath,
    string ArchiveSha256,
    long ArchiveSizeBytes,
    long OriginalSizeBytes,
    double SavingsPercent,
    ProfileArchiveManifest Manifest);

public sealed record ProfileCloudMetadata(
    Guid ProfileId,
    BrowserEngineType BrowserEngineType,
    string MachineId,
    DateTimeOffset SyncedAtUtc,
    string ArchiveSha256,
    string ContentSha256,
    long ArchiveSizeBytes,
    long OriginalSizeBytes,
    double SavingsPercent,
    string ObjectKey,
    bool IsEncrypted = false);

public sealed record ProfileSyncLock(
    Guid ProfileId,
    string MachineId,
    string LockToken,
    DateTimeOffset AcquiredAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string Operation)
{
    public bool IsExpired(DateTimeOffset utcNow) => ExpiresAtUtc <= utcNow;
}

public sealed record CloudObjectInfo(
    string Key,
    long SizeBytes,
    DateTimeOffset? LastModifiedUtc,
    string? ETag);

public sealed record ProfileSyncStatus(
    Guid ProfileId,
    ProfileCloudSyncState State,
    bool HasRemoteBackup = false,
    DateTimeOffset? LastSyncedAtUtc = null,
    string? LastSyncedByMachine = null,
    long RemoteSizeBytes = 0,
    double SavingsPercent = 0,
    bool IsLocked = false,
    bool IsLockedByOtherMachine = false,
    bool IsLockExpired = false,
    string? LockOwnerMachineId = null,
    DateTimeOffset? LockExpiresAtUtc = null,
    string? Message = null);

public sealed record CloudSyncOperationResult(
    bool Success,
    Guid ProfileId,
    string Message,
    bool IsLockConflict = false,
    string? LockOwnerMachineId = null,
    DateTimeOffset? LockExpiresAtUtc = null,
    ProfileCloudMetadata? Metadata = null,
    ProfileArchiveResult? Archive = null);

public sealed record CloudConnectionTestResult(
    bool Success,
    string Message,
    long LatencyMs = 0,
    int ObjectCountSampled = 0);
