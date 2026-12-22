using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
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
        var fpGen = new FingerprintGenerator();
        var configurator = new AutoProfileConfigurator(profiles, proxies, cores, storage, fpGen);

        await cores.CreateAsync(new BrowserCore
        {
            Name = "Chrome",
            EngineType = BrowserEngineType.Chrome,
            Version = "131.0.0",
            ExecutablePath = "/usr/bin/google-chrome",
            IsSystemBrowser = true,
            IsInstalled = true,
        });
        await cores.CreateAsync(new BrowserCore
        {
            Name = "Portable Chromium",
            EngineType = BrowserEngineType.PortableChromium,
            Version = "132.0.0",
            ExecutablePath = "/cores/chrome",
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

        // Single direct profile when requested.
        var direct = await configurator.CreateQuickProfilesAsync(new AutoProfileRequest
        {
            Count = 1,
            NamePrefix = "Direct",
            ProxyMode = AutoProfileProxyMode.Direct,
        });
        Assert.Single(direct.CreatedProfiles);
        Assert.Null(direct.CreatedProfiles[0].ProxyId);
        Assert.Equal("Direct #01", direct.CreatedProfiles[0].Name);

        connFactory.ClearPools();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
