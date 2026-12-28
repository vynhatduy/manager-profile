using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;

namespace ManagerProfile.Infra.Tests;

public sealed class PhoneRepositoryAndMigrationTests : IAsyncLifetime
{
    private readonly SqliteTestDatabase _db = new();
    private readonly MobileDeviceSpecGenerator _specGenerator = new();

    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task V004ToV005Migration_PreservesBrowserData_AndSeedsBuiltInProviders()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(tempDir, "upgrade-v5.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            var v4Migrator = new DatabaseMigrator(factory, [
                new V001InitialSchema(),
                new V002AddResourceLimits(),
                new V003AddAutomationScheduler(),
                new V004AddStartupUrls(),
            ]);
            await v4Migrator.InitializeAsync();
            Assert.Equal(4, await v4Migrator.GetCurrentSchemaVersionAsync());

            var legacyProfileRepo = new SqliteProfileRepository(factory);
            var existingProfileId = Guid.NewGuid();
            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var insertCmd = conn.CreateCommand();
                insertCmd.CommandText = """
                    INSERT INTO Profiles (
                        Id, Name, BrowserEngine, UserDataDir, FingerprintSeed, FingerprintJson,
                        ResourceLimitJson, ExtensionIdsJson, StartupUrlsJson, Status, CreatedAt, UpdatedAt
                    ) VALUES (
                        $id, 'Browser V4 Profile', 'Chrome', '/tmp/browser-v4', 'seed-browser', '{}',
                        '{}', '[]', '[]', 'Stopped', $now, $now
                    );
                    """;
                insertCmd.Parameters.AddWithValue("$id", existingProfileId.ToString("D"));
                insertCmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
                await insertCmd.ExecuteNonQueryAsync();
            }

            var fullMigrator = new DatabaseMigrator(factory);
            await fullMigrator.InitializeAsync();
            Assert.Equal(10, await fullMigrator.GetCurrentSchemaVersionAsync());

            // Browser profile preserved intact.
            var loadedBrowser = await legacyProfileRepo.GetByIdAsync(existingProfileId);
            Assert.NotNull(loadedBrowser);
            Assert.Equal("Browser V4 Profile", loadedBrowser!.Name);

            // Seeded 6 built-in phone providers (Simulated + RedroidDocker + 4 Stage-2 stubs).
            var providerRepo = new SqlitePhoneProviderRepository(factory);
            var providers = await providerRepo.GetAllAsync();
            Assert.Equal(6, providers.Count);

            var simulated = providers.Single(p => p.ProviderType == PhoneProviderType.Simulated);
            Assert.Equal(BuiltInPhoneProviders.SimulatedId, simulated.Id);
            Assert.True(simulated.IsBuiltIn);
            Assert.True(simulated.IsEnabled);
            Assert.Equal(PhoneOsSupport.Both, simulated.SupportedOs);

            var redroid = providers.Single(p => p.ProviderType == PhoneProviderType.RedroidDocker);
            Assert.Equal(BuiltInPhoneProviders.RedroidDockerId, redroid.Id);
            Assert.True(redroid.IsBuiltIn);
            Assert.True(redroid.IsEnabled);
            Assert.Equal(PhoneOsSupport.Android, redroid.SupportedOs);

            Assert.All(
                providers.Where(p => p.ProviderType is not PhoneProviderType.Simulated and not PhoneProviderType.RedroidDocker),
                p =>
                {
                    Assert.True(p.IsBuiltIn);
                    Assert.False(p.IsEnabled);
                });
        }
        finally
        {
            factory.ClearPools();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task PhoneProviderRepository_BlocksDeletingBuiltIn_AndSupportsCustomCrud()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _db.PhoneProviders.DeleteAsync(BuiltInPhoneProviders.SimulatedId));

        var custom = await _db.PhoneProviders.CreateAsync(new PhoneProviderConfig
        {
            Name = "Custom Farm Lab",
            ProviderType = PhoneProviderType.CustomHttp,
            SupportedOs = PhoneOsSupport.Android,
            BaseUrl = "http://10.0.0.5:9000",
            IsBuiltIn = false,
            IsEnabled = true,
        });

        var loaded = await _db.PhoneProviders.GetByIdAsync(custom.Id);
        Assert.NotNull(loaded);
        Assert.Equal("Custom Farm Lab", loaded!.Name);

        custom.Name = "Custom Farm Lab v2";
        Assert.True(await _db.PhoneProviders.UpdateAsync(custom));
        Assert.Equal("Custom Farm Lab v2", (await _db.PhoneProviders.GetByIdAsync(custom.Id))!.Name);

        Assert.True(await _db.PhoneProviders.DeleteAsync(custom.Id));
        Assert.Null(await _db.PhoneProviders.GetByIdAsync(custom.Id));
    }

    [Fact]
    public async Task PhoneProfileRepository_Crud_Filters_Tags_ProxyAndGroupForeignKeys()
    {
        var group = await _db.Groups.CreateAsync(new ProfileGroup { Name = "Farm A" });
        var tagVip = await _db.Tags.CreateAsync(new Tag { Name = "vip" });
        var tagTest = await _db.Tags.CreateAsync(new Tag { Name = "qa" });
        var proxy = await _db.Proxies.CreateAsync(new ProxyServer
        {
            Name = "VN Proxy",
            ProxyType = ProxyType.Http,
            Host = "127.0.0.1",
            Port = 8080,
            Timezone = "Asia/Ho_Chi_Minh",
            Locale = "vi-VN",
        });

        var android = await _db.PhoneProfiles.CreateAsync(new PhoneProfile
        {
            Name = "Phone_100%_Alpha",
            OsType = PhoneOsType.Android,
            ProviderId = BuiltInPhoneProviders.SimulatedId,
            GroupId = group.Id,
            ProxyId = proxy.Id,
            Tags = [tagVip.Id],
            Notes = "primary farm unit",
            DataDirectory = "/tmp/phones/android-1",
            DeviceSpec = _specGenerator.Generate(PhoneOsType.Android, seed: 10),
            Status = PhoneStatus.Stopped,
        });

        var ios = await _db.PhoneProfiles.CreateAsync(new PhoneProfile
        {
            Name = "iPhone Beta",
            OsType = PhoneOsType.iOS,
            ProviderId = BuiltInPhoneProviders.SimulatedId,
            DataDirectory = "/tmp/phones/ios-1",
            DeviceSpec = _specGenerator.Generate(PhoneOsType.iOS, seed: 20),
            Status = PhoneStatus.Running,
        });

        // Verify hydrated tags & JSON DeviceSpec.
        var fetched = await _db.PhoneProfiles.GetByIdAsync(android.Id);
        Assert.NotNull(fetched);
        Assert.Equal([tagVip.Id], fetched!.Tags);
        Assert.Equal(android.DeviceSpec.Imei, fetched.DeviceSpec.Imei);
        Assert.Null(fetched.DeviceSpec.Udid);

        // Filters + LIKE wildcard escaping (% and _).
        Assert.Single(await _db.PhoneProfiles.QueryAsync(new PhoneQueryFilter(OsType: PhoneOsType.Android)));
        Assert.Single(await _db.PhoneProfiles.QueryAsync(new PhoneQueryFilter(OsType: PhoneOsType.iOS)));
        Assert.Single(await _db.PhoneProfiles.QueryAsync(new PhoneQueryFilter(GroupId: group.Id)));
        Assert.Single(await _db.PhoneProfiles.QueryAsync(new PhoneQueryFilter(Status: PhoneStatus.Running)));
        Assert.Single(await _db.PhoneProfiles.QueryAsync(new PhoneQueryFilter(Search: "100%_Alpha")));
        Assert.Empty(await _db.PhoneProfiles.QueryAsync(new PhoneQueryFilter(Search: "100XAlpha")));

        // Tag update & delete.
        await _db.PhoneProfiles.SetTagsAsync(android.Id, [tagVip.Id, tagTest.Id]);
        Assert.Equal(2, (await _db.PhoneProfiles.GetTagIdsAsync(android.Id)).Count);
        Assert.True(await _db.PhoneProfiles.RemoveTagAsync(android.Id, tagVip.Id));
        Assert.Single(await _db.PhoneProfiles.GetTagIdsAsync(android.Id));

        // Deleting Group / Proxy sets FK to NULL on PhoneProfile.
        await _db.Groups.DeleteAsync(group.Id);
        await _db.Proxies.DeleteAsync(proxy.Id);
        var afterFkCleanup = await _db.PhoneProfiles.GetByIdAsync(android.Id);
        Assert.Null(afterFkCleanup!.GroupId);
        Assert.Null(afterFkCleanup.ProxyId);

        Assert.True(await _db.PhoneProfiles.DeleteAsync(ios.Id));
        Assert.Null(await _db.PhoneProfiles.GetByIdAsync(ios.Id));
    }
}
