using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Phones;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Infra.Tests;

public sealed class PhoneBootstrapAndRamModeTests
{
    private static byte[] CreateValidZipPayload(int totalSizeBytes = 64 * 1024)
    {
        var bytes = new byte[Math.Max(totalSizeBytes, 64 * 1024)];
        bytes[0] = 0x50; // P
        bytes[1] = 0x4B; // K
        bytes[2] = 0x03;
        bytes[3] = 0x04;
        return bytes;
    }

    [Fact]
    public async Task PhoneAppCatalogService_ReturnsRealDirectLinks_NoLocalMirrorUrls_AndSupportsOverride()
    {
        await using var db = new SqliteTestDatabase();
        await db.InitializeAsync();
        var service = new PhoneAppCatalogService(db.Settings);

        var catalog = await service.GetCatalogAsync();
        Assert.True(catalog.Count >= 11);
        string[] expectedIds = ["cromite", "fdroid", "aurora-store", "apkpure", "telegram", "chrome", "facebook", "tiktok", "instagram", "shopee", "zalo"];
        foreach (var id in expectedIds)
        {
            var app = catalog.Single(c => c.AppId == id);
            Assert.Equal(3, app.Versions.Count);
            Assert.True(app.Versions[0].VersionCode > app.Versions[1].VersionCode);
            Assert.True(app.Versions[1].VersionCode > app.Versions[2].VersionCode);

            foreach (var v in app.Versions)
            {
                Assert.DoesNotContain("mirror.managerprofile.local", v.DownloadUrl, StringComparison.OrdinalIgnoreCase);
            }
        }

        // Direct-download apps have real HTTPS URLs.
        string[] directIds = ["cromite", "fdroid", "aurora-store", "apkpure", "telegram"];
        foreach (var id in directIds)
        {
            var app = catalog.Single(c => c.AppId == id);
            Assert.True(app.SupportsDirectDownload, $"Expected {id} to support direct download.");
            Assert.StartsWith("https://", app.Versions[0].DownloadUrl, StringComparison.OrdinalIgnoreCase);
            Assert.True(app.Versions[0].HasDirectUrl);
        }

        // Closed-source / ARM apps honestly mark SupportsDirectDownload = false.
        string[] localOnlyIds = ["chrome", "facebook", "tiktok", "instagram", "shopee", "zalo"];
        foreach (var id in localOnlyIds)
        {
            var app = catalog.Single(c => c.AppId == id);
            Assert.False(app.SupportsDirectDownload, $"Expected {id} to require local APK or store.");
            Assert.All(app.Versions, v => Assert.False(v.HasDirectUrl));
        }

        // Override via AppSettings JSON.
        var overrideJson = """
            [{"appId":"custom","packageId":"com.custom.app","displayName":"Custom","category":"Store","requiresArmTranslation":false,
              "versions":[{"versionName":"1.2","versionCode":12,"abi":"universal","downloadUrl":"https://example.com/12.apk","releaseDate":"2025-01-01","sizeMb":5}]}]
            """;
        await db.Settings.SetAsync(IPhoneAppCatalogService.CatalogOverrideSettingKey, overrideJson);
        var overridden = await service.GetCatalogAsync();
        Assert.Single(overridden);
        Assert.Equal("com.custom.app", overridden[0].PackageId);
    }

