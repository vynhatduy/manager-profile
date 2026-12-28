using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ManagerProfile.Api;
using ManagerProfile.Api.Models;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Security;
using ManagerProfile.Infrastructure.Browsers;
using ManagerProfile.Infrastructure.CloudSync;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Launching;
using ManagerProfile.Infrastructure.Proxies;
using ManagerProfile.Infrastructure.Storage;
using ManagerProfile.Platform.Browsers;

namespace ManagerProfile.Infra.Tests;

public sealed class Wave1SecurityAndProxySafetyTests
{
    [Fact]
    public async Task V007ToV008Migration_PreservesExistingProxies_AndAddsRotateColumns()
    {
        var tempDir = CreateTempDir();
        var dbPath = Path.Combine(tempDir, "upgrade-v8.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            var v7Migrator = new DatabaseMigrator(factory, [
                new V001InitialSchema(),
                new V002AddResourceLimits(),
                new V003AddAutomationScheduler(),
                new V004AddStartupUrls(),
                new V005AddCloudPhones(),
                new V006AddRedroidProvider(),
                new V007AddPhoneRamModeAndBootstrapApps(),
            ]);
            await v7Migrator.InitializeAsync();
            Assert.Equal(7, await v7Migrator.GetCurrentSchemaVersionAsync());

