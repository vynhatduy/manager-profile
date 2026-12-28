using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Security;

namespace ManagerProfile.Infrastructure.CloudSync;

public sealed class CloudSyncService : ICloudSyncService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly IAppSettingsRepository _settingsRepository;
    private readonly IProfileRepository _profileRepository;
    private readonly IProfileStorageService _profileStorage;
    private readonly IProfileArchiveService _archiveService;
    private readonly ICloudStorageProviderFactory _providerFactory;
    private readonly IBrowserLauncher? _browserLauncher;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly ConcurrentDictionary<Guid, ProfileSyncLock> _ownedLocks = new();
    private int _disposed;

    public CloudSyncService(
        IAppSettingsRepository settingsRepository,
        IProfileRepository profileRepository,
        IProfileStorageService profileStorage,
        IProfileArchiveService archiveService,
        ICloudStorageProviderFactory providerFactory,
        IBrowserLauncher? browserLauncher = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(profileStorage);
        ArgumentNullException.ThrowIfNull(archiveService);
        ArgumentNullException.ThrowIfNull(providerFactory);

        _settingsRepository = settingsRepository;
        _profileRepository = profileRepository;
        _profileStorage = profileStorage;
        _archiveService = archiveService;
        _providerFactory = providerFactory;
        _browserLauncher = browserLauncher;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public static string GetArchiveKey(Guid profileId) => $"profiles/{profileId:D}.tar.gz";
    public static string GetMetadataKey(Guid profileId) => $"profiles/{profileId:D}.meta.json";
    public static string GetLockKey(Guid profileId) => $"locks/{profileId:D}.lock.json";

    public async Task<CloudSyncSettings> LoadSettingsAsync(CancellationToken cancellationToken = default)
    {
        var enabledRaw = await _settingsRepository.GetAsync(CloudSyncSettings.EnabledKey, cancellationToken).ConfigureAwait(false);
        var providerRaw = await _settingsRepository.GetAsync(CloudSyncSettings.ProviderKey, cancellationToken).ConfigureAwait(false);
        var machineIdRaw = await _settingsRepository.GetAsync(CloudSyncSettings.MachineIdKey, cancellationToken).ConfigureAwait(false);
        var leaseRaw = await _settingsRepository.GetAsync(CloudSyncSettings.LockLeaseSecondsKey, cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(machineIdRaw))
        {
            machineIdRaw = GenerateDefaultMachineId();
            await _settingsRepository.SetAsync(CloudSyncSettings.MachineIdKey, machineIdRaw, cancellationToken).ConfigureAwait(false);
        }

        var providerKind = Enum.TryParse<CloudStorageProviderKind>(providerRaw, ignoreCase: true, out var parsedProvider) &&
                           Enum.IsDefined(parsedProvider)
            ? parsedProvider
            : CloudStorageProviderKind.S3Compatible;

        var leaseSeconds = int.TryParse(leaseRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLease)
            ? Math.Clamp(parsedLease, CloudSyncSettings.MinLockLeaseSeconds, CloudSyncSettings.MaxLockLeaseSeconds)
            : CloudSyncSettings.DefaultLockLeaseSeconds;

        var portRaw = await _settingsRepository.GetAsync(CloudSyncSettings.SftpPortKey, cancellationToken).ConfigureAwait(false);
        var sftpPort = int.TryParse(portRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedPort) && parsedPort is >= 1 and <= 65535
            ? parsedPort
            : CloudSyncSettings.DefaultSftpPort;

        var pathStyleRaw = await _settingsRepository.GetAsync(CloudSyncSettings.S3UsePathStyleKey, cancellationToken).ConfigureAwait(false);
        var usePathStyle = !string.Equals(pathStyleRaw, "false", StringComparison.OrdinalIgnoreCase);

        var regionRaw = await _settingsRepository.GetAsync(CloudSyncSettings.S3RegionKey, cancellationToken).ConfigureAwait(false);
        var basePathRaw = await _settingsRepository.GetAsync(CloudSyncSettings.SftpBasePathKey, cancellationToken).ConfigureAwait(false);
        var encryptionEnabledRaw = await _settingsRepository.GetAsync(CloudSyncSettings.EnableClientEncryptionKey, cancellationToken).ConfigureAwait(false);

        return new CloudSyncSettings
        {
            Enabled = string.Equals(enabledRaw, "true", StringComparison.OrdinalIgnoreCase),
            ProviderKind = providerKind,
            MachineId = machineIdRaw.Trim(),
            LockLeaseSeconds = leaseSeconds,
            EnableClientEncryption = string.Equals(encryptionEnabledRaw, "true", StringComparison.OrdinalIgnoreCase),
            EncryptionPassphrase = await GetOrEmptyAsync(CloudSyncSettings.EncryptionPassphraseKey, cancellationToken).ConfigureAwait(false),
            S3Endpoint = await GetOrEmptyAsync(CloudSyncSettings.S3EndpointKey, cancellationToken).ConfigureAwait(false),
            S3Region = string.IsNullOrWhiteSpace(regionRaw) ? "auto" : regionRaw.Trim(),
            S3Bucket = await GetOrEmptyAsync(CloudSyncSettings.S3BucketKey, cancellationToken).ConfigureAwait(false),
            S3KeyPrefix = await GetOrEmptyAsync(CloudSyncSettings.S3KeyPrefixKey, cancellationToken).ConfigureAwait(false),
            S3AccessKeyId = await GetOrEmptyAsync(CloudSyncSettings.S3AccessKeyIdKey, cancellationToken).ConfigureAwait(false),
            S3SecretAccessKey = await GetOrEmptyAsync(CloudSyncSettings.S3SecretAccessKeyKey, cancellationToken).ConfigureAwait(false),
            S3SessionToken = await GetOrEmptyAsync(CloudSyncSettings.S3SessionTokenKey, cancellationToken).ConfigureAwait(false),
            S3UsePathStyle = usePathStyle,
            SftpHost = await GetOrEmptyAsync(CloudSyncSettings.SftpHostKey, cancellationToken).ConfigureAwait(false),
            SftpPort = sftpPort,
            SftpUsername = await GetOrEmptyAsync(CloudSyncSettings.SftpUsernameKey, cancellationToken).ConfigureAwait(false),
            SftpPassword = await GetOrEmptyAsync(CloudSyncSettings.SftpPasswordKey, cancellationToken).ConfigureAwait(false),
            SftpPrivateKeyPath = await GetOrEmptyAsync(CloudSyncSettings.SftpPrivateKeyPathKey, cancellationToken).ConfigureAwait(false),
            SftpPrivateKeyPassphrase = await GetOrEmptyAsync(CloudSyncSettings.SftpPrivateKeyPassphraseKey, cancellationToken).ConfigureAwait(false),
            SftpBasePath = string.IsNullOrWhiteSpace(basePathRaw) ? "/manager-profile" : basePathRaw.Trim(),
        };
    }

    public async Task SaveSettingsAsync(CloudSyncSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Enabled)
        {
            var errors = settings.Validate(requireEnabled: false);
            if (errors.Count > 0)
            {
                throw new ArgumentException(string.Join(" ", errors), nameof(settings));
            }
        }

        var machineId = string.IsNullOrWhiteSpace(settings.MachineId)
            ? GenerateDefaultMachineId()
            : settings.MachineId.Trim();

        await _settingsRepository.SetAsync(CloudSyncSettings.EnabledKey, settings.Enabled ? "true" : "false", cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.ProviderKey, settings.ProviderKind.ToString(), cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.MachineIdKey, machineId, cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.LockLeaseSecondsKey, Math.Clamp(settings.LockLeaseSeconds, CloudSyncSettings.MinLockLeaseSeconds, CloudSyncSettings.MaxLockLeaseSeconds).ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.EnableClientEncryptionKey, settings.EnableClientEncryption ? "true" : "false", cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.EncryptionPassphraseKey, settings.EncryptionPassphrase ?? string.Empty, cancellationToken).ConfigureAwait(false);

        await _settingsRepository.SetAsync(CloudSyncSettings.S3EndpointKey, settings.S3Endpoint?.Trim() ?? string.Empty, cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.S3RegionKey, string.IsNullOrWhiteSpace(settings.S3Region) ? "auto" : settings.S3Region.Trim(), cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.S3BucketKey, settings.S3Bucket?.Trim() ?? string.Empty, cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.S3KeyPrefixKey, settings.S3KeyPrefix?.Trim() ?? string.Empty, cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.S3AccessKeyIdKey, settings.S3AccessKeyId?.Trim() ?? string.Empty, cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.S3SecretAccessKeyKey, settings.S3SecretAccessKey ?? string.Empty, cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.S3SessionTokenKey, settings.S3SessionToken ?? string.Empty, cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.S3UsePathStyleKey, settings.S3UsePathStyle ? "true" : "false", cancellationToken).ConfigureAwait(false);

        await _settingsRepository.SetAsync(CloudSyncSettings.SftpHostKey, settings.SftpHost?.Trim() ?? string.Empty, cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.SftpPortKey, Math.Clamp(settings.SftpPort, 1, 65535).ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.SftpUsernameKey, settings.SftpUsername?.Trim() ?? string.Empty, cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.SftpPasswordKey, settings.SftpPassword ?? string.Empty, cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.SftpPrivateKeyPathKey, settings.SftpPrivateKeyPath?.Trim() ?? string.Empty, cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.SftpPrivateKeyPassphraseKey, settings.SftpPrivateKeyPassphrase ?? string.Empty, cancellationToken).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CloudSyncSettings.SftpBasePathKey, string.IsNullOrWhiteSpace(settings.SftpBasePath) ? "/manager-profile" : settings.SftpBasePath.Trim(), cancellationToken).ConfigureAwait(false);
    }

    public async Task<CloudConnectionTestResult> TestConnectionAsync(CloudSyncSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var errors = settings.Validate(requireEnabled: false);
        if (errors.Count > 0)
        {
            return new CloudConnectionTestResult(false, string.Join(" ", errors));
        }

        await using var provider = _providerFactory.Create(settings);
        return await provider.TestConnectionAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<CloudSyncOperationResult> PushProfileAsync(
        Guid profileId,
        bool forceUnlock = false,
        CancellationToken cancellationToken = default)
    {
        if (IsProfileRunning(profileId))
        {
            return new CloudSyncOperationResult(
                false,
                profileId,
                "Cannot push a running profile. Stop the browser session first.");
        }

        var profile = await _profileRepository.GetByIdAsync(profileId, cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            return new CloudSyncOperationResult(false, profileId, $"Profile '{profileId}' does not exist.");
        }

        var settings = await LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        var errors = settings.Validate(requireEnabled: true);
        if (errors.Count > 0)
        {
            return new CloudSyncOperationResult(false, profileId, string.Join(" ", errors));
        }

        var userDataDir = _profileStorage.GetUserDataDirectory(profile.Id, profile.BrowserEngine);
        if (!Directory.Exists(userDataDir))
        {
            return new CloudSyncOperationResult(false, profileId, $"Local user-data-dir does not exist: '{userDataDir}'.");
        }

        await using var provider = _providerFactory.Create(settings);
        var lockResult = await AcquireLockAsync(provider, profileId, settings, "push", forceUnlock, cancellationToken)
            .ConfigureAwait(false);
        if (lockResult.Conflict is not null)
        {
            return lockResult.Conflict;
        }

        var acquiredLock = lockResult.Lock!;
        _ownedLocks[profileId] = acquiredLock;

        var tempDir = Path.Combine(_profileStorage.ProfilesRootDirectory, ".tmp", $"push-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var archivePath = Path.Combine(tempDir, $"{profileId:D}.tar.gz");

        using var renewalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var renewalTask = RunLeaseRenewalLoopAsync(provider, acquiredLock, settings.LockLeaseDuration, renewalCts.Token);

        try
        {
            var archiveResult = await _archiveService.ArchiveProfileAsync(
                profile.Id,
                profile.BrowserEngine,
                userDataDir,
                archivePath,
                settings.MachineId,
                CoreArchiveFormat.TarGz,
                cancellationToken).ConfigureAwait(false);

            var uploadPath = archivePath;
            var uploadContentType = "application/gzip";
            var uploadSha256 = archiveResult.ArchiveSha256;
            var uploadSizeBytes = archiveResult.ArchiveSizeBytes;
            var uploadSavingsPercent = archiveResult.SavingsPercent;
            var isEncrypted = settings.EnableClientEncryption;

            if (isEncrypted)
            {
                var encryptedPath = Path.Combine(tempDir, $"{profileId:D}.tar.gz.enc");
                await ArchiveCryptoHelper.EncryptFileAsync(
                    archivePath,
                    encryptedPath,
                    settings.EncryptionPassphrase,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                uploadPath = encryptedPath;
                uploadContentType = "application/octet-stream";
                uploadSizeBytes = new FileInfo(encryptedPath).Length;
                uploadSha256 = await ComputeFileSha256Async(encryptedPath, cancellationToken).ConfigureAwait(false);
                uploadSavingsPercent = archiveResult.OriginalSizeBytes > 0
                    ? Math.Max(0, (1.0 - (double)uploadSizeBytes / archiveResult.OriginalSizeBytes) * 100.0)
                    : 0;
            }

            var archiveKey = GetArchiveKey(profile.Id);
            await using (var archiveStream = new FileStream(uploadPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            {
                var objectMetadata = new Dictionary<string, string>
                {
                    ["profile-id"] = profile.Id.ToString("D"),
                    ["engine"] = profile.BrowserEngine.ToString(),
                    ["machine-id"] = settings.MachineId,
                    ["sha256"] = uploadSha256,
                };
                if (isEncrypted)
                {
                    objectMetadata["encrypted"] = "true";
                }

                await provider.PutObjectAsync(
                    archiveKey,
                    archiveStream,
                    uploadContentType,
                    objectMetadata,
                    cancellationToken).ConfigureAwait(false);
            }

            var metadata = new ProfileCloudMetadata(
                ProfileId: profile.Id,
                BrowserEngineType: profile.BrowserEngine,
                MachineId: settings.MachineId,
                SyncedAtUtc: archiveResult.Manifest.SyncedAtUtc,
                ArchiveSha256: uploadSha256,
                ContentSha256: archiveResult.Manifest.Sha256,
                ArchiveSizeBytes: uploadSizeBytes,
                OriginalSizeBytes: archiveResult.OriginalSizeBytes,
                SavingsPercent: uploadSavingsPercent,
                ObjectKey: archiveKey,
                IsEncrypted: isEncrypted);

            var metaBytes = JsonSerializer.SerializeToUtf8Bytes(metadata, JsonOptions);
            await using (var metaStream = new MemoryStream(metaBytes, writable: false))
            {
                await provider.PutObjectAsync(
                    GetMetadataKey(profile.Id),
                    metaStream,
                    "application/json",
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            var encNote = isEncrypted ? ", mã hóa E2E" : string.Empty;
            return new CloudSyncOperationResult(
                true,
                profile.Id,
                $"Pushed '{profile.Name}' ({FormatBytes(uploadSizeBytes)}, saved {uploadSavingsPercent:0.0}%{encNote}).",
                Metadata: metadata,
                Archive: archiveResult);
        }
        catch (Exception ex)
        {
            return new CloudSyncOperationResult(false, profileId, $"Cloud push failed: {ex.Message}");
        }
        finally
        {
            renewalCts.Cancel();
            try { await renewalTask.ConfigureAwait(false); } catch { }
            await ReleaseLockIfOwnedAsync(provider, profileId, acquiredLock.LockToken, CancellationToken.None).ConfigureAwait(false);
            _ownedLocks.TryRemove(profileId, out _);
            TryDeleteDirectory(tempDir);
        }
    }

    public async Task<CloudSyncOperationResult> PullProfileAsync(
        Guid profileId,
        bool forceUnlock = false,
        CancellationToken cancellationToken = default)
    {
        if (IsProfileRunning(profileId))
        {
            return new CloudSyncOperationResult(
                false,
                profileId,
                "Cannot pull into a running profile. Stop the browser session first.");
        }

        var profile = await _profileRepository.GetByIdAsync(profileId, cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            return new CloudSyncOperationResult(false, profileId, $"Profile '{profileId}' does not exist.");
        }

        var settings = await LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        var errors = settings.Validate(requireEnabled: true);
        if (errors.Count > 0)
        {
            return new CloudSyncOperationResult(false, profileId, string.Join(" ", errors));
        }

        await using var provider = _providerFactory.Create(settings);
        var lockResult = await AcquireLockAsync(provider, profileId, settings, "pull", forceUnlock, cancellationToken)
            .ConfigureAwait(false);
        if (lockResult.Conflict is not null)
        {
            return lockResult.Conflict;
        }

        var acquiredLock = lockResult.Lock!;
        _ownedLocks[profileId] = acquiredLock;

        var tempDir = Path.Combine(_profileStorage.ProfilesRootDirectory, ".tmp", $"pull-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var archivePath = Path.Combine(tempDir, $"{profileId:D}.tar.gz");

        using var renewalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var renewalTask = RunLeaseRenewalLoopAsync(provider, acquiredLock, settings.LockLeaseDuration, renewalCts.Token);

        try
        {
            var metadata = await ReadMetadataAsync(provider, profileId, cancellationToken).ConfigureAwait(false);
            if (metadata is null)
            {
                return new CloudSyncOperationResult(false, profileId, $"No remote backup found for '{profile.Name}'.");
            }

            if (metadata.BrowserEngineType != profile.BrowserEngine)
            {
                return new CloudSyncOperationResult(
                    false,
                    profileId,
                    $"Remote backup engine '{metadata.BrowserEngineType}' does not match local profile engine '{profile.BrowserEngine}'.");
            }

            var downloadPath = Path.Combine(tempDir, $"{profileId:D}.download");
            var downloaded = false;
            await using (var destStream = new FileStream(downloadPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                downloaded = await provider.GetObjectAsync(metadata.ObjectKey, destStream, cancellationToken).ConfigureAwait(false);
            }

            if (!downloaded)
            {
                return new CloudSyncOperationResult(false, profileId, $"Remote archive '{metadata.ObjectKey}' is missing.");
            }

            var isEncrypted = metadata.IsEncrypted || ArchiveCryptoHelper.IsEncryptedFile(downloadPath);
            var archiveToExtract = downloadPath;
            string? expectedArchiveSha = metadata.ArchiveSha256;

            if (isEncrypted)
            {
                if (string.IsNullOrWhiteSpace(settings.EncryptionPassphrase))
                {
                    return new CloudSyncOperationResult(
                        false,
                        profileId,
                        "Bản sao lưu trên Cloud đã được mã hóa E2E nhưng chưa nhập Passphrase giải mã trong Cài đặt.");
                }

                if (!string.IsNullOrWhiteSpace(metadata.ArchiveSha256))
                {
                    var actualSha = await ComputeFileSha256Async(downloadPath, cancellationToken).ConfigureAwait(false);
                    if (!string.Equals(actualSha, metadata.ArchiveSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        return new CloudSyncOperationResult(
                            false,
                            profileId,
                            "Mã kiểm tra SHA-256 của bản sao lưu mã hóa không khớp; đã hủy tải về để bảo vệ dữ liệu cục bộ.");
                    }
                }

                try
                {
                    await ArchiveCryptoHelper.DecryptFileAsync(
                        downloadPath,
                        archivePath,
                        settings.EncryptionPassphrase,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (CryptographicException ex)
                {
                    return new CloudSyncOperationResult(false, profileId, ex.Message);
                }

                archiveToExtract = archivePath;
                expectedArchiveSha = null;
            }

            var targetUserDataDir = _profileStorage.GetUserDataDirectory(profile.Id, profile.BrowserEngine);
            await _archiveService.ExtractArchiveAsync(
                archiveToExtract,
                CoreArchiveFormat.TarGz,
                targetUserDataDir,
                expectedProfileId: profile.Id,
                expectedEngineType: profile.BrowserEngine,
                expectedArchiveSha256: expectedArchiveSha,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            return new CloudSyncOperationResult(
                true,
                profile.Id,
                $"Pulled '{profile.Name}' from '{metadata.MachineId}' ({FormatBytes(metadata.ArchiveSizeBytes)}).",
                Metadata: metadata);
        }
        catch (Exception ex)
        {
            return new CloudSyncOperationResult(false, profileId, $"Cloud pull failed: {ex.Message}");
        }
        finally
        {
            renewalCts.Cancel();
            try { await renewalTask.ConfigureAwait(false); } catch { }
            await ReleaseLockIfOwnedAsync(provider, profileId, acquiredLock.LockToken, CancellationToken.None).ConfigureAwait(false);
            _ownedLocks.TryRemove(profileId, out _);
            TryDeleteDirectory(tempDir);
        }
    }

    public async Task<CloudSyncOperationResult> ForceUnlockAsync(
        Guid profileId,
        CancellationToken cancellationToken = default)
    {
        var settings = await LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        var errors = settings.Validate(requireEnabled: true);
        if (errors.Count > 0)
        {
            return new CloudSyncOperationResult(false, profileId, string.Join(" ", errors));
        }

        try
        {
            await using var provider = _providerFactory.Create(settings);
            var existing = await ReadLockAsync(provider, profileId, cancellationToken).ConfigureAwait(false);
            await provider.DeleteObjectAsync(GetLockKey(profileId), cancellationToken).ConfigureAwait(false);
            _ownedLocks.TryRemove(profileId, out _);

            var msg = existing is null
                ? "No remote lock existed."
                : $"Force unlocked profile (previous owner: '{existing.MachineId}').";
            return new CloudSyncOperationResult(true, profileId, msg);
        }
        catch (Exception ex)
        {
            return new CloudSyncOperationResult(false, profileId, $"Force unlock failed: {ex.Message}");
        }
    }

    public async Task<ProfileSyncStatus> GetSyncStatusAsync(
        Guid profileId,
        CancellationToken cancellationToken = default)
    {
        var settings = await LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        if (!settings.Enabled || settings.Validate(requireEnabled: false).Count > 0)
        {
            return new ProfileSyncStatus(profileId, ProfileCloudSyncState.NotConfigured, Message: "Cloud Sync is not configured.");
        }

        try
        {
            await using var provider = _providerFactory.Create(settings);
            return await BuildStatusAsync(provider, profileId, settings, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new ProfileSyncStatus(profileId, ProfileCloudSyncState.Error, Message: ex.Message);
        }
    }

    public async Task<IReadOnlyDictionary<Guid, ProfileSyncStatus>> GetSyncStatusesAsync(
        IEnumerable<Guid> profileIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profileIds);
        var ids = profileIds.Distinct().ToArray();
        var results = new Dictionary<Guid, ProfileSyncStatus>(ids.Length);
        if (ids.Length == 0)
        {
            return results;
        }

        var settings = await LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        if (!settings.Enabled || settings.Validate(requireEnabled: false).Count > 0)
        {
            foreach (var id in ids)
            {
                results[id] = new ProfileSyncStatus(id, ProfileCloudSyncState.NotConfigured);
            }

            return results;
        }

        await using var provider = _providerFactory.Create(settings);
        using var gate = new SemaphoreSlim(4, 4);
        var bag = new ConcurrentDictionary<Guid, ProfileSyncStatus>();

        var tasks = ids.Select(async id =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var status = await BuildStatusAsync(provider, id, settings, cancellationToken).ConfigureAwait(false);
                bag[id] = status;
            }
            catch (Exception ex)
            {
                bag[id] = new ProfileSyncStatus(id, ProfileCloudSyncState.Error, Message: ex.Message);
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        foreach (var pair in bag)
        {
            results[pair.Key] = pair.Value;
        }

        return results;
    }

    public async Task ReleaseOwnedLocksAsync(CancellationToken cancellationToken = default)
    {
        if (_ownedLocks.IsEmpty)
        {
            return;
        }

        CloudSyncSettings settings;
        try
        {
            settings = await LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        if (settings.Validate(requireEnabled: false).Count > 0)
        {
            return;
        }

        try
        {
            await using var provider = _providerFactory.Create(settings);
            foreach (var pair in _ownedLocks.ToArray())
            {
                await ReleaseLockIfOwnedAsync(provider, pair.Key, pair.Value.LockToken, cancellationToken).ConfigureAwait(false);
                _ownedLocks.TryRemove(pair.Key, out _);
            }
        }
        catch
        {
            // Best-effort cleanup during shutdown.
        }
    }

    private async Task<ProfileSyncStatus> BuildStatusAsync(
        ICloudStorageProvider provider,
        Guid profileId,
        CloudSyncSettings settings,
        CancellationToken cancellationToken)
    {
        var metaTask = ReadMetadataAsync(provider, profileId, cancellationToken);
        var lockTask = ReadLockAsync(provider, profileId, cancellationToken);
        await Task.WhenAll(metaTask, lockTask).ConfigureAwait(false);

        var metadata = metaTask.Result;
        var currentLock = lockTask.Result;
        var now = _utcNow();

        var isLocked = currentLock is not null;
        var isExpired = currentLock is not null && currentLock.IsExpired(now);
        var isOther = currentLock is not null &&
                      !isExpired &&
                      !string.Equals(currentLock.MachineId, settings.MachineId, StringComparison.OrdinalIgnoreCase);

        ProfileCloudSyncState state;
        string? message = null;

        if (currentLock is not null && isExpired)
        {
            state = ProfileCloudSyncState.LockExpired;
            message = $"Expired lock from '{currentLock.MachineId}' ({currentLock.ExpiresAtUtc:u}).";
        }
        else if (isOther)
        {
            state = ProfileCloudSyncState.LockedByOther;
            message = $"Locked by '{currentLock!.MachineId}' until {currentLock.ExpiresAtUtc:u}.";
        }
        else if (currentLock is not null)
        {
            state = ProfileCloudSyncState.LockedByMe;
            message = $"Locked by this machine ({currentLock.Operation}).";
        }
        else if (metadata is not null)
        {
            state = ProfileCloudSyncState.Synced;
            message = $"Last synced by '{metadata.MachineId}' at {metadata.SyncedAtUtc:u}.";
        }
        else
        {
            state = ProfileCloudSyncState.NotSynced;
            message = "Not yet backed up to cloud.";
        }

        return new ProfileSyncStatus(
            ProfileId: profileId,
            State: state,
            HasRemoteBackup: metadata is not null,
            LastSyncedAtUtc: metadata?.SyncedAtUtc,
            LastSyncedByMachine: metadata?.MachineId,
            RemoteSizeBytes: metadata?.ArchiveSizeBytes ?? 0,
            SavingsPercent: metadata?.SavingsPercent ?? 0,
            IsLocked: isLocked,
            IsLockedByOtherMachine: isOther,
            IsLockExpired: isExpired,
            LockOwnerMachineId: currentLock?.MachineId,
            LockExpiresAtUtc: currentLock?.ExpiresAtUtc,
            Message: message);
    }

    private async Task<(ProfileSyncLock? Lock, CloudSyncOperationResult? Conflict)> AcquireLockAsync(
        ICloudStorageProvider provider,
        Guid profileId,
        CloudSyncSettings settings,
        string operation,
        bool forceUnlock,
        CancellationToken cancellationToken)
    {
        var now = _utcNow();
        var existing = await ReadLockAsync(provider, profileId, cancellationToken).ConfigureAwait(false);
        if (existing is not null &&
            !forceUnlock &&
            !existing.IsExpired(now) &&
            !string.Equals(existing.MachineId, settings.MachineId, StringComparison.OrdinalIgnoreCase))
        {
            return (null, new CloudSyncOperationResult(
                false,
                profileId,
                $"Profile is locked by machine '{existing.MachineId}' until {existing.ExpiresAtUtc:u}. Use Force Unlock if that machine crashed.",
                IsLockConflict: true,
                LockOwnerMachineId: existing.MachineId,
                LockExpiresAtUtc: existing.ExpiresAtUtc));
        }

        var newLock = new ProfileSyncLock(
            ProfileId: profileId,
            MachineId: settings.MachineId,
            LockToken: Guid.NewGuid().ToString("N"),
            AcquiredAtUtc: now,
            ExpiresAtUtc: now + settings.LockLeaseDuration,
            Operation: operation);

        await WriteLockAsync(provider, newLock, cancellationToken).ConfigureAwait(false);

        // Read-after-write verification detects concurrent lock races on object stores without native CAS.
        var confirmed = await ReadLockAsync(provider, profileId, cancellationToken).ConfigureAwait(false);
        if (confirmed is null || !string.Equals(confirmed.LockToken, newLock.LockToken, StringComparison.Ordinal))
        {
            var winner = confirmed?.MachineId ?? "another machine";
            return (null, new CloudSyncOperationResult(
                false,
                profileId,
                $"Lock acquisition conflict: '{winner}' acquired the lock concurrently.",
                IsLockConflict: true,
                LockOwnerMachineId: confirmed?.MachineId,
                LockExpiresAtUtc: confirmed?.ExpiresAtUtc));
        }

        return (newLock, null);
    }

    private async Task RunLeaseRenewalLoopAsync(
        ICloudStorageProvider provider,
        ProfileSyncLock currentLock,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Max(5000, leaseDuration.TotalMilliseconds / 3.0));
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
                var existing = await ReadLockAsync(provider, currentLock.ProfileId, cancellationToken).ConfigureAwait(false);
                if (existing is null || !string.Equals(existing.LockToken, currentLock.LockToken, StringComparison.Ordinal))
                {
                    return;
                }

                var renewed = existing with { ExpiresAtUtc = _utcNow() + leaseDuration };
                await WriteLockAsync(provider, renewed, cancellationToken).ConfigureAwait(false);
                _ownedLocks[currentLock.ProfileId] = renewed;
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when transfer finishes.
        }
        catch
        {
            // Renewal failure is non-fatal; operation continues within existing lease.
        }
    }

    private static async Task ReleaseLockIfOwnedAsync(
        ICloudStorageProvider provider,
        Guid profileId,
        string expectedToken,
        CancellationToken cancellationToken)
    {
        try
        {
            var existing = await ReadLockAsync(provider, profileId, cancellationToken).ConfigureAwait(false);
            if (existing is not null && string.Equals(existing.LockToken, expectedToken, StringComparison.Ordinal))
            {
                await provider.DeleteObjectAsync(GetLockKey(profileId), cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            // Best-effort release; lease TTL prevents permanent deadlock.
        }
    }

    private static async Task<ProfileCloudMetadata?> ReadMetadataAsync(
        ICloudStorageProvider provider,
        Guid profileId,
        CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        var found = await provider.GetObjectAsync(GetMetadataKey(profileId), ms, cancellationToken).ConfigureAwait(false);
        if (!found || ms.Length == 0)
        {
            return null;
        }

        return JsonSerializer.Deserialize<ProfileCloudMetadata>(ms.ToArray(), JsonOptions);
    }

    private static async Task<ProfileSyncLock?> ReadLockAsync(
        ICloudStorageProvider provider,
        Guid profileId,
        CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        var found = await provider.GetObjectAsync(GetLockKey(profileId), ms, cancellationToken).ConfigureAwait(false);
        if (!found || ms.Length == 0)
        {
            return null;
        }

        return JsonSerializer.Deserialize<ProfileSyncLock>(ms.ToArray(), JsonOptions);
    }

    private static async Task WriteLockAsync(
        ICloudStorageProvider provider,
        ProfileSyncLock lockRecord,
        CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(lockRecord, JsonOptions);
        await using var ms = new MemoryStream(bytes, writable: false);
        await provider.PutObjectAsync(
            GetLockKey(lockRecord.ProfileId),
            ms,
            "application/json",
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> GetOrEmptyAsync(string key, CancellationToken cancellationToken) =>
        await _settingsRepository.GetAsync(key, cancellationToken).ConfigureAwait(false) ?? string.Empty;

    private bool IsProfileRunning(Guid profileId) =>
        _browserLauncher?.GetSession(profileId) is not null;

    private static string GenerateDefaultMachineId()
    {
        var host = Environment.MachineName;
        var safeHost = new string(host.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());
        if (string.IsNullOrEmpty(safeHost))
        {
            safeHost = "machine";
        }

        return $"{safeHost}-{Guid.NewGuid().ToString("N")[..6]}";
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024d:0.0} KB";
        }

        return $"{bytes / (1024d * 1024d):0.0} MB";
    }

    private static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(fs, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await ReleaseOwnedLocksAsync(CancellationToken.None).ConfigureAwait(false);
    }
}