    [Fact]
    public async Task V006ToV007Migration_DefaultsRamModeBalanced_AndPersistsBootstrapLists()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"v7-{Guid.NewGuid():N}");
        var dbPath = Path.Combine(tempDir, "upgrade-v7.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            var v6 = new DatabaseMigrator(factory, [
                new V001InitialSchema(),
                new V002AddResourceLimits(),
                new V003AddAutomationScheduler(),
                new V004AddStartupUrls(),
                new V005AddCloudPhones(),
                new V006AddRedroidProvider(),
            ]);
            await v6.InitializeAsync();
            Assert.Equal(6, await v6.GetCurrentSchemaVersionAsync());

            var legacyId = Guid.NewGuid();
            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO PhoneProfiles (
                        Id, Name, OsType, ProviderId, DataDirectory, DeviceSpecJson, Status, CreatedAtUtc, UpdatedAtUtc
                    ) VALUES (
                        $id, 'Legacy V6 Phone', 'Android', $prov, '/tmp/v6', '{}', 'Stopped', $now, $now
                    );
                    """;
                cmd.Parameters.AddWithValue("$id", legacyId.ToString("D"));
                cmd.Parameters.AddWithValue("$prov", BuiltInPhoneProviders.SimulatedId.ToString("D"));
                cmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
                await cmd.ExecuteNonQueryAsync();
            }

            var latest = new DatabaseMigrator(factory);
            await latest.InitializeAsync();
            Assert.Equal(10, await latest.GetCurrentSchemaVersionAsync());

            var repo = new SqlitePhoneProfileRepository(factory);
            var migrated = await repo.GetByIdAsync(legacyId);
            Assert.NotNull(migrated);
            Assert.Equal(PhoneRamOptimizationMode.Balanced, migrated!.RamMode);
            Assert.Empty(migrated.BootstrapApps);
            Assert.Empty(migrated.InstalledBootstrapApps);

            migrated.RamMode = PhoneRamOptimizationMode.UltraLowRam;
            migrated.BootstrapApps = [new PhoneBootstrapAppSelection("chrome", "com.android.chrome", "Google Chrome", "131.0.6778.200", 677820004, "")];
            migrated.InstalledBootstrapApps = [new PhoneBootstrapInstallRecord("com.android.chrome", "131.0.6778.200", DateTimeOffset.UtcNow)];
            Assert.True(await repo.UpdateAsync(migrated));

            var reloaded = await repo.GetByIdAsync(legacyId);
            Assert.Equal(PhoneRamOptimizationMode.UltraLowRam, reloaded!.RamMode);
            Assert.Single(reloaded.BootstrapApps);
            Assert.Single(reloaded.InstalledBootstrapApps);
        }
        finally
        {
            factory.ClearPools();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RedroidDocker_BuildDockerRunArguments_AppliesAllThreeRamModes()
    {
        var spec = new MobileDeviceSpecGenerator().Generate(PhoneOsType.Android, seed: 7);
        var settings = new RedroidProviderSettings { GpuMode = "guest" };

        var standard = string.Join(' ', RedroidDockerPhoneProvider.BuildDockerRunArguments(
            "c-std", "/d", 15555, spec, settings, false, false, PhoneRamOptimizationMode.Standard));
        Assert.DoesNotContain("--memory=", standard, StringComparison.Ordinal);
        Assert.DoesNotContain("ro.config.low_ram=true", standard, StringComparison.Ordinal);
        Assert.Contains($"androidboot.redroid_width={spec.ScreenWidth}", standard, StringComparison.Ordinal);

        var balanced = string.Join(' ', RedroidDockerPhoneProvider.BuildDockerRunArguments(
            "c-bal", "/d", 15555, spec, settings, false, false, PhoneRamOptimizationMode.Balanced));
        Assert.Contains("--memory=1536m", balanced, StringComparison.Ordinal);
        Assert.Contains("androidboot.redroid_width=720", balanced, StringComparison.Ordinal);
        Assert.Contains("androidboot.redroid_height=1280", balanced, StringComparison.Ordinal);
        Assert.Contains("dalvik.vm.heapgrowthlimit=192m", balanced, StringComparison.Ordinal);
        Assert.Contains("dalvik.vm.heapsize=384m", balanced, StringComparison.Ordinal);
        Assert.DoesNotContain("ro.config.low_ram=true", balanced, StringComparison.Ordinal);

        var ultra = string.Join(' ', RedroidDockerPhoneProvider.BuildDockerRunArguments(
            "c-ult", "/d", 15555, spec, settings, false, false, PhoneRamOptimizationMode.UltraLowRam));
        Assert.Contains("--memory=1152m", ultra, StringComparison.Ordinal);
        Assert.Contains("androidboot.redroid_width=540", ultra, StringComparison.Ordinal);
        Assert.Contains("androidboot.redroid_height=960", ultra, StringComparison.Ordinal);
        Assert.Contains("androidboot.redroid_dpi=240", ultra, StringComparison.Ordinal);
        Assert.Contains("ro.config.low_ram=true", ultra, StringComparison.Ordinal);
        Assert.Contains("dalvik.vm.heapgrowthlimit=128m", ultra, StringComparison.Ordinal);
        Assert.Contains("dalvik.vm.heapsize=256m", ultra, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PhoneAppPackageManager_CachesValidApks_PrefersLocalApk_AndSendsBrowserUserAgent()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"apk-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var localApk = Path.Combine(tempRoot, "offline.apk");
            await File.WriteAllBytesAsync(localApk, CreateValidZipPayload());

            var httpCalls = 0;
            string? capturedUserAgent = null;
            var handler = new FakeHttpHandler(req =>
            {
                httpCalls++;
                capturedUserAgent = req.Headers.UserAgent.ToString();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(CreateValidZipPayload()),
                };
            });
            using var httpClient = new HttpClient(handler);
            var pkgMgr = new PhoneAppPackageManager(new ProfileStoragePathProvider(tempRoot), httpClient);

            // 1. LocalApkPath takes priority without HTTP call.
            var localSel = new PhoneBootstrapAppSelection("demo", "com.demo", "Demo", "1.0", 1, "https://example.com/demo.apk", localApk);
            var resolvedLocal = await pkgMgr.EnsureApkAvailableAsync(localSel);
            Assert.Equal(Path.GetFullPath(localApk), resolvedLocal);
            Assert.Equal(0, httpCalls);

            // 2. First remote call downloads valid PK >50KB to cache; second reuses cache.
            var remoteSel = new PhoneBootstrapAppSelection("fdroid", "org.fdroid.fdroid", "F-Droid", "latest", 1, "https://f-droid.org/F-Droid.apk");
            var first = await pkgMgr.EnsureApkAvailableAsync(remoteSel);
            Assert.True(File.Exists(first));
            Assert.Contains(Path.Combine("downloads", "apks", "org.fdroid.fdroid", "latest", "app.apk"), first, StringComparison.Ordinal);
            Assert.Equal(1, httpCalls);
            Assert.Contains("Mozilla/5.0", capturedUserAgent ?? string.Empty, StringComparison.Ordinal);

            var second = await pkgMgr.EnsureApkAvailableAsync(remoteSel);
            Assert.Equal(first, second);
            Assert.Equal(1, httpCalls);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task PhoneAppPackageManager_RejectsHtmlCloudflare_Http403_AndUndersizedFile_WithoutCaching()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"apk-reject-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var pathProvider = new ProfileStoragePathProvider(tempRoot);

            // Case 1: HTML response pretending to be 200 OK (Cloudflare challenge).
            using (var htmlClient = new HttpClient(new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes("<html><title>Just a moment...</title>" + new string('x', 60_000) + "</html>")),
            })))
            {
                var pkgMgr = new PhoneAppPackageManager(pathProvider, htmlClient);
                var sel = new PhoneBootstrapAppSelection("apkpure", "com.apkpure.aegon", "APKPure", "latest", 1, "https://example.com/apkpure.apk");
                var ex = await Assert.ThrowsAsync<InvalidDataException>(() => pkgMgr.EnsureApkAvailableAsync(sel));
                Assert.Contains("Cloudflare", ex.Message, StringComparison.OrdinalIgnoreCase);
                Assert.False(File.Exists(pkgMgr.GetCacheApkPath(sel.PackageId, sel.VersionName)));
                Assert.Empty(Directory.EnumerateFiles(tempRoot, "*.part", SearchOption.AllDirectories));
            }

            // Case 2: HTTP 403 Forbidden.
            using (var forbiddenClient = new HttpClient(new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden))))
            {
                var pkgMgr = new PhoneAppPackageManager(pathProvider, forbiddenClient);
                var sel = new PhoneBootstrapAppSelection("apkpure", "com.apkpure.aegon", "APKPure", "latest", 1, "https://example.com/apkpure.apk");
                var ex = await Assert.ThrowsAsync<HttpRequestException>(() => pkgMgr.EnsureApkAvailableAsync(sel));
                Assert.Contains("HTTP 403", ex.Message, StringComparison.Ordinal);
                Assert.False(File.Exists(pkgMgr.GetCacheApkPath(sel.PackageId, sel.VersionName)));
            }

            // Case 3: Valid PK header but undersized (< 50 KB).
            using (var tinyClient = new HttpClient(new FakeHttpHandler(_ =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([0x50, 0x4B, 0x03, 0x04, 0x01, 0x02, 0x03, 0x04]),
                };
                resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.android.package-archive");
                return resp;
            })))
            {
                var pkgMgr = new PhoneAppPackageManager(pathProvider, tinyClient);
                var sel = new PhoneBootstrapAppSelection("tiny", "com.tiny.app", "Tiny", "1.0", 1, "https://example.com/tiny.apk");
                var ex = await Assert.ThrowsAsync<InvalidDataException>(() => pkgMgr.EnsureApkAvailableAsync(sel));
                Assert.Contains("50 KB", ex.Message, StringComparison.Ordinal);
                Assert.False(File.Exists(pkgMgr.GetCacheApkPath(sel.PackageId, sel.VersionName)));
            }

            // Case 4: Blank DownloadUrl (no direct link) -> fails clearly without HTTP call.
            var calls = 0;
            using (var unusedClient = new HttpClient(new FakeHttpHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK); })))
            {
                var pkgMgr = new PhoneAppPackageManager(pathProvider, unusedClient);
                var sel = new PhoneBootstrapAppSelection("chrome", "com.android.chrome", "Google Chrome", "131.0", 131, "");
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => pkgMgr.EnsureApkAvailableAsync(sel));
                Assert.Contains("Google Chrome", ex.Message, StringComparison.Ordinal);
                Assert.Equal(0, calls);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task PhoneAppPackageManager_FindsSharedPackageInStoreFolder_AndPurgesCorruptedCache()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"apk-shared-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var pathProvider = new ProfileStoragePathProvider(tempRoot);
            var httpCalls = 0;
            using var httpClient = new HttpClient(new FakeHttpHandler(_ => { httpCalls++; return new HttpResponseMessage(HttpStatusCode.NotFound); }));
            var pkgMgr = new PhoneAppPackageManager(pathProvider, httpClient);

            // Seed corrupted HTML inside version cache so EnsureApkAvailableAsync purges it and falls back to shared store!
            var corruptedCache = pkgMgr.GetCacheApkPath("com.android.chrome", "131.0");
            Directory.CreateDirectory(Path.GetDirectoryName(corruptedCache)!);
            await File.WriteAllTextAsync(corruptedCache, "<html>blocked</html>");

            var sharedXapk = Path.Combine(pkgMgr.GetPackageApkDirectory("com.android.chrome"), "Chrome-131.xapk");
            await File.WriteAllBytesAsync(sharedXapk, CreateValidZipPayload());

            var sel = new PhoneBootstrapAppSelection("chrome", "com.android.chrome", "Google Chrome", "131.0", 131, "");
            var resolved = await pkgMgr.EnsureApkAvailableAsync(sel);

            Assert.Equal(sharedXapk, resolved);
            Assert.False(File.Exists(corruptedCache));
            Assert.Equal(0, httpCalls);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task PhoneManagerService_InstallsBootstrapAppsOnce_ReportsSummary_AndRetriesFailedApps()
    {
        await using var db = new SqliteTestDatabase();
        await db.InitializeAsync();
        var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"boot-apps-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var pathProvider = new ProfileStoragePathProvider(tempRoot);
            var fakeApk = Path.Combine(tempRoot, "app.apk");
            await File.WriteAllBytesAsync(fakeApk, CreateValidZipPayload());

            var failFacebook = true;
            var installCalls = new List<string>();
            var fakeProvider = new FakeBootstrapRedroidProvider(req =>
            {
                installCalls.Add(req.PackageId);
                if (req.PackageId == "com.facebook.katana" && failFacebook)
                {
                    throw new InvalidOperationException("Failure [INSTALL_FAILED_NO_MATCHING_ABIS]");
                }
            });

            using var httpClient = new HttpClient(new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
            var pkgMgr = new PhoneAppPackageManager(pathProvider, httpClient);
            var manager = new PhoneManagerService(
                db.PhoneProviders,
                db.PhoneProfiles,
                db.Proxies,
                db.Groups,
                db.Tags,
                pathProvider,
                new MobileDeviceSpecGenerator(),
                [new SimulatedPhoneProvider(pathProvider), fakeProvider, .. Stage2StubPhoneProvider.CreateAll()],
                appPackageManager: pkgMgr);

            var progressEvents = new List<PhoneBootstrapProgressEventArgs>();
            manager.BootstrapProgressChanged += (_, e) => progressEvents.Add(e);

            var phone = await manager.CreateAsync(new CreatePhoneProfileRequest
            {
                Name = "Bootstrap Test Phone",
                OsType = PhoneOsType.Android,
                ProviderId = BuiltInPhoneProviders.RedroidDockerId,
                RamMode = PhoneRamOptimizationMode.UltraLowRam,
                BootstrapApps =
                [
                    new("facebook", "com.facebook.katana", "Facebook", "493.0", 493, "", fakeApk),
                    new("apkpure", "com.apkpure.aegon", "APKPure", "latest", 320, "", fakeApk),
                ],
            });

            // First start: tries Facebook (fails ABI mismatch -> warns cleanly), then installs APKPure!
            var session = await manager.StartAsync(phone.Id);
            Assert.Equal(PhoneStatus.Running, session.Status);
            Assert.Equal(["com.facebook.katana", "com.apkpure.aegon"], installCalls);

            var summary1 = manager.GetLastBootstrapSummary(phone.Id);
            Assert.NotNull(summary1);
            Assert.Equal(2, summary1!.TotalCount);
            Assert.Equal(1, summary1.SucceededCount);
            Assert.Equal(1, summary1.FailedCount);
            Assert.True(summary1.HasFailures);
            Assert.Contains("Đã cài xong 1/2", summary1.FormatSummaryMessage(), StringComparison.Ordinal);
            Assert.Contains("Facebook", summary1.FormatSummaryMessage(), StringComparison.Ordinal);
            Assert.Contains("build-redroid-arm.sh", summary1.FormatSummaryMessage(), StringComparison.Ordinal);
            Assert.Contains(progressEvents, e => e.IsCompleted && e.IsError && e.SucceededCount == 1 && e.FailedCount == 1);

            var reloaded = await manager.GetByIdAsync(phone.Id);
            Assert.Single(reloaded!.InstalledBootstrapApps);
            Assert.Equal("com.apkpure.aegon", reloaded.InstalledBootstrapApps[0].PackageId);

            // Retry while running: skips APKPure, retries only Facebook and succeeds!
            installCalls.Clear();
            failFacebook = false;
            var retrySummary = await manager.RetryBootstrapAppsAsync(phone.Id);
            Assert.Equal(["com.facebook.katana"], installCalls);
            Assert.Equal(1, retrySummary.SucceededCount);
            Assert.Equal(0, retrySummary.FailedCount);
            Assert.False(retrySummary.HasFailures);

            // Second start: all installed, nothing left to install.
            await manager.StopAsync(phone.Id);
            installCalls.Clear();
            await manager.StartAsync(phone.Id);
            Assert.Empty(installCalls);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    private sealed class FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    private sealed class FakeBootstrapRedroidProvider(Action<PhoneInstallAppRequest> onInstall) : IPhoneProvider
    {
        public PhoneProviderType ProviderType => PhoneProviderType.RedroidDocker;
        public PhoneOsSupport SupportedOs => PhoneOsSupport.Android;
        public PhoneProviderCapabilities Capabilities => PhoneProviderCapabilities.ForProviderType(PhoneProviderType.RedroidDocker);
        public Task<PhoneProviderTestResult> TestConnectionAsync(PhoneProviderConfig config, CancellationToken ct = default) => Task.FromResult(new PhoneProviderTestResult(true, "ok"));
        public Task<PhoneRuntimeSession> StartAsync(PhoneProfile phone, PhoneStartRequest? request = null, CancellationToken ct = default) =>
            Task.FromResult(new PhoneRuntimeSession(phone.Id, ProviderType, PhoneStatus.Running, "adb://127.0.0.1:15555", null, DateTimeOffset.UtcNow));
        public Task<bool> StopAsync(Guid phoneId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<PhoneRuntimeSession> RebootAsync(Guid phoneId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<PhoneTelemetry> GetTelemetryAsync(Guid phoneId, CancellationToken ct = default) => Task.FromResult(new PhoneTelemetry(10, 800, 1152, 95, true, "WiFi", 5, 10));
        public Task<IReadOnlyList<InstalledPhoneApp>> ListAppsAsync(Guid phoneId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<InstalledPhoneApp>>([]);
        public Task<InstalledPhoneApp> InstallAppAsync(Guid phoneId, PhoneInstallAppRequest request, CancellationToken ct = default)
        {
            onInstall(request);
            return Task.FromResult(new InstalledPhoneApp(request.PackageId, request.DisplayName, request.Version, false, DateTimeOffset.UtcNow));
        }
        public Task<bool> UninstallAppAsync(Guid phoneId, string packageId, CancellationToken ct = default) => Task.FromResult(true);
        public Task SendInputAsync(Guid phoneId, PhoneInputCommand command, CancellationToken ct = default) => Task.CompletedTask;
        public Task<PhoneScreenCaptureResult> CaptureScreenAsync(Guid phoneId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PhoneEventLogEntry>> GetEventLogAsync(Guid phoneId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PhoneEventLogEntry>>([]);
    }
}
