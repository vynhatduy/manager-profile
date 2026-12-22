using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.CloudSync;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ManagerProfile.Infra.Tests;

public sealed class CloudSyncIntegrationTests : IAsyncLifetime
{
    private const string Bucket = "mp-sync-bucket";
    private const string AccessKey = "TESTACCESSKEY";
    private const string SecretKey = "TESTSECRETKEY1234567890";
    private const string Region = "auto";

    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-cloud-sync-test-{Guid.NewGuid():N}");
    private readonly ConcurrentDictionary<string, (byte[] Data, string ContentType, DateTimeOffset LastModified)> _objects = new(StringComparer.Ordinal);
    private WebApplication? _s3Server;
    private string _s3Endpoint = string.Empty;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_tempRoot);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _s3Server = builder.Build();

        _s3Server.Run(HandleS3RequestAsync);
        await _s3Server.StartAsync();

        var addresses = _s3Server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        _s3Endpoint = addresses.Addresses.First();
    }

    [Fact]
    public async Task EndToEnd_PushPull_LockConflict_LeaseExpiry_ForceUnlock_RunningGuard_AndCorruptionProtection()
    {
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset Clock() => now;

        await using var machineA = await CreateMachineAsync("machine-A", Clock);
        await using var machineB = await CreateMachineAsync("machine-B", Clock);

        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            Name = "Synced Chrome",
            BrowserEngine = BrowserEngineType.Chrome,
            UserDataDir = string.Empty,
        };
        profile.UserDataDir = machineA.Storage.GetUserDataDirectory(profile.Id, profile.BrowserEngine);
        await machineA.Profiles.CreateAsync(profile);

        // Mirror same profile DB record on Machine B (empty user-data-dir initially).
        var profileB = new Profile
        {
            Id = profile.Id,
            Name = profile.Name,
            BrowserEngine = profile.BrowserEngine,
            UserDataDir = machineB.Storage.GetUserDataDirectory(profile.Id, profile.BrowserEngine),
        };
        await machineB.Profiles.CreateAsync(profileB);

        // Populate Machine A user-data-dir with important state + heavy cache.
        var dirA = await machineA.Storage.CreateUserDataDirectoryAsync(profile.Id, profile.BrowserEngine);
        await File.WriteAllTextAsync(Path.Combine(dirA, "Default", "Cookies"), "auth=token-xyz");
        await File.WriteAllTextAsync(Path.Combine(dirA, "Default", "Preferences"), "{\"theme\":\"dark\"}");
        var cacheDir = Path.Combine(dirA, "Default", "Cache");
        Directory.CreateDirectory(cacheDir);
        var rng = new Random(7);
        var noise = new byte[512 * 1024];
        rng.NextBytes(noise);
        await File.WriteAllBytesAsync(Path.Combine(cacheDir, "big_cache.bin"), noise);

        // 0. TestConnection succeeds with valid credentials, fails with bad secret.
        var validSettings = await machineA.Sync.LoadSettingsAsync();
        var connOk = await machineA.Sync.TestConnectionAsync(validSettings);
        Assert.True(connOk.Success, connOk.Message);

        var badSettings = validSettings.Clone();
        badSettings.S3SecretAccessKey = "WRONG-SECRET";
        var connBad = await machineA.Sync.TestConnectionAsync(badSettings);
        Assert.False(connBad.Success);

        // 1. Machine A pushes profile cleanly and releases lock.
        var pushA = await machineA.Sync.PushProfileAsync(profile.Id);
        Assert.True(pushA.Success, pushA.Message);
        Assert.NotNull(pushA.Metadata);
        Assert.True(pushA.Archive!.SavingsPercent >= 70.0);
        Assert.False(_objects.ContainsKey($"{Bucket}/{CloudSyncService.GetLockKey(profile.Id)}"));

        // 2. Machine B pulls into fresh empty directory cleanly.
        var pullB = await machineB.Sync.PullProfileAsync(profile.Id);
        Assert.True(pullB.Success, pullB.Message);
        var dirB = machineB.Storage.GetUserDataDirectory(profile.Id, profile.BrowserEngine);
        Assert.Equal("auth=token-xyz", await File.ReadAllTextAsync(Path.Combine(dirB, "Default", "Cookies")));
        Assert.False(Directory.Exists(Path.Combine(dirB, "Default", "Cache")));

        // 3. Machine A holds an active lock -> Machine B is blocked with clear conflict error.
        var activeLock = new ProfileSyncLock(profile.Id, "machine-A", "tok-a", now, now.AddMinutes(5), "session");
        _objects[$"{Bucket}/{CloudSyncService.GetLockKey(profile.Id)}"] = (
            JsonSerializer.SerializeToUtf8Bytes(activeLock, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower }),
            "application/json",
            now);

        var statusB = await machineB.Sync.GetSyncStatusAsync(profile.Id);
        Assert.Equal(ProfileCloudSyncState.LockedByOther, statusB.State);
        Assert.True(statusB.IsLockedByOtherMachine);
        Assert.Equal("machine-A", statusB.LockOwnerMachineId);

        var blockedPush = await machineB.Sync.PushProfileAsync(profile.Id);
        Assert.False(blockedPush.Success);
        Assert.True(blockedPush.IsLockConflict);
        Assert.Contains("machine-A", blockedPush.Message);

        var blockedPull = await machineB.Sync.PullProfileAsync(profile.Id);
        Assert.False(blockedPull.Success);
        Assert.True(blockedPull.IsLockConflict);

        // 4. Force Unlock clears Machine A's lock so Machine B can push.
        var unlock = await machineB.Sync.ForceUnlockAsync(profile.Id);
        Assert.True(unlock.Success, unlock.Message);
        var pushAfterUnlock = await machineB.Sync.PushProfileAsync(profile.Id);
        Assert.True(pushAfterUnlock.Success, pushAfterUnlock.Message);

        // 5. Expired lease allows takeover without Force Unlock.
        var expiredLock = new ProfileSyncLock(profile.Id, "machine-A", "tok-old", now.AddMinutes(-10), now.AddMinutes(-1), "session");
        _objects[$"{Bucket}/{CloudSyncService.GetLockKey(profile.Id)}"] = (
            JsonSerializer.SerializeToUtf8Bytes(expiredLock, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower }),
            "application/json",
            now);

        var statusExpired = await machineB.Sync.GetSyncStatusAsync(profile.Id);
        Assert.Equal(ProfileCloudSyncState.LockExpired, statusExpired.State);
        var pushAfterExpiry = await machineB.Sync.PushProfileAsync(profile.Id);
        Assert.True(pushAfterExpiry.Success, pushAfterExpiry.Message);

        // 6. Running-profile guard rejects push and pull.
        machineB.Launcher.RunningProfileIds.Add(profile.Id);
        var runningPush = await machineB.Sync.PushProfileAsync(profile.Id);
        Assert.False(runningPush.Success);
        Assert.Contains("running", runningPush.Message, StringComparison.OrdinalIgnoreCase);
        machineB.Launcher.RunningProfileIds.Remove(profile.Id);

        // 7. Corrupt remote archive fails SHA-256 and leaves Machine B local directory intact.
        var archiveKey = $"{Bucket}/{CloudSyncService.GetArchiveKey(profile.Id)}";
        var original = _objects[archiveKey];
        var tampered = (byte[])original.Data.Clone();
        tampered[^1] ^= 0xFF;
        _objects[archiveKey] = (tampered, original.ContentType, now);

        var corruptPull = await machineB.Sync.PullProfileAsync(profile.Id);
        Assert.False(corruptPull.Success);
        Assert.Contains("SHA-256", corruptPull.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("auth=token-xyz", await File.ReadAllTextAsync(Path.Combine(dirB, "Default", "Cookies")));
    }

    [Fact]
    public void SftpStorageProvider_RejectsInvalidConfigAndTraversalKeys()
    {
        Assert.Throws<ArgumentException>(() => new SftpStorageProvider(new CloudSyncSettings
        {
            ProviderKind = CloudStorageProviderKind.Sftp,
            SftpHost = "",
            SftpUsername = "root",
            SftpPassword = "pw",
        }));

        Assert.Throws<ArgumentException>(() => SftpStorageProvider.ResolveRemotePath("/profiles", "../secret"));
        Assert.Equal("/profiles/locks/abc.lock.json", SftpStorageProvider.ResolveRemotePath("/profiles/", "locks/abc.lock.json"));
    }

    private async Task<MachineHarness> CreateMachineAsync(string machineId, Func<DateTimeOffset> clock)
    {
        var machineRoot = Path.Combine(_tempRoot, machineId);
        Directory.CreateDirectory(machineRoot);
        var dbPath = Path.Combine(machineRoot, "app.db");
        var profilesRoot = Path.Combine(machineRoot, "profiles");
        Directory.CreateDirectory(profilesRoot);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        var migrator = new DatabaseMigrator(connFactory);
        await migrator.InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settingsRepo = new SqliteAppSettingsRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesRoot), profiles, extensions);
        var launcher = new FakeLauncher();
        var archive = new ProfileArchiveService(utcNow: clock);
        var providerFactory = new CloudStorageProviderFactory(utcNow: clock);
        var sync = new CloudSyncService(settingsRepo, profiles, storage, archive, providerFactory, launcher, clock);

        await sync.SaveSettingsAsync(new CloudSyncSettings
        {
            Enabled = true,
            ProviderKind = CloudStorageProviderKind.S3Compatible,
            MachineId = machineId,
            LockLeaseSeconds = 300,
            S3Endpoint = _s3Endpoint,
            S3Region = Region,
            S3Bucket = Bucket,
            S3AccessKeyId = AccessKey,
            S3SecretAccessKey = SecretKey,
            S3UsePathStyle = true,
        });

        return new MachineHarness(connFactory, profiles, storage, launcher, sync);
    }

    private async Task HandleS3RequestAsync(HttpContext context)
    {
        var auth = context.Request.Headers.Authorization.ToString();
        var amzDate = context.Request.Headers["x-amz-date"].ToString();
        var payloadHash = context.Request.Headers["x-amz-content-sha256"].ToString();

        if (!auth.StartsWith("AWS4-HMAC-SHA256 ", StringComparison.Ordinal) ||
            string.IsNullOrEmpty(amzDate) ||
            !DateTimeOffset.TryParseExact(amzDate, "yyyyMMdd'T'HHmmss'Z'", null, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsedTs))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        // Rebuild signature with server's known secret key to enforce strict SigV4 validation.
        var reqUri = new Uri($"{context.Request.Scheme}://{context.Request.Host}{context.Request.Path}{context.Request.QueryString}");
        var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in context.Request.Headers)
        {
            if (h.Key.StartsWith("x-amz-meta-", StringComparison.OrdinalIgnoreCase))
            {
                extra[h.Key] = h.Value.ToString();
            }
        }

        var expected = AwsSigV4Signer.Sign(
            context.Request.Method,
            reqUri,
            Region,
            "s3",
            AccessKey,
            SecretKey,
            parsedTs,
            payloadHash,
            extra);

        if (!string.Equals(auth, expected.AuthorizationHeader, StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsync("SignatureDoesNotMatch");
            return;
        }

        var path = context.Request.Path.Value?.TrimStart('/') ?? string.Empty;
        if (context.Request.Method == HttpMethods.Get && context.Request.Query.ContainsKey("list-type"))
        {
            var prefix = context.Request.Query["prefix"].ToString();
            var ns = XNamespace.Get("http://s3.amazonaws.com/doc/2006-03-01/");
            var contents = _objects
                .Where(kv => kv.Key.StartsWith($"{Bucket}/{prefix}", StringComparison.Ordinal))
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new XElement(ns + "Contents",
                    new XElement(ns + "Key", kv.Key[(Bucket.Length + 1)..]),
                    new XElement(ns + "LastModified", kv.Value.LastModified.ToString("O")),
                    new XElement(ns + "Size", kv.Value.Data.Length)))
                .ToArray();

            var doc = new XDocument(
                new XElement(ns + "ListBucketResult",
                    new XElement(ns + "Name", Bucket),
                    new XElement(ns + "IsTruncated", "false"),
                    contents));

            context.Response.ContentType = "application/xml";
            await context.Response.WriteAsync(doc.ToString());
            return;
        }

        if (context.Request.Method == HttpMethods.Put)
        {
            using var ms = new MemoryStream();
            await context.Request.Body.CopyToAsync(ms);
            _objects[path] = (ms.ToArray(), context.Request.ContentType ?? "application/octet-stream", DateTimeOffset.UtcNow);
            context.Response.StatusCode = StatusCodes.Status200OK;
            return;
        }

        if (context.Request.Method == HttpMethods.Get)
        {
            if (!_objects.TryGetValue(path, out var item))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            context.Response.ContentType = item.ContentType;
            context.Response.ContentLength = item.Data.Length;
            await context.Response.Body.WriteAsync(item.Data);
            return;
        }

        if (context.Request.Method == HttpMethods.Head)
        {
            if (!_objects.TryGetValue(path, out var item))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            context.Response.ContentType = item.ContentType;
            context.Response.ContentLength = item.Data.Length;
            context.Response.StatusCode = StatusCodes.Status200OK;
            return;
        }

        if (context.Request.Method == HttpMethods.Delete)
        {
            context.Response.StatusCode = _objects.TryRemove(path, out _)
                ? StatusCodes.Status204NoContent
                : StatusCodes.Status404NotFound;
            return;
        }

        context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
    }

    public async Task DisposeAsync()
    {
        if (_s3Server is not null)
        {
            await _s3Server.StopAsync();
            await _s3Server.DisposeAsync();
        }

        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    private sealed class MachineHarness(
        SqliteConnectionFactory connFactory,
        IProfileRepository profiles,
        IProfileStorageService storage,
        FakeLauncher launcher,
        CloudSyncService sync) : IAsyncDisposable
    {
        public IProfileRepository Profiles { get; } = profiles;
        public IProfileStorageService Storage { get; } = storage;
        public FakeLauncher Launcher { get; } = launcher;
        public CloudSyncService Sync { get; } = sync;

        public async ValueTask DisposeAsync()
        {
            await Sync.DisposeAsync();
            connFactory.ClearPools();
        }
    }

    private sealed class FakeLauncher : IBrowserLauncher
    {
        public HashSet<Guid> RunningProfileIds { get; } = [];
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped { add { } remove { } }
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => [];

        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(RunningProfileIds.Remove(profileId));

        public Task StopAllAsync(CancellationToken cancellationToken = default)
        {
            RunningProfileIds.Clear();
            return Task.CompletedTask;
        }

        public IBrowserLaunchSession? GetSession(Guid profileId) =>
            RunningProfileIds.Contains(profileId) ? new DummySession(profileId) : null;

        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class DummySession(Guid profileId) : IBrowserLaunchSession
    {
        public Guid ProfileId { get; } = profileId;
        public BrowserEngineType EngineType => BrowserEngineType.Chrome;
        public int ProcessId => 1234;
        public int RemoteDebuggingPort => 9222;
        public string WebSocketDebuggerUrl => "ws://127.0.0.1:9222";
        public int? LocalProxyPort => null;
        public string UserDataDir => "/tmp/udd";
        public DateTimeOffset StartedAt => DateTimeOffset.UtcNow;
        public bool IsRunning => true;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