            var proxyId = Guid.NewGuid();
            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO Proxies (
                        Id, Name, ProxyType, Host, Port, Username, Password, Status, CreatedAt, UpdatedAt
                    ) VALUES (
                        $id, 'Legacy Proxy', 'Http', '10.0.0.1', 8080, 'u', 'legacy-plain-pw', 'Unknown', $now, $now
                    );
                    """;
                cmd.Parameters.AddWithValue("$id", proxyId.ToString("D"));
                cmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
                await cmd.ExecuteNonQueryAsync();
            }

            var latest = new DatabaseMigrator(factory);
            await latest.InitializeAsync();
            Assert.Equal(11, await latest.GetCurrentSchemaVersionAsync());

            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var repo = new SqliteProxyRepository(factory, protector);

            // Reads legacy plaintext transparently.
            var loaded = await repo.GetByIdAsync(proxyId);
            Assert.NotNull(loaded);
            Assert.Equal("Legacy Proxy", loaded!.Name);
            Assert.Equal("legacy-plain-pw", loaded.Password);
            Assert.Null(loaded.RotateIpUrl);
            Assert.Null(loaded.LastRotatedAtUtc);

            // Next write encrypts password and persists RotateIpUrl without mutating caller object.
            loaded.RotateIpUrl = "https://rotate.example.com/hook?id=1";
            Assert.True(await repo.UpdateAsync(loaded));
            Assert.Equal("legacy-plain-pw", loaded.Password);

            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Password, RotateIpUrl FROM Proxies WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", proxyId.ToString("D"));
                await using var reader = await cmd.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.StartsWith("enc:v1:gcm:", reader.GetString(0), StringComparison.Ordinal);
                Assert.Equal("https://rotate.example.com/hook?id=1", reader.GetString(1));
            }

            var reloaded = await repo.GetByIdAsync(proxyId);
            Assert.Equal("legacy-plain-pw", reloaded!.Password);
            Assert.Equal("https://rotate.example.com/hook?id=1", reloaded.RotateIpUrl);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task SecretProtector_EncryptsAppSettings_RemoteNodes_AndSupportsLegacyPlaintext()
    {
        var tempDir = CreateTempDir();
        var dbPath = Path.Combine(tempDir, "secrets.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var settings = new SqliteAppSettingsRepository(factory, protector);
            var nodes = new SqliteAppSettingsRemoteNodeRepository(settings, protector);

            // Seed legacy plaintext directly in SQLite.
            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO AppSettings (Key, Value, UpdatedAt)
                    VALUES ('api.key', 'legacy-api-key', $now)
                    ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
                    """;
                cmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
                await cmd.ExecuteNonQueryAsync();
            }

            // Reads legacy plaintext cleanly.
            Assert.Equal("legacy-api-key", await settings.GetAsync("api.key"));

            // Writing sensitive keys stores enc:v1:gcm: ciphertext in SQLite.
            await settings.SetAsync("api.key", "new-api-secret");
            await settings.SetAsync(CloudSyncSettings.S3SecretAccessKeyKey, "s3-secret");
            await settings.SetAsync(CloudSyncSettings.EncryptionPassphraseKey, "e2e-pass");
            await settings.SetAsync("ui.theme", "Dark"); // non-sensitive stays plaintext

            Assert.Equal("new-api-secret", await settings.GetAsync("api.key"));
            Assert.Equal("s3-secret", await settings.GetAsync(CloudSyncSettings.S3SecretAccessKeyKey));
            Assert.Equal("e2e-pass", await settings.GetAsync(CloudSyncSettings.EncryptionPassphraseKey));

            var rawRepo = new SqliteAppSettingsRepository(factory, secretProtector: null);
            Assert.StartsWith("enc:v1:gcm:", await rawRepo.GetAsync("api.key"), StringComparison.Ordinal);
            Assert.StartsWith("enc:v1:gcm:", await rawRepo.GetAsync(CloudSyncSettings.S3SecretAccessKeyKey), StringComparison.Ordinal);
            Assert.StartsWith("enc:v1:gcm:", await rawRepo.GetAsync(CloudSyncSettings.EncryptionPassphraseKey), StringComparison.Ordinal);
            Assert.Equal("Dark", await rawRepo.GetAsync("ui.theme"));

            // RemoteNode.ApiKey encrypted inside JSON while caller object remains plaintext.
            var node = new RemoteNode
            {
                Name = "VPS 1",
                BaseUrl = "http://10.0.0.5:19995",
                ApiKey = "node-secret-key",
            };
            await nodes.UpsertAsync(node);
            Assert.Equal("node-secret-key", node.ApiKey);

            var rawNodeJson = await rawRepo.GetAsync(RemoteNode.SettingsKey);
            Assert.NotNull(rawNodeJson);
            Assert.DoesNotContain("node-secret-key", rawNodeJson!, StringComparison.Ordinal);
            Assert.Contains("enc:v1:gcm:", rawNodeJson!, StringComparison.Ordinal);

            var loadedNodes = await nodes.GetAllAsync();
            Assert.Single(loadedNodes);
            Assert.Equal("node-secret-key", loadedNodes[0].ApiKey);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task CoreManagerOptions_ResolvesConfiguredCoresDir_AndUpdatesLive()
    {
        var tempDir = CreateTempDir();
        var dbPath = Path.Combine(tempDir, "cores.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var settings = new SqliteAppSettingsRepository(factory);

            var defaultResolved = await CoreManagerOptions.ResolveConfiguredCoresDirectoryAsync(settings);
            Assert.Equal(CoreManagerOptions.GetDefaultCoresDirectory(), defaultResolved);

            var customCores = Path.Combine(tempDir, "custom-cores");
            await settings.SetAsync(CoreManagerOptions.CoresDirSettingKey, customCores);

            var resolved = await CoreManagerOptions.ResolveConfiguredCoresDirectoryAsync(settings);
            Assert.Equal(Path.GetFullPath(customCores), resolved);

            var opts = new CoreManagerOptions();
            opts.UpdateCoresDirectory(resolved);
            Assert.Equal(Path.GetFullPath(customCores), opts.CoresDirectory);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task CloudSync_E2EEncryption_PushPullRoundTrip_AndWrongPassphrasePreservesLocalData()
    {
        var tempDir = CreateTempDir();
        var dbPath = Path.Combine(tempDir, "cloud-e2e.db");
        var profilesRoot = Path.Combine(tempDir, "profiles");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var profiles = new SqliteProfileRepository(factory);
            var extensions = new SqliteExtensionRepository(factory);
            var settings = new SqliteAppSettingsRepository(factory, new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key")));
            var storageProvider = new ProfileStoragePathProvider(profilesRoot);
            var storage = new ProfileStorageService(storageProvider, profiles, extensions);
            var archiveService = new ProfileArchiveService();

            var profileId = Guid.NewGuid();
            var userDataDir = await storage.CreateUserDataDirectoryAsync(profileId, BrowserEngineType.Chrome);
            var cookiesPath = Path.Combine(userDataDir, "Default", "Cookies.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(cookiesPath)!);
            await File.WriteAllTextAsync(cookiesPath, "secret-cookie-value-xyz");

            var profile = await profiles.CreateAsync(new Profile
            {
                Id = profileId,
                Name = "E2E Profile",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = userDataDir,
                FingerprintSeed = "seed-e2e",
            });

            var store = new InMemoryCloudStore();
            await using var sync = new CloudSyncService(
                settings, profiles, storage, archiveService, new InMemoryCloudFactory(store));

            await sync.SaveSettingsAsync(new CloudSyncSettings
            {
                Enabled = true,
                ProviderKind = CloudStorageProviderKind.S3Compatible,
                MachineId = "machine-1",
                S3Endpoint = "https://s3.example.com",
                S3Region = "auto",
                S3Bucket = "bucket",
                S3AccessKeyId = "ak",
                S3SecretAccessKey = "sk",
                EnableClientEncryption = true,
                EncryptionPassphrase = "CorrectHorseBatteryStaple!",
            });

            var pushResult = await sync.PushProfileAsync(profile.Id);
            Assert.True(pushResult.Success, pushResult.Message);
            Assert.NotNull(pushResult.Metadata);
            Assert.True(pushResult.Metadata!.IsEncrypted);

            var uploadedBytes = store.Objects[CloudSyncService.GetArchiveKey(profile.Id)];
            var magic = Encoding.ASCII.GetBytes("MPENC01\0");
            Assert.True(uploadedBytes.AsSpan(0, magic.Length).SequenceEqual(magic));

            // Replace local file to verify wrong passphrase leaves it intact.
            await File.WriteAllTextAsync(cookiesPath, "local-safe-content");

            var wrongSettings = await sync.LoadSettingsAsync();
            wrongSettings.EncryptionPassphrase = "WRONG-PASSPHRASE";
            await sync.SaveSettingsAsync(wrongSettings);

            var wrongPull = await sync.PullProfileAsync(profile.Id);
            Assert.False(wrongPull.Success);
            Assert.Contains("sai passphrase", wrongPull.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("local-safe-content", await File.ReadAllTextAsync(cookiesPath));

            // Right passphrase restores original content cleanly.
            var rightSettings = await sync.LoadSettingsAsync();
            rightSettings.EncryptionPassphrase = "CorrectHorseBatteryStaple!";
            await sync.SaveSettingsAsync(rightSettings);

            var rightPull = await sync.PullProfileAsync(profile.Id);
            Assert.True(rightPull.Success, rightPull.Message);
            Assert.Equal("secret-cookie-value-xyz", await File.ReadAllTextAsync(cookiesPath));
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task ChromiumLauncher_KillSwitch_BlocksDeadProxy_AllowsBypass_AndSyncsFreshGeoIp()
    {
        var tempDir = CreateTempDir();
        try
        {
            var fakeExe = Path.Combine(tempDir, "chrome");
            await File.WriteAllTextAsync(fakeExe, "stub");
            var probe = new FakeFileProbe([fakeExe]);

            var startCount = 0;
            var starter = new FakeProcessStarter((_, _) =>
            {
                Interlocked.Increment(ref startCount);
                return new FakeProcessHandle(9001);
            });

            CdpEmulationOverrides? appliedOverrides = null;
            var checker = new StubProxyChecker(_ => new ProxyCheckResult(
                IsOnline: false,
                LatencyMs: null,
                ExitIp: null,
                CountryCode: null,
                Timezone: null,
                Locale: null,
                ErrorMessage: "407 Proxy Authentication Required",
                CheckedAt: DateTimeOffset.UtcNow));

            await using var bridge = new LocalProxyBridge();
            await using var launcher = new ChromiumLauncher(
                proxyBridge: bridge,
                cdpClientFactory: () => new FakeCdpClient(o => appliedOverrides = o),
                processStarter: starter,
                fileSystemProbe: probe,
                proxyChecker: checker);

            var profile = new Profile
            {
                Id = Guid.NewGuid(),
                Name = "KillSwitch Profile",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = Path.Combine(tempDir, "ud"),
                FingerprintSeed = "ks-seed",
            };
            var core = new BrowserCore
            {
                Name = "Chrome",
                EngineType = BrowserEngineType.Chrome,
                Version = "131.0.0",
                ExecutablePath = fakeExe,
                IsSystemBrowser = true,
            };
            var proxy = new ProxyServer
            {
                Id = Guid.NewGuid(),
                ProxyType = ProxyType.Http,
                Host = "127.0.0.1",
                Port = 8888,
            };

            // Dead proxy must block launch without calling process starter.
            var ex = await Assert.ThrowsAsync<ProxyUnreachableException>(() => launcher.LaunchAsync(new BrowserLaunchRequest
            {
                Profile = profile,
                BrowserCore = core,
                Proxy = proxy,
            }));
            Assert.Contains("Đã chặn mở trình duyệt", ex.Message, StringComparison.Ordinal);
            Assert.Equal(0, Volatile.Read(ref startCount));

            // BypassKillSwitch skips pre-launch check and launches.
            var bypassedSession = await launcher.LaunchAsync(new BrowserLaunchRequest
            {
                Profile = profile,
                BrowserCore = core,
                Proxy = proxy,
                BypassKillSwitch = true,
            });
            Assert.Equal(1, Volatile.Read(ref startCount));
            await bypassedSession.StopAsync();

            // Online proxy launches and applies fresh GeoIP (Timezone/Locale) via CDP.
            checker.CheckHandler = _ => new ProxyCheckResult(
                IsOnline: true,
                LatencyMs: 42,
                ExitIp: "203.0.113.9",
                CountryCode: "JP",
                Timezone: "Asia/Tokyo",
                Locale: "ja-JP",
                ErrorMessage: null,
                CheckedAt: DateTimeOffset.UtcNow);

            var onlineSession = await launcher.LaunchAsync(new BrowserLaunchRequest
            {
                Profile = profile,
                BrowserCore = core,
                Proxy = proxy,
            });
            Assert.Equal(2, Volatile.Read(ref startCount));
            Assert.NotNull(appliedOverrides);
            Assert.Equal("Asia/Tokyo", appliedOverrides!.TimezoneId);
            Assert.Equal("ja-JP", appliedOverrides.Locale);
            await onlineSession.StopAsync();
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task ProxyChecker_RotateIpAsync_CallsLocalHttpEndpoint_AndRefreshesGeoIp()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "rotate.db")));
        await using var listener = new SimpleLocalHttpServer();
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var proxies = new SqliteProxyRepository(factory);
            var proxy = await proxies.CreateAsync(new ProxyServer
            {
                ProxyType = ProxyType.Direct,
                Host = "127.0.0.1",
                Port = 80,
                RotateIpUrl = $"{listener.BaseUrl}/rotate?token=abc",
            });

            await using var bridge = new LocalProxyBridge();
            var checker = new ProxyCheckerService(
                bridge,
                proxies,
                geoIpProvider: new StubGeoIpProvider(new GeoIpInfo("198.51.100.77", "DE", "Europe/Berlin", "de-DE")));

            var result = await checker.RotateIpAsync(proxy.Id);
            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(1, listener.HitCount);
            Assert.Equal("198.51.100.77", result.CheckResult?.ExitIp);
            Assert.Equal("DE", result.CheckResult?.CountryCode);
            Assert.Equal("Europe/Berlin", result.CheckResult?.Timezone);

            var updated = await proxies.GetByIdAsync(proxy.Id);
            Assert.NotNull(updated);
            Assert.Equal(ProxyStatus.Online, updated!.Status);
            Assert.Equal("198.51.100.77", updated.LastIp);
            Assert.Equal("Europe/Berlin", updated.Timezone);
            Assert.NotNull(updated.LastRotatedAtUtc);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task LocalApiServer_AuthHotReload_KillSwitch502_AndRotateProxyEndpoint()
    {
        var tempDir = CreateTempDir();
        var dbPath = Path.Combine(tempDir, "api.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var profiles = new SqliteProfileRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var tags = new SqliteTagRepository(factory);
            var proxies = new SqliteProxyRepository(factory);
            var cores = new SqliteBrowserCoreRepository(factory);
            var extensions = new SqliteExtensionRepository(factory);
            var settings = new SqliteAppSettingsRepository(factory);
            var storageProvider = new ProfileStoragePathProvider(Path.Combine(tempDir, "profiles"));
            var storage = new ProfileStorageService(storageProvider, profiles, extensions);

            await settings.SetAsync(LocalApiOptions.RequireAuthSettingKey, "true");
            await settings.SetAsync(LocalApiOptions.ApiKeySettingKey, "initial-secret-key");

            var fakeExe = Path.Combine(tempDir, "chrome");
            await File.WriteAllTextAsync(fakeExe, "stub");
            var core = await cores.CreateAsync(new BrowserCore
            {
                Name = "Chrome",
                EngineType = BrowserEngineType.Chrome,
                Version = "131.0.0",
                ExecutablePath = fakeExe,
                IsSystemBrowser = true,
                IsInstalled = true,
                IsDefault = true,
            });
            var proxy = await proxies.CreateAsync(new ProxyServer
            {
                ProxyType = ProxyType.Http,
                Host = "127.0.0.1",
                Port = 9999,
                RotateIpUrl = "https://rotate.example.com/go",
            });
            var profile = await profiles.CreateAsync(new Profile
            {
                Name = "API Safety Profile",
                BrowserEngine = BrowserEngineType.Chrome,
                BrowserCoreId = core.Id,
                ProxyId = proxy.Id,
                UserDataDir = Path.Combine(tempDir, "ud"),
                FingerprintSeed = "api-seed",
            });

            var proxyChecker = new StubProxyChecker(
                _ => new ProxyCheckResult(false, null, null, null, null, null, "proxy down", DateTimeOffset.UtcNow),
                rotateHandler: id => new ProxyRotateResult(
                    true,
                    id,
                    "ok",
                    new ProxyCheckResult(true, 35, "203.0.113.55", "US", "America/New_York", "en-US", null, DateTimeOffset.UtcNow),
                    null,
                    DateTimeOffset.UtcNow));

            await using var bridge = new LocalProxyBridge();
            await using var launcher = new ChromiumLauncher(
                proxyBridge: bridge,
                cdpClientFactory: () => new FakeCdpClient(_ => { }),
                processStarter: new FakeProcessStarter((_, _) => new FakeProcessHandle(5151)),
                fileSystemProbe: new FakeFileProbe([fakeExe]),
                proxyChecker: proxyChecker,
                settingsRepository: settings,
                proxyRepository: proxies);

            await using var server = new LocalApiServer(new LocalApiDependencies
            {
                Profiles = profiles,
                Groups = groups,
                Tags = tags,
                Proxies = proxies,
                BrowserCores = cores,
                Extensions = extensions,
                AppSettings = settings,
                ProfileStorage = storage,
                FingerprintGenerator = new FingerprintGenerator(),
                BrowserLauncher = launcher,
                ProxyChecker = proxyChecker,
            }, new LocalApiOptions { Port = 0 });

            var baseUrl = await server.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(baseUrl) };

            // Missing key -> 401
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/health")).StatusCode);

            // Wrong key -> 401
            client.DefaultRequestHeaders.Add("X-API-Key", "wrong");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/health")).StatusCode);

            // Valid key -> 200
            client.DefaultRequestHeaders.Remove("X-API-Key");
            client.DefaultRequestHeaders.Add("X-API-Key", "initial-secret-key");
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/health")).StatusCode);

            // Kill-switch blocks start with 502 proxy_unreachable
            var startResp = await client.PostAsJsonAsync($"/api/v1/profiles/{profile.Id:D}/start", new { });
            Assert.Equal(HttpStatusCode.BadGateway, startResp.StatusCode);
            var errPayload = await startResp.Content.ReadFromJsonAsync<ApiErrorResponse>(LocalApiServer.JsonOptions);
            Assert.Equal("proxy_unreachable", errPayload?.Error);

            // Rotate proxy endpoint -> 200 with fresh IP
            var rotateResp = await client.PostAsync($"/api/v1/profiles/{profile.Id:D}/rotate-proxy", null);
            Assert.Equal(HttpStatusCode.OK, rotateResp.StatusCode);
            var rotated = await rotateResp.Content.ReadFromJsonAsync<RotateProxyResponse>(LocalApiServer.JsonOptions);
            Assert.NotNull(rotated);
            Assert.True(rotated!.Success);
            Assert.Equal("203.0.113.55", rotated.NewIp);

            // Hot reload auth config -> disable auth immediately
            server.UpdateAuthConfiguration(requireAuth: false, apiKey: null);
            client.DefaultRequestHeaders.Remove("X-API-Key");
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/health")).StatusCode);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ManagerProfileWave1Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupTempDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class InMemoryCloudStore
    {
        public ConcurrentDictionary<string, byte[]> Objects { get; } = new(StringComparer.Ordinal);
    }

    private sealed class InMemoryCloudFactory(InMemoryCloudStore store) : ICloudStorageProviderFactory
    {
        public ICloudStorageProvider Create(CloudSyncSettings settings) => new InMemoryCloudProvider(store);
    }

    private sealed class InMemoryCloudProvider(InMemoryCloudStore store) : ICloudStorageProvider
    {
        public CloudStorageProviderKind ProviderKind => CloudStorageProviderKind.S3Compatible;

        public async Task PutObjectAsync(string key, Stream content, string contentType, IReadOnlyDictionary<string, string>? metadata = null, CancellationToken cancellationToken = default)
        {
            using var ms = new MemoryStream();
            await content.CopyToAsync(ms, cancellationToken);
            store.Objects[key] = ms.ToArray();
        }

        public async Task<bool> GetObjectAsync(string key, Stream destination, CancellationToken cancellationToken = default)
        {
            if (!store.Objects.TryGetValue(key, out var bytes))
            {
                return false;
            }

            await destination.WriteAsync(bytes, cancellationToken);
            return true;
        }

        public Task<CloudObjectInfo?> HeadObjectAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(store.Objects.TryGetValue(key, out var bytes)
                ? new CloudObjectInfo(key, bytes.Length, DateTimeOffset.UtcNow, "etag")
                : null);

        public Task<bool> DeleteObjectAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(store.Objects.TryRemove(key, out _));

        public Task<IReadOnlyList<CloudObjectInfo>> ListObjectsAsync(string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CloudObjectInfo>>(store.Objects
                .Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal))
                .Select(kv => new CloudObjectInfo(kv.Key, kv.Value.Length, DateTimeOffset.UtcNow, "etag"))
                .ToArray());

        public Task<CloudConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new CloudConnectionTestResult(true, "ok"));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubProxyChecker(
        Func<ProxyServer, ProxyCheckResult> checkHandler,
        Func<Guid, ProxyRotateResult>? rotateHandler = null) : IProxyCheckerService
    {
        public Func<ProxyServer, ProxyCheckResult> CheckHandler { get; set; } = checkHandler;

        public Task<ProxyCheckResult> CheckAsync(ProxyServer proxy, CancellationToken cancellationToken = default) =>
            Task.FromResult(CheckHandler(proxy));

        public Task<ProxyCheckResult> CheckAndUpdateAsync(ProxyServer proxy, CancellationToken cancellationToken = default) =>
            Task.FromResult(CheckHandler(proxy));

        public Task<ProxyRotateResult> RotateIpAsync(Guid proxyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(rotateHandler is not null
                ? rotateHandler(proxyId)
                : new ProxyRotateResult(false, proxyId, null, null, "not configured", DateTimeOffset.UtcNow));
    }

    private sealed class StubGeoIpProvider(GeoIpInfo info) : IGeoIpProvider
    {
        public Task<GeoIpInfo> LookupAsync(HttpClient httpClient, CancellationToken cancellationToken = default) =>
            Task.FromResult(info);
    }

    private sealed class FakeFileProbe(IEnumerable<string> existingFiles) : IFileSystemProbe
    {
        private readonly HashSet<string> _files = new(existingFiles, StringComparer.Ordinal);
        public bool FileExists(string path) => _files.Contains(path);
        public bool DirectoryExists(string path) => Directory.Exists(path);
        public bool IsExecutable(string path) => _files.Contains(path);
        public void EnsureExecutable(string path) { }
        public void ApplyUnixPermissions(string path, int mode) { }
        public string? GetEnvironmentVariable(string name) => null;
        public string? GetHomeDirectory() => null;
        public IReadOnlyList<string> GetPathDirectories() => [];
    }

    private sealed class FakeProcessStarter(Func<string, IReadOnlyList<string>, IBrowserProcessHandle> startFunc) : IBrowserProcessStarter
    {
        public IBrowserProcessHandle Start(string executablePath, IReadOnlyList<string> arguments) =>
            startFunc(executablePath, arguments);
    }

    private sealed class FakeProcessHandle(int pid) : IBrowserProcessHandle
    {
        public int ProcessId => pid;
        public bool HasExited { get; private set; }
        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            HasExited = true;
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => new(StopAsync());
    }

    private sealed class FakeCdpClient(Action<CdpEmulationOverrides> onOverrides) : ICdpClient
    {
        public bool IsConnected { get; private set; }
        public Task<CdpVersionInfo> WaitForEndpointAsync(int remoteDebuggingPort, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CdpVersionInfo("Chrome/131.0.0.0", $"ws://127.0.0.1:{remoteDebuggingPort}/devtools/browser/test"));
        public Task ConnectAsync(string webSocketDebuggerUrl, CancellationToken cancellationToken = default)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }
        public Task<JsonElement> SendCommandAsync(string method, object? parameters = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(JsonDocument.Parse("{}").RootElement.Clone());
        public Task ApplyEmulationOverridesAsync(CdpEmulationOverrides overrides, CancellationToken cancellationToken = default)
        {
            onOverrides(overrides);
            return Task.CompletedTask;
        }
        public Task ApplyBlockedUrlsAsync(IReadOnlyList<string> urlPatterns, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task CloseAsync(CancellationToken cancellationToken = default)
        {
            IsConnected = false;
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SimpleLocalHttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loopTask;
        private int _hitCount;

        public SimpleLocalHttpServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}";
            _loopTask = Task.Run(AcceptLoopAsync);
        }

        public string BaseUrl { get; }
        public int HitCount => Volatile.Read(ref _hitCount);

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    using var stream = client.GetStream();
                    var buffer = new byte[1024];
                    _ = await stream.ReadAsync(buffer, _cts.Token);
                    Interlocked.Increment(ref _hitCount);

                    var body = Encoding.UTF8.GetBytes("{\"status\":\"rotated\"}");
                    var header = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header, _cts.Token);
                    await stream.WriteAsync(body, _cts.Token);
                    await stream.FlushAsync(_cts.Token);
                }
                catch
                {
                    break;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _loopTask; } catch { }
            _cts.Dispose();
        }
    }
}
