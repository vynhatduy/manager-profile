using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Profiles;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Infra.Tests;

public sealed class AutoProfileConfiguratorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-autoprofile-{Guid.NewGuid():N}");

    public AutoProfileConfiguratorTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task CreateQuickProfiles_SelectsBestEngine_BalancesLiveProxies_AndProducesConsistentFingerprints()
    {
        var dbPath = Path.Combine(_tempRoot, "auto.db");
        var profilesRoot = Path.Combine(_tempRoot, "profiles");
        Directory.CreateDirectory(profilesRoot);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesRoot), profiles, extensions);
        var chromePath = Path.Combine(_tempRoot, "fake-chrome");
        var portablePath = Path.Combine(_tempRoot, "fake-portable");
        await File.WriteAllTextAsync(chromePath, "stub");
        await File.WriteAllTextAsync(portablePath, "stub");

        var fpGen = new FingerprintGenerator();
        var configurator = new AutoProfileConfigurator(profiles, proxies, cores, storage, fpGen);

        await cores.CreateAsync(new BrowserCore
        {
            Name = "Chrome",
            EngineType = BrowserEngineType.Chrome,
            Version = "131.0.0",
            ExecutablePath = chromePath,
            IsSystemBrowser = true,
            IsInstalled = true,
        });
        await cores.CreateAsync(new BrowserCore
        {
            Name = "Portable Chromium",
            EngineType = BrowserEngineType.PortableChromium,
            Version = "132.0.0",
            ExecutablePath = portablePath,
            IsSystemBrowser = false,
            IsDefault = true,
            IsInstalled = true,
        });

        var live1 = await proxies.CreateAsync(new ProxyServer
        {
            ProxyType = ProxyType.Socks5,
            Host = "1.1.1.1",
            Port = 1080,
            CountryCode = "US",
            Timezone = "America/New_York",
            LatencyMs = 50,
            Status = ProxyStatus.Online,
        });
        var live2 = await proxies.CreateAsync(new ProxyServer
        {
            ProxyType = ProxyType.Http,
            Host = "2.2.2.2",
            Port = 8080,
            CountryCode = "VN",
            Timezone = "Asia/Ho_Chi_Minh",
            LatencyMs = 30,
            Status = ProxyStatus.Online,
        });
        await proxies.CreateAsync(new ProxyServer
        {
            ProxyType = ProxyType.Http,
            Host = "3.3.3.3",
            Port = 8080,
            Status = ProxyStatus.Offline, // Must never be assigned.
        });

        // Batch validation guards.
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            configurator.CreateQuickProfilesAsync(new AutoProfileRequest { Count = 0 }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            configurator.CreateQuickProfilesAsync(new AutoProfileRequest { Count = 51 }));

        // Create 4 profiles -> balanced 2 on live1, 2 on live2, 0 on offline.
        var batch = await configurator.CreateQuickProfilesAsync(new AutoProfileRequest
        {
            Count = 4,
            NamePrefix = "AutoFarm",
            ProxyMode = AutoProfileProxyMode.BalancedLiveProxies,
        });

        Assert.Equal(4, batch.CreatedProfiles.Count);
        Assert.Equal(BrowserEngineType.PortableChromium, batch.AssignedEngine);
        Assert.Equal(4, batch.AssignedProxyCount);

        var countLive1 = batch.CreatedProfiles.Count(p => p.ProxyId == live1.Id);
        var countLive2 = batch.CreatedProfiles.Count(p => p.ProxyId == live2.Id);
        Assert.Equal(2, countLive1);
        Assert.Equal(2, countLive2);

        foreach (var profile in batch.CreatedProfiles)
        {
            Assert.True(Directory.Exists(profile.UserDataDir));
            var fp = FingerprintProfile.FromJson(profile.FingerprintJson);
            Assert.Empty(FingerprintConsistencyValidator.Validate(fp));
        }

        // Single direct profile when requested -> Timezone and Locale must stay empty (Auto), never UTC.
        var direct = await configurator.CreateQuickProfilesAsync(new AutoProfileRequest
        {
            Count = 1,
            NamePrefix = "Direct",
            ProxyMode = AutoProfileProxyMode.Direct,
        });
        Assert.Single(direct.CreatedProfiles);
        Assert.Null(direct.CreatedProfiles[0].ProxyId);
        Assert.Equal("Direct #01", direct.CreatedProfiles[0].Name);
        var directFp = FingerprintProfile.FromJson(direct.CreatedProfiles[0].FingerprintJson);
        Assert.Equal(string.Empty, directFp.Timezone);
        Assert.Equal(string.Empty, directFp.Locale);
        Assert.NotEqual("UTC", directFp.Timezone);

        // Verify proxy explicit Locale takes priority over CountryCode mapper.
        var explicitLocaleProxy = await proxies.CreateAsync(new ProxyServer
        {
            ProxyType = ProxyType.Http,
            Host = "4.4.4.4",
            Port = 8080,
            CountryCode = "US",
            Timezone = "America/Los_Angeles",
            Locale = "es-US",
            LatencyMs = 1,
            Status = ProxyStatus.Online,
        });
        var proxiedDraft = await configurator.BuildDraftAsync(new AutoProfileRequest
        {
            ProxyMode = AutoProfileProxyMode.BalancedLiveProxies,
        });
        Assert.Equal(explicitLocaleProxy.Id, proxiedDraft.ProxyId);
        var proxiedFp = FingerprintProfile.FromJson(proxiedDraft.FingerprintJson);
        Assert.Equal("America/Los_Angeles", proxiedFp.Timezone);
        Assert.Equal("es-US", proxiedFp.Locale);

        connFactory.ClearPools();
    }

    [Fact]
    public async Task CreateQuickProfiles_SkipsMissingPortableCore_AndFallsBackToPortableChromiumWithUuidWhenNoBrowserExists()
    {
        var dbPath = Path.Combine(_tempRoot, "fallback.db");
        var profilesRoot = Path.Combine(_tempRoot, "profiles-fb");
        Directory.CreateDirectory(profilesRoot);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesRoot), profiles, extensions);
        var fpGen = new FingerprintGenerator();

        // 1. Stale PortableChromium row missing on disk + existing Brave row -> skips stale core and selects Brave without scanning.
        await cores.CreateAsync(new BrowserCore
        {
            Name = "Stale Portable",
            EngineType = BrowserEngineType.PortableChromium,
            Version = "132.0.0",
            ExecutablePath = Path.Combine(_tempRoot, "deleted-portable"),
            IsSystemBrowser = false,
            IsDefault = true,
            IsInstalled = true,
        });

        var bravePath = Path.Combine(_tempRoot, "real-brave");
        await File.WriteAllTextAsync(bravePath, "stub");
        await cores.CreateAsync(new BrowserCore
        {
            Name = "Brave Browser",
            EngineType = BrowserEngineType.Brave,
            Version = "131.0.0",
            ExecutablePath = bravePath,
            IsSystemBrowser = true,
            IsDefault = true,
            IsInstalled = true,
        });

        var detector = new StubBrowserDetector(cores, []);
        var configurator = new AutoProfileConfigurator(profiles, proxies, cores, storage, fpGen, browserDetector: detector);
        var created = await configurator.CreateQuickProfilesAsync(new AutoProfileRequest { Count = 1 });
        Assert.Equal(0, detector.SyncCalls);
        Assert.Equal(BrowserEngineType.Brave, created.AssignedEngine);
        Assert.True(Guid.TryParse(created.CreatedProfiles[0].Name, out _));

        // 2. When no browser exists on disk at all -> does NOT throw, falls back to PortableChromium with unique UUID names.
        var emptyDbPath = Path.Combine(_tempRoot, "empty.db");
        var emptyFactory = new SqliteConnectionFactory(new SqliteOptions(emptyDbPath));
        await new DatabaseMigrator(emptyFactory).InitializeAsync();
        var emptyProfiles = new SqliteProfileRepository(emptyFactory);
        var emptyExtensions = new SqliteExtensionRepository(emptyFactory);
        var emptyDetector = new StubBrowserDetector(new SqliteBrowserCoreRepository(emptyFactory), []);
        var emptyConfigurator = new AutoProfileConfigurator(
            emptyProfiles,
            new SqliteProxyRepository(emptyFactory),
            new SqliteBrowserCoreRepository(emptyFactory),
            new ProfileStorageService(new ProfileStorageOptions(Path.Combine(_tempRoot, "p-empty")), emptyProfiles, emptyExtensions),
            fpGen,
            browserDetector: emptyDetector);

        var fallbackResult = await emptyConfigurator.CreateQuickProfilesAsync(new AutoProfileRequest
        {
            Count = 2,
            NamePrefix = string.Empty,
        });
        Assert.Equal(BrowserEngineType.PortableChromium, fallbackResult.AssignedEngine);
        Assert.Equal(2, fallbackResult.CreatedProfiles.Count);
        Assert.All(fallbackResult.CreatedProfiles, p =>
        {
            Assert.Equal(BrowserEngineType.PortableChromium, p.BrowserEngine);
            Assert.Null(p.BrowserCoreId);
            Assert.True(Guid.TryParse(p.Name, out _));
        });
        Assert.NotEqual(fallbackResult.CreatedProfiles[0].Name, fallbackResult.CreatedProfiles[1].Name);
        Assert.Equal(0, emptyDetector.SyncCalls);

        connFactory.ClearPools();
        emptyFactory.ClearPools();
    }

    private sealed class StubBrowserDetector(IBrowserCoreRepository cores, IReadOnlyList<BrowserCore> toSeed) : IBrowserDetector
    {
        public int SyncCalls { get; private set; }
        public Task<IReadOnlyList<BrowserDetectionResult>> DetectAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BrowserDetectionResult>>([]);
        public Task<BrowserDetectionResult> DetectAsync(BrowserEngineType engineType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BrowserDetectionResult> SetManualPathAsync(BrowserEngineType engineType, string executablePath, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ClearManualPathAsync(BrowserEngineType engineType, CancellationToken ct = default) => Task.CompletedTask;

        public async Task<IReadOnlyList<BrowserCore>> SyncSystemBrowsersAsync(CancellationToken ct = default)
        {
            SyncCalls++;
            var list = new List<BrowserCore>();
            foreach (var c in toSeed)
            {
                list.Add(await cores.CreateAsync(c, ct));
            }
            return list;
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
