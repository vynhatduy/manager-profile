using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ManagerProfile.Api;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Proxies;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Profiles;
using ManagerProfile.Infrastructure.Proxies;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Infra.Tests;

public sealed class Wave2BulkOpsTrashAndCacheTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-wave2-{Guid.NewGuid():N}");

    public Wave2BulkOpsTrashAndCacheTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task V008ToV009Migration_PreservesLegacyProfiles_AddsIndex_AndSeedsRetentionSetting()
    {
        var dbPath = Path.Combine(_tempRoot, "upgrade-v9.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            var v8Migrator = new DatabaseMigrator(factory, [
                new V001InitialSchema(),
                new V002AddResourceLimits(),
                new V003AddAutomationScheduler(),
                new V004AddStartupUrls(),
                new V005AddCloudPhones(),
                new V006AddRedroidProvider(),
                new V007AddPhoneRamModeAndBootstrapApps(),
                new V008AddProxyRotateUrl(),
            ]);
            await v8Migrator.InitializeAsync();
            Assert.Equal(8, await v8Migrator.GetCurrentSchemaVersionAsync());

            var legacyId = Guid.NewGuid();
            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO Profiles (
                        Id, Name, BrowserEngine, UserDataDir, FingerprintSeed, FingerprintJson,
                        ResourceLimitJson, ExtensionIdsJson, StartupUrlsJson, Status, CreatedAt, UpdatedAt
                    ) VALUES (
                        $id, 'Legacy V8 Profile', 'Chrome', '/tmp/v8-prof', 'seed-v8', '{}',
                        '{}', '[]', '[]', 'Stopped', $now, $now
                    );
                    """;
                cmd.Parameters.AddWithValue("$id", legacyId.ToString("D"));
                cmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
                await cmd.ExecuteNonQueryAsync();
            }

            var latest = new DatabaseMigrator(factory);
            await latest.InitializeAsync();
            Assert.Equal(10, await latest.GetCurrentSchemaVersionAsync());

            var settings = new SqliteAppSettingsRepository(factory);
            Assert.Equal("10", await settings.GetAsync("app.schema_version"));
            Assert.Equal("30", await settings.GetAsync(TrashSettings.RetentionDaysSettingKey));

            var repo = new SqliteProfileRepository(factory);
            var migrated = await repo.GetByIdAsync(legacyId);
            Assert.NotNull(migrated);
            Assert.Equal("Legacy V8 Profile", migrated!.Name);
            Assert.Null(migrated.DeletedAtUtc);

            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var idxCmd = conn.CreateCommand();
                idxCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'IX_Profiles_DeletedAtUtc';";
                Assert.Equal(1L, Convert.ToInt64(await idxCmd.ExecuteScalarAsync()));
            }
        }
        finally
        {
            factory.ClearPools();
        }
    }

    [Fact]
    public async Task SoftDelete_Restore_PurgeExpired_AndHardDelete_ManageLifecycleCorrectly()
    {
        await using var db = new SqliteTestDatabase();
        await db.InitializeAsync();

        var profilesRoot = Path.Combine(_tempRoot, "trash-profiles");
        var storage = new ProfileStorageService(new ProfileStoragePathProvider(profilesRoot), db.Profiles, db.Extensions);

        var group = await db.Groups.CreateAsync(new ProfileGroup { Name = "G1" });
        var tag = await db.Tags.CreateAsync(new Tag { Name = "T1" });

        var active = await CreateProfileWithStorageAsync(db.Profiles, storage, "Active Stay", BrowserEngineType.Chrome, group.Id);
        var expired = await CreateProfileWithStorageAsync(db.Profiles, storage, "Expired Trash", BrowserEngineType.Chrome, group.Id);
        var recent = await CreateProfileWithStorageAsync(db.Profiles, storage, "Recent Trash", BrowserEngineType.Edge, group.Id);
        await db.Profiles.SetTagsAsync(expired.Id, [tag.Id]);

        var expiredCookieFile = Path.Combine(expired.UserDataDir, "Default", "Cookies");
        await File.WriteAllTextAsync(expiredCookieFile, "keep-until-purged");

        // Soft delete expired (40 days ago) and recent (5 days ago).
        Assert.True(await db.Profiles.SoftDeleteAsync(expired.Id, DateTime.UtcNow.AddDays(-40)));
        Assert.True(await db.Profiles.SoftDeleteAsync(recent.Id, DateTime.UtcNow.AddDays(-5)));
        Assert.False(await db.Profiles.SoftDeleteAsync(expired.Id, DateTime.UtcNow)); // already deleted

        // User-data-dir must stay intact after soft delete.
        Assert.True(File.Exists(expiredCookieFile));

        // Default queries exclude soft-deleted profiles.
        Assert.Single(await db.Profiles.GetAllAsync());
        Assert.Single(await db.Profiles.GetByGroupAsync(group.Id));
        Assert.Empty(await db.Profiles.GetByTagAsync(tag.Id));
        Assert.Single(await db.Profiles.GetByEngineAsync(BrowserEngineType.Chrome));
        Assert.Single(await db.Profiles.GetByStatusAsync(ProfileStatus.Stopped));
        Assert.Empty(await db.Profiles.SearchAsync("Trash"));

        var deleted = await db.Profiles.GetDeletedAsync();
        Assert.Equal(2, deleted.Count);
        Assert.Equal(recent.Id, deleted[0].Id); // ordered newest deleted first
        Assert.Equal(expired.Id, deleted[1].Id);

        // Restore recent -> back in active list.
        Assert.True(await db.Profiles.RestoreAsync(recent.Id));
        Assert.False(await db.Profiles.RestoreAsync(recent.Id)); // already active
        Assert.Equal(2, (await db.Profiles.GetAllAsync()).Count);
        Assert.Single(await db.Profiles.GetDeletedAsync());

        // Soft-delete recent again 2 days ago, purge older than 30 days -> only expired purged.
        Assert.True(await db.Profiles.SoftDeleteAsync(recent.Id, DateTime.UtcNow.AddDays(-2)));
        var purged = await db.Profiles.PurgeExpiredTrashAsync(DateTime.UtcNow.AddDays(-30));
        var purgedProfile = Assert.Single(purged);
        Assert.Equal(expired.Id, purgedProfile.Id);
        Assert.Null(await db.Profiles.GetByIdAsync(expired.Id));
        Assert.NotNull(await db.Profiles.GetByIdAsync(recent.Id));

        // Caller removes purged storage.
        await storage.DeleteUserDataDirectoryAsync(purgedProfile.Id, purgedProfile.BrowserEngine);
        Assert.False(Directory.Exists(expired.UserDataDir));

        // Hard delete recent directly.
        Assert.True(await db.Profiles.HardDeleteAsync(recent.Id));
        Assert.Null(await db.Profiles.GetByIdAsync(recent.Id));
        Assert.Equal(active.Id, Assert.Single(await db.Profiles.GetAllAsync()).Id);
    }

    [Fact]
    public async Task ProfileBulkTransferService_ExportsAndImportsJsonAndCsv_WithCookiesAndExternalAliases()
    {
        // Source DB
        await using var sourceDb = new SqliteTestDatabase();
        await sourceDb.InitializeAsync();
        var sourceStorage = new ProfileStorageService(
            new ProfileStoragePathProvider(Path.Combine(_tempRoot, "bulk-src")),
            sourceDb.Profiles,
            sourceDb.Extensions);
        var fpGen = new FingerprintGenerator();

        var group = await sourceDb.Groups.CreateAsync(new ProfileGroup { Name = "E-Commerce" });
        var tag1 = await sourceDb.Tags.CreateAsync(new Tag { Name = "vip" });
        var tag2 = await sourceDb.Tags.CreateAsync(new Tag { Name = "us" });
        var proxy = await sourceDb.Proxies.CreateAsync(new ProxyServer
        {
            ProxyType = ProxyType.Socks5,
            Host = "203.0.113.10",
            Port = 1080,
            Username = "alice",
            Password = "secret",
            Status = ProxyStatus.Online,
            CountryCode = "US",
        });

        var p1 = await CreateProfileWithStorageAsync(sourceDb.Profiles, sourceStorage, "Shop Alpha", BrowserEngineType.Brave, group.Id);
        p1.ProxyId = proxy.Id;
        p1.Notes = "Line 1, \"quoted\"\nLine 2";
        p1.StartupUrlsJson = "[\"https://example.com/a?x=1\",\"https://example.org/b\"]";
        p1.ResourceLimitJson = new ResourceLimitConfig { RamOptimizationMode = RamOptimizationMode.UltraLowRam }.ToJson();
        await sourceDb.Profiles.UpdateAsync(p1);
        await sourceDb.Profiles.SetTagsAsync(p1.Id, [tag1.Id, tag2.Id]);

        var seedCookiePath = Path.Combine(_tempRoot, "seed-cookie.json");
        await File.WriteAllTextAsync(seedCookiePath, "[{\"domain\":\".example.com\",\"name\":\"sid\",\"value\":\"tok123\",\"path\":\"/\",\"expirationDate\":1893456000,\"secure\":true,\"httpOnly\":true}]");
        await sourceStorage.ImportCookiesAsync(p1.Id, p1.BrowserEngine, seedCookiePath, CookieFormat.Json);

        var sourceService = new ProfileBulkTransferService(
            sourceDb.Profiles, sourceDb.Groups, sourceDb.Tags, sourceDb.Proxies, sourceStorage, fpGen);

        // Export JSON with Cookies
        using var jsonStream = new MemoryStream();
        Assert.Equal(1, await sourceService.ExportToJsonAsync(jsonStream, [p1.Id], includeCookies: true));
        jsonStream.Position = 0;

        // Export CSV
        using var csvStream = new MemoryStream();
        Assert.Equal(1, await sourceService.ExportToCsvAsync(csvStream, [p1.Id]));
        csvStream.Position = 0;

        // Import JSON into fresh Target DB
        await using var targetDb = new SqliteTestDatabase();
        await targetDb.InitializeAsync();
        var targetStorage = new ProfileStorageService(
            new ProfileStoragePathProvider(Path.Combine(_tempRoot, "bulk-dst")),
            targetDb.Profiles,
            targetDb.Extensions);
        var targetService = new ProfileBulkTransferService(
            targetDb.Profiles, targetDb.Groups, targetDb.Tags, targetDb.Proxies, targetStorage, fpGen);

        var jsonImport = await targetService.ImportFromJsonAsync(jsonStream);
        Assert.Equal(1, jsonImport.TotalRows);
        Assert.Equal(1, jsonImport.ImportedCount);
        Assert.Equal(0, jsonImport.SkippedCount);
        Assert.Empty(jsonImport.Errors);

        var importedJsonProfile = Assert.Single(await targetDb.Profiles.GetAllAsync());
        Assert.Equal("Shop Alpha", importedJsonProfile.Name);
        Assert.Equal(BrowserEngineType.Brave, importedJsonProfile.BrowserEngine);
        Assert.Equal("Line 1, \"quoted\"\nLine 2", importedJsonProfile.Notes);
        Assert.Equal(RamOptimizationMode.UltraLowRam, ResourceLimitConfig.FromJson(importedJsonProfile.ResourceLimitJson).RamOptimizationMode);
        Assert.NotNull(importedJsonProfile.GroupId);
        Assert.Equal("E-Commerce", (await targetDb.Groups.GetByIdAsync(importedJsonProfile.GroupId!.Value))!.Name);
        Assert.Equal(2, (await targetDb.Profiles.GetTagIdsAsync(importedJsonProfile.Id)).Count);
        Assert.NotNull(importedJsonProfile.ProxyId);
        var importedProxy = await targetDb.Proxies.GetByIdAsync(importedJsonProfile.ProxyId!.Value);
        Assert.Equal("203.0.113.10", importedProxy!.Host);
        Assert.Equal("secret", importedProxy.Password);

        var cookies = await targetStorage.LoadCookiesAsync(importedJsonProfile.Id, importedJsonProfile.BrowserEngine);
        var importedCookie = Assert.Single(cookies);
        Assert.Equal("tok123", importedCookie.Value);
        Assert.Equal(1893456000d, importedCookie.ExpiresUnixSeconds);

        // Import CSV again into same DB -> reuses Group/Tags/Proxy (no duplicates!).
        var csvImport = await targetService.ImportFromCsvAsync(csvStream);
        Assert.Equal(1, csvImport.ImportedCount);
        Assert.Single(await targetDb.Groups.GetAllAsync());
        Assert.Equal(2, (await targetDb.Tags.GetAllAsync()).Count);
        Assert.Single(await targetDb.Proxies.GetAllAsync());

        // Import GPM/BitBrowser-style CSV with valid + invalid rows & Netscape cookie.
        const string externalCsv =
            "profile_name,browser,os,group,tags,note,open_url,proxy,cookie\r\n" +
            "GPM Good,edge,macos,Social,\"ads,eu\",\"Ghi chú\ndài\",https://a.example;https://b.example,http://198.51.100.5:8080:u:p,\".example.com\tTRUE\t/\tTRUE\t0\tnet_sid\tval99\"\r\n" +
            ",chrome,windows,Social,ads,Missing name,,,\r\n" +
            "Bad Proxy,chrome,windows,Social,ads,Bad proxy,,ftp://bad:21,\r\n" +
            "Bad Cookie,chrome,windows,Social,ads,Bad cookie,,,{not-valid-json\r\n";
        using var extStream = new MemoryStream(Encoding.UTF8.GetBytes(externalCsv));
        var extResult = await targetService.ImportFromCsvAsync(extStream);
        Assert.Equal(4, extResult.TotalRows);
        Assert.Equal(1, extResult.ImportedCount);
        Assert.Equal(3, extResult.SkippedCount);
        Assert.Equal(3, extResult.Errors.Count);
        // "GPM Good" spans physical lines 2–3 due to the quoted newline inside `note`.
        Assert.Equal(4, extResult.Errors[0].RowNumber);
        Assert.Equal(5, extResult.Errors[1].RowNumber);
        Assert.Equal(6, extResult.Errors[2].RowNumber);

        var gpm = (await targetDb.Profiles.GetAllAsync()).Single(p => p.Name == "GPM Good");
        Assert.Equal(BrowserEngineType.Edge, gpm.BrowserEngine);
        Assert.Equal(FingerprintOs.MacOS, FingerprintProfile.FromJson(gpm.FingerprintJson).TargetOs);
        var gpmCookie = Assert.Single(await targetStorage.LoadCookiesAsync(gpm.Id, gpm.BrowserEngine));
        Assert.Equal("net_sid", gpmCookie.Name);
        Assert.Equal("val99", gpmCookie.Value);
    }

    [Fact]
    public async Task ProfileCacheCleanerService_CleansExcludeRules_PreservesUserData_AndSkipsRunning()
    {
        await using var db = new SqliteTestDatabase();
        await db.InitializeAsync();
        var storage = new ProfileStorageService(
            new ProfileStoragePathProvider(Path.Combine(_tempRoot, "cache-profiles")),
            db.Profiles,
            db.Extensions);

        var stopped = await CreateProfileWithStorageAsync(db.Profiles, storage, "Stopped", BrowserEngineType.Chrome);
        var running = await CreateProfileWithStorageAsync(db.Profiles, storage, "Running", BrowserEngineType.Chrome);
        running.Status = ProfileStatus.Running;
        await db.Profiles.UpdateAsync(running);

        // Sensitive data that MUST remain intact.
        var mustKeep = new[]
        {
            "Default/Cookies",
            "Default/Local Storage/leveldb/000001.ldb",
            "Default/IndexedDB/site/000001.ldb",
            "Default/Login Data",
            "Default/Bookmarks",
            "Default/Preferences",
            "Default/Extensions/abc/manifest.json",
            "Default/Service Worker/ScriptCache/main.js",
        };
        foreach (var rel in mustKeep)
        {
            WriteFile(stopped.UserDataDir, rel, "keep-me");
            WriteFile(running.UserDataDir, rel, "keep-running");
        }

        // Cache blobs to remove.
        var cacheFiles = new[]
        {
            ("Default/Cache/Cache_Data/f_01", 4096),
            ("Default/Code Cache/js/c_01", 2048),
            ("Default/GPUCache/data_0", 1024),
            ("GrShaderCache/s_0", 512),
            ("Default/DawnCache/d_0", 512),
            ("ShaderCache/sh_0", 512),
            ("Crashpad/dump.dmp", 1024),
            ("Default/Service Worker/CacheStorage/h1/body", 2048),
        };
        long expectedFreed = 0;
        foreach (var (rel, size) in cacheFiles)
        {
            WriteSizedFile(stopped.UserDataDir, rel, size);
            WriteSizedFile(running.UserDataDir, rel, size);
            expectedFreed += size;
        }

        // Add dangling SingletonLock symlink on Linux/macOS to verify no FileNotFoundException.
        var lockPath = Path.Combine(stopped.UserDataDir, "SingletonLock");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(lockPath, "nonexistent-host-1234");
        }
        else
        {
            File.WriteAllText(lockPath, "lock");
            expectedFreed += 4;
        }

        var cleaner = new ProfileCacheCleanerService(db.Profiles, storage, browserLauncher: null);
        var result = await cleaner.CleanProfilesAsync(profileIds: null);

        Assert.Equal(1, result.CleanedProfilesCount);
        Assert.Equal(1, result.SkippedRunningCount);
        Assert.Equal(cacheFiles.Length + 1, result.DeletedFilesCount);
        Assert.Equal(expectedFreed, result.FreedBytes);

        // Verify sensitive files remain 100% intact.
        foreach (var rel in mustKeep)
        {
            Assert.True(File.Exists(Path.Combine(stopped.UserDataDir, rel.Replace('/', Path.DirectorySeparatorChar))), $"Deleted protected file: {rel}");
        }

        // Verify cache directories removed on stopped profile and untouched on running profile.
        Assert.False(Directory.Exists(Path.Combine(stopped.UserDataDir, "Default", "Cache")));
        Assert.False(Directory.Exists(Path.Combine(stopped.UserDataDir, "Default", "Service Worker", "CacheStorage")));
        Assert.False(File.Exists(lockPath));
        Assert.True(File.Exists(Path.Combine(running.UserDataDir, "Default", "Cache", "Cache_Data", "f_01")));
    }

    [Fact]
    public async Task ProxyAutoAssignService_SupportsUnusedOnly_AndLeastUsedBalanced()
    {
        await using var db = new SqliteTestDatabase();
        await db.InitializeAsync();

        var onlineA = await db.Proxies.CreateAsync(new ProxyServer { ProxyType = ProxyType.Http, Host = "1.1.1.1", Port = 8080, Status = ProxyStatus.Online, LatencyMs = 20 });
        var onlineB = await db.Proxies.CreateAsync(new ProxyServer { ProxyType = ProxyType.Http, Host = "2.2.2.2", Port = 8080, Status = ProxyStatus.Online, LatencyMs = 50 });
        await db.Proxies.CreateAsync(new ProxyServer { ProxyType = ProxyType.Http, Host = "3.3.3.3", Port = 8080, Status = ProxyStatus.Offline, LatencyMs = 5 });
        await db.Proxies.CreateAsync(new ProxyServer { ProxyType = ProxyType.Direct, Host = string.Empty, Port = 0, Status = ProxyStatus.Online });

        var pAlready = await db.Profiles.CreateAsync(new Profile { Name = "HasProxy", ProxyId = onlineA.Id, BrowserEngine = BrowserEngineType.Chrome, UserDataDir = "/tmp/p1", FingerprintSeed = "s1" });
        var p1 = await db.Profiles.CreateAsync(new Profile { Name = "P1", BrowserEngine = BrowserEngineType.Chrome, UserDataDir = "/tmp/p2", FingerprintSeed = "s2" });
        var p2 = await db.Profiles.CreateAsync(new Profile { Name = "P2", BrowserEngine = BrowserEngineType.Chrome, UserDataDir = "/tmp/p3", FingerprintSeed = "s3" });
        var pTrashed = await db.Profiles.CreateAsync(new Profile { Name = "Trashed", BrowserEngine = BrowserEngineType.Chrome, UserDataDir = "/tmp/p4", FingerprintSeed = "s4" });
        await db.Profiles.SoftDeleteAsync(pTrashed.Id, DateTime.UtcNow);

        var service = new ProxyAutoAssignService(db.Profiles, db.Proxies);

        // UnusedOnly: pAlready skipped, p1 gets unused onlineB, p2 has no unused proxy left.
        var unusedResult = await service.AutoAssignAsync(new ProxyAutoAssignRequest(Strategy: ProxyAssignStrategy.UnusedOnly, OverwriteExistingProxy: false));
        Assert.Equal(1, unusedResult.AssignedCount);
        Assert.Equal(1, unusedResult.SkippedAlreadyHasProxyCount);
        Assert.Equal(1, unusedResult.UnassignedDueToNoProxyCount);

        Assert.Equal(onlineA.Id, (await db.Profiles.GetByIdAsync(pAlready.Id))!.ProxyId);
        Assert.Equal(onlineB.Id, (await db.Profiles.GetByIdAsync(p1.Id))!.ProxyId);
        Assert.Null((await db.Profiles.GetByIdAsync(p2.Id))!.ProxyId);
        Assert.Null((await db.Profiles.GetByIdAsync(pTrashed.Id))!.ProxyId);

        // LeastUsedBalanced: p2 gets onlineA (or onlineB, both usage=1; onlineA has lower latency 20ms).
        var balResult = await service.AutoAssignAsync(new ProxyAutoAssignRequest(Strategy: ProxyAssignStrategy.LeastUsedBalanced, OverwriteExistingProxy: false));
        Assert.Equal(1, balResult.AssignedCount);
        Assert.Equal(2, balResult.SkippedAlreadyHasProxyCount);
        Assert.Equal(0, balResult.UnassignedDueToNoProxyCount);
        Assert.Equal(onlineA.Id, (await db.Profiles.GetByIdAsync(p2.Id))!.ProxyId);
    }

    [Fact]
    public async Task LocalApiServer_Trash_Restore_PermanentDelete_AndCleanCacheEndpoints()
    {
        await using var db = new SqliteTestDatabase();
        await db.InitializeAsync();
        var storage = new ProfileStorageService(new ProfileStoragePathProvider(Path.Combine(_tempRoot, "api-profiles")), db.Profiles, db.Extensions);
        var launcher = new FakeLauncher();
        var cacheCleaner = new ProfileCacheCleanerService(db.Profiles, storage, launcher);

        await using var server = new LocalApiServer(new LocalApiDependencies
        {
            Profiles = db.Profiles,
            Groups = db.Groups,
            Tags = db.Tags,
            Proxies = db.Proxies,
            BrowserCores = db.BrowserCores,
            Extensions = db.Extensions,
            AppSettings = db.Settings,
            ProfileStorage = storage,
            FingerprintGenerator = new FingerprintGenerator(),
            BrowserLauncher = launcher,
            CacheCleaner = cacheCleaner,
        }, new LocalApiOptions { Port = 0 });

        var url = await server.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(url) };

        var p1 = await CreateProfileWithStorageAsync(db.Profiles, storage, "API One", BrowserEngineType.Chrome);
        var p2 = await CreateProfileWithStorageAsync(db.Profiles, storage, "API Two", BrowserEngineType.Chrome);
        WriteSizedFile(p1.UserDataDir, "Default/Cache/data_0", 2048);
        WriteFile(p1.UserDataDir, "Default/Cookies", "api-cookie");

        // Clean cache returns 409 when running.
        launcher.SetRunning(p1.Id, true);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/v1/profiles/{p1.Id}/clean-cache", null)).StatusCode);

        // Stop -> clean cache returns 200 with freed bytes.
        launcher.SetRunning(p1.Id, false);
        using var cleanOneResp = await client.PostAsync($"/api/v1/profiles/{p1.Id}/clean-cache", null);
        Assert.Equal(HttpStatusCode.OK, cleanOneResp.StatusCode);
        using var cleanOneDoc = JsonDocument.Parse(await cleanOneResp.Content.ReadAsStringAsync());
        Assert.Equal(2048, cleanOneDoc.RootElement.GetProperty("freed_bytes").GetInt64());
        Assert.True(File.Exists(Path.Combine(p1.UserDataDir, "Default", "Cookies")));

        // Bulk clean-cache endpoint works with empty body.
        using var cleanAllResp = await client.PostAsync("/api/v1/profiles/clean-cache", content: null);
        Assert.Equal(HttpStatusCode.OK, cleanAllResp.StatusCode);

        // Soft delete p1 -> appears in GET /trash, hidden from GET /profiles, returns 404 on GET /{id}.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/profiles/{p1.Id}")).StatusCode);
        Assert.True(Directory.Exists(p1.UserDataDir));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/profiles/{p1.Id}")).StatusCode);

        using var trashListDoc = JsonDocument.Parse(await client.GetStringAsync("/api/v1/profiles/trash"));
        Assert.Equal(1, trashListDoc.RootElement.GetArrayLength());
        Assert.Equal(p1.Id.ToString("D"), trashListDoc.RootElement[0].GetProperty("id").GetString());
        Assert.NotEqual(JsonValueKind.Null, trashListDoc.RootElement[0].GetProperty("deleted_at_utc").ValueKind);

        // Restore p1 -> back online.
        using var restoreResp = await client.PostAsync($"/api/v1/profiles/{p1.Id}/restore", null);
        Assert.Equal(HttpStatusCode.OK, restoreResp.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/v1/profiles/{p1.Id}/restore", null)).StatusCode);

        // Soft delete both and empty trash via DELETE /api/v1/profiles/trash.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/profiles/{p1.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/profiles/{p2.Id}")).StatusCode);
        using var emptyResp = await client.DeleteAsync("/api/v1/profiles/trash");
        Assert.Equal(HttpStatusCode.OK, emptyResp.StatusCode);
        using var emptyDoc = JsonDocument.Parse(await emptyResp.Content.ReadAsStringAsync());
        Assert.Equal(2, emptyDoc.RootElement.GetProperty("deleted_count").GetInt32());
        Assert.False(Directory.Exists(p1.UserDataDir));
        Assert.False(Directory.Exists(p2.UserDataDir));
        Assert.Null(await db.Profiles.GetByIdAsync(p1.Id));
        Assert.Null(await db.Profiles.GetByIdAsync(p2.Id));
    }

    private static async Task<Profile> CreateProfileWithStorageAsync(
        IProfileRepository repo,
        IProfileStorageService storage,
        string name,
        BrowserEngineType engine,
        Guid? groupId = null)
    {
        var id = Guid.NewGuid();
        var dir = await storage.CreateUserDataDirectoryAsync(id, engine);
        return await repo.CreateAsync(new Profile
        {
            Id = id,
            Name = name,
            GroupId = groupId,
            BrowserEngine = engine,
            UserDataDir = dir,
            FingerprintSeed = id.ToString("N")[..12],
        });
    }

    private static void WriteFile(string root, string rel, string content)
    {
        var path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static void WriteSizedFile(string root, string rel, int bytes)
    {
        var path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class FakeLauncher : IBrowserLauncher
    {
        private readonly HashSet<Guid> _running = [];

        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped
        {
            add { }
            remove { }
        }

        public void SetRunning(Guid id, bool running)
        {
            if (running) _running.Add(id);
            else _running.Remove(id);
        }

        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => [];
        public IBrowserLaunchSession? GetSession(Guid profileId) =>
            _running.Contains(profileId) ? new DummySession(profileId) : null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_running.Remove(profileId));
        public Task StopAllAsync(CancellationToken cancellationToken = default)
        {
            _running.Clear();
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private sealed class DummySession(Guid id) : IBrowserLaunchSession
        {
            public Guid ProfileId { get; } = id;
            public BrowserEngineType EngineType => BrowserEngineType.Chrome;
            public int ProcessId => 1234;
            public int RemoteDebuggingPort => 9222;
            public string WebSocketDebuggerUrl => "ws://127.0.0.1:9222/devtools/browser/dummy";
            public int? LocalProxyPort => null;
            public string UserDataDir => string.Empty;
            public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
            public bool IsRunning => true;
            public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
