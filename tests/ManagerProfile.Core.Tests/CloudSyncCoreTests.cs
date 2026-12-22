using ManagerProfile.Core.Models;
using ManagerProfile.Core.Storage;

namespace ManagerProfile.Core.Tests;

public sealed class CloudSyncCoreTests
{
    [Theory]
    [InlineData("Cache")]
    [InlineData("Default/Cache")]
    [InlineData("Default/cache/Cache_Data")]
    [InlineData("Default/Code Cache")]
    [InlineData("Default/GPUCache")]
    [InlineData("GrShaderCache")]
    [InlineData("Default/DawnCache")]
    [InlineData("ShaderCache")]
    [InlineData("Crashpad")]
    [InlineData("Default/Service Worker/CacheStorage")]
    [InlineData("Default/Service Worker/CacheStorage/hash1")]
    [InlineData("default/service worker/cachestorage")]
    public void ProfileArchiveExcludeRules_ExcludesExpectedCacheDirectories(string path)
    {
        Assert.True(ProfileArchiveExcludeRules.IsExcludedDirectory(path));
    }

    [Theory]
    [InlineData("Default")]
    [InlineData("Default/Local Storage")]
    [InlineData("Default/Service Worker")]
    [InlineData("Default/Service Worker/ScriptCache")]
    [InlineData("ManagerProfile")]
    public void ProfileArchiveExcludeRules_KeepsImportantDirectories(string path)
    {
        Assert.False(ProfileArchiveExcludeRules.IsExcludedDirectory(path));
    }

    [Theory]
    [InlineData("SingletonLock")]
    [InlineData("SingletonSocket")]
    [InlineData("SingletonCookie")]
    [InlineData("Default/Cache/Cache_Data/f_000001")]
    [InlineData("Default/Code Cache/js/abc123")]
    [InlineData("Default/GPUCache/data_0")]
    [InlineData("Default/Service Worker/CacheStorage/hash/index")]
    [InlineData(".managerprofile-manifest.json")]
    public void ProfileArchiveExcludeRules_ExcludesExpectedFiles(string path)
    {
        Assert.True(ProfileArchiveExcludeRules.IsExcludedFile(path));
    }

    [Theory]
    [InlineData("Default/Cookies")]
    [InlineData("Default/Bookmarks")]
    [InlineData("Default/Preferences")]
    [InlineData("ManagerProfile/cookies.json")]
    [InlineData("Default/Service Worker/ScriptCache/index")]
    public void ProfileArchiveExcludeRules_KeepsImportantFiles(string path)
    {
        Assert.False(ProfileArchiveExcludeRules.IsExcludedFile(path));
    }

    [Fact]
    public void CloudSyncSettings_ValidatesS3AndSftpRules_AndLockExpiry()
    {
        var validS3 = new CloudSyncSettings
        {
            Enabled = true,
            ProviderKind = CloudStorageProviderKind.S3Compatible,
            S3Endpoint = "https://12345.r2.cloudflarestorage.com",
            S3Region = "auto",
            S3Bucket = "my-profiles",
            S3AccessKeyId = "AKIA123",
            S3SecretAccessKey = "SECRET456",
            LockLeaseSeconds = 300,
        };
        Assert.Empty(validS3.Validate(requireEnabled: true));

        var badS3 = new CloudSyncSettings
        {
            Enabled = true,
            ProviderKind = CloudStorageProviderKind.S3Compatible,
            S3Endpoint = "ftp://invalid",
            S3Bucket = "../escape",
            S3Region = "",
            S3AccessKeyId = "",
            S3SecretAccessKey = "",
            LockLeaseSeconds = 5,
        };
        Assert.True(badS3.Validate(requireEnabled: true).Count >= 5);

        var validSftp = new CloudSyncSettings
        {
            Enabled = true,
            ProviderKind = CloudStorageProviderKind.Sftp,
            SftpHost = "vps.example.com",
            SftpPort = 2222,
            SftpUsername = "syncuser",
            SftpPrivateKeyPath = "/home/user/.ssh/id_ed25519",
            SftpBasePath = "/data/profiles",
        };
        Assert.Empty(validSftp.Validate(requireEnabled: true));

        var badSftp = new CloudSyncSettings
        {
            Enabled = true,
            ProviderKind = CloudStorageProviderKind.Sftp,
            SftpHost = "",
            SftpPort = 70000,
            SftpUsername = "",
            SftpBasePath = "/a/../b",
        };
        Assert.True(badSftp.Validate(requireEnabled: true).Count >= 5);

        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var activeLock = new ProfileSyncLock(Guid.NewGuid(), "pc-1", "tok", now.AddMinutes(-1), now.AddSeconds(1), "push");
        var expiredLock = new ProfileSyncLock(Guid.NewGuid(), "pc-1", "tok", now.AddMinutes(-5), now, "push");
        Assert.False(activeLock.IsExpired(now));
        Assert.True(expiredLock.IsExpired(now));
    }
}
