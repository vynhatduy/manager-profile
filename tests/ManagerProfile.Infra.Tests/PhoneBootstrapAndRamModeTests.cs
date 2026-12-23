using System.Net;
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
    [Fact]
    public async Task PhoneAppCatalogService_ReturnsNineCoreAppsWithThreeLatestVersions_AndSupportsOverride()
    {
        await using var db = new SqliteTestDatabase();
        await db.InitializeAsync();
        var service = new PhoneAppCatalogService(db.Settings);

        var catalog = await service.GetCatalogAsync();
        Assert.True(catalog.Count >= 9);
        string[] expectedIds = ["chrome", "apkpure", "aurora-store", "facebook", "tiktok", "instagram", "telegram", "shopee", "zalo"];
        foreach (var id in expectedIds)
        {
            var app = catalog.Single(c => c.AppId == id);
            Assert.Equal(3, app.Versions.Count);
            Assert.True(app.Versions[0].VersionCode > app.Versions[1].VersionCode);
            Assert.True(app.Versions[1].VersionCode > app.Versions[2].VersionCode);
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
            Assert.Equal(7, await latest.GetCurrentSchemaVersionAsync());

            var repo = new SqlitePhoneProfileRepository(factory);
            var migrated = await repo.GetByIdAsync(legacyId);
            Assert.NotNull(migrated);
            Assert.Equal(PhoneRamOptimizationMode.Balanced, migrated!.RamMode);
            Assert.Empty(migrated.BootstrapApps);
            Assert.Empty(migrated.InstalledBootstrapApps);

            migrated.RamMode = PhoneRamOptimizationMode.UltraLowRam;
            migrated.BootstrapApps = [new PhoneBootstrapAppSelection("chrome", "com.android.chrome", "Google Chrome", "131.0.6778.200", 677820004, "https://example.com/chrome.apk")];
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
    public async Task PhoneAppPackageManager_CachesDownloads_AndPrefersLocalApk()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"apk-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var localApk = Path.Combine(tempRoot, "offline.apk");
            await File.WriteAllBytesAsync(localApk, [1, 2, 3, 4]);

            var httpCalls = 0;
            var handler = new FakeHttpHandler(_ =>
            {
                httpCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([0x50, 0x4B, 0x03, 0x04, 0x99]),
                };
            });
            using var httpClient = new HttpClient(handler);
            var pkgMgr = new PhoneAppPackageManager(new ProfileStoragePathProvider(tempRoot), httpClient);

            // 1. LocalApkPath takes priority without HTTP call.
            var localSel = new PhoneBootstrapAppSelection("demo", "com.demo", "Demo", "1.0", 1, "https://example.com/demo.apk", localApk);
            var resolvedLocal = await pkgMgr.EnsureApkAvailableAsync(localSel);
            Assert.Equal(Path.GetFullPath(localApk), resolvedLocal);
            Assert.Equal(0, httpCalls);

            // 2. First remote call downloads to downloads/apks/<pkg>/<ver>/app.apk; second reuses cache.
            var remoteSel = new PhoneBootstrapAppSelection("chrome", "com.android.chrome", "Chrome", "131.0", 131, "https://example.com/chrome.apk");
            var first = await pkgMgr.EnsureApkAvailableAsync(remoteSel);
            Assert.True(File.Exists(first));
            Assert.Contains(Path.Combine("downloads", "apks", "com.android.chrome", "131.0", "app.apk"), first, StringComparison.Ordinal);
            Assert.Equal(1, httpCalls);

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
    public async Task PhoneManagerService_InstallsBootstrapAppsOnce_AndContinuesOnAbiMismatch()
    {
        await using var db = new SqliteTestDatabase();
        await db.InitializeAsync();
        var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"boot-apps-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var pathProvider = new ProfileStoragePathProvider(tempRoot);
            var fakeApk = Path.Combine(tempRoot, "app.apk");
            await File.WriteAllBytesAsync(fakeApk, [0x50, 0x4B, 0x03, 0x04]);

            var installCalls = new List<string>();
            var fakeProvider = new FakeBootstrapRedroidProvider(req =>
            {
                installCalls.Add(req.PackageId);
                if (req.PackageId == "com.facebook.katana")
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

            var progressMessages = new List<string>();
            manager.BootstrapProgressChanged += (_, e) => progressMessages.Add(e.Message);

            var phone = await manager.CreateAsync(new CreatePhoneProfileRequest
            {
                Name = "Bootstrap Test Phone",
                OsType = PhoneOsType.Android,
                ProviderId = BuiltInPhoneProviders.RedroidDockerId,
                RamMode = PhoneRamOptimizationMode.UltraLowRam,
                BootstrapApps =
                [
                    new("facebook", "com.facebook.katana", "Facebook", "493.0", 493, "https://example.com/fb.apk", fakeApk),
                    new("apkpure", "com.apkpure.aegon", "APKPure", "3.20.38", 320, "https://example.com/apk.apk", fakeApk),
                ],
            });

            // First start: tries Facebook (fails ABI mismatch -> warns cleanly), then installs APKPure!
            var session = await manager.StartAsync(phone.Id);
            Assert.Equal(PhoneStatus.Running, session.Status);
            Assert.Equal(["com.facebook.katana", "com.apkpure.aegon"], installCalls);
            Assert.Contains(progressMessages, m => m.Contains("build-redroid-arm.sh", StringComparison.Ordinal));

            var reloaded = await manager.GetByIdAsync(phone.Id);
            Assert.Single(reloaded!.InstalledBootstrapApps);
            Assert.Equal("com.apkpure.aegon", reloaded.InstalledBootstrapApps[0].PackageId);

            // Second start: skips APKPure (already installed), retries only Facebook.
            await manager.StopAsync(phone.Id);
            installCalls.Clear();
            await manager.StartAsync(phone.Id);
            Assert.Equal(["com.facebook.katana"], installCalls);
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
