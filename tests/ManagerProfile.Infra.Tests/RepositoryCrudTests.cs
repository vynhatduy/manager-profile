using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Repositories;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infra.Tests;

public sealed class RepositoryCrudTests : IAsyncLifetime
{
    private readonly SqliteTestDatabase _db = new();

    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task Groups_FullCrud_AndCaseInsensitiveUniqueConstraint()
    {
        var created = await _db.Groups.CreateAsync(new ProfileGroup
        {
            Name = "Marketing",
            Description = "Ads accounts",
            Color = "#3B82F6",
            SortOrder = 2,
        });

        var loaded = await _db.Groups.GetByIdAsync(created.Id);
        Assert.NotNull(loaded);
        Assert.Equal("Marketing", loaded.Name);
        Assert.Equal("Ads accounts", loaded.Description);
        Assert.Equal("#3B82F6", loaded.Color);
        Assert.Equal(2, loaded.SortOrder);

        var byName = await _db.Groups.GetByNameAsync("marketing");
        Assert.NotNull(byName);
        Assert.Equal(created.Id, byName.Id);

        await Assert.ThrowsAsync<SqliteException>(() => _db.Groups.CreateAsync(new ProfileGroup { Name = "MARKETING" }));

        loaded.Name = "Growth";
        loaded.SortOrder = 1;
        Assert.True(await _db.Groups.UpdateAsync(loaded));
        Assert.Equal("Growth", (await _db.Groups.GetByIdAsync(created.Id))!.Name);

        Assert.Single(await _db.Groups.GetAllAsync());
        Assert.True(await _db.Groups.DeleteAsync(created.Id));
        Assert.Null(await _db.Groups.GetByIdAsync(created.Id));
        Assert.False(await _db.Groups.DeleteAsync(created.Id));
    }

    [Fact]
    public async Task Tags_FullCrud_AndCaseInsensitiveUniqueConstraint()
    {
        var created = await _db.Tags.CreateAsync(new Tag { Name = "VIP", Color = "#F59E0B" });
        var loaded = await _db.Tags.GetByIdAsync(created.Id);
        Assert.NotNull(loaded);
        Assert.Equal("VIP", loaded.Name);

        Assert.Equal(created.Id, (await _db.Tags.GetByNameAsync("vip"))!.Id);
        await Assert.ThrowsAsync<SqliteException>(() => _db.Tags.CreateAsync(new Tag { Name = "vip" }));

        loaded.Name = "Priority";
        Assert.True(await _db.Tags.UpdateAsync(loaded));
        Assert.Single(await _db.Tags.GetAllAsync());
        Assert.True(await _db.Tags.DeleteAsync(created.Id));
        Assert.Null(await _db.Tags.GetByIdAsync(created.Id));
    }

    [Fact]
    public async Task Proxies_FullCrud_FilterByStatus_AndDbCheckConstraint()
    {
        var created = await _db.Proxies.CreateAsync(new ProxyServer
        {
            Name = "US East",
            ProxyType = ProxyType.Socks5,
            Host = "203.0.113.10",
            Port = 1080,
            Username = "user1",
            Password = "secret",
            CountryCode = "US",
            Timezone = "America/New_York",
            Locale = "en-US",
            LastIp = "203.0.113.10",
            LatencyMs = 85,
            Status = ProxyStatus.Online,
            LastCheckedAt = DateTimeOffset.UtcNow,
        });

        var loaded = await _db.Proxies.GetByIdAsync(created.Id);
        Assert.NotNull(loaded);
        Assert.Equal(ProxyType.Socks5, loaded.ProxyType);
        Assert.Equal("203.0.113.10", loaded.Host);
        Assert.Equal(1080, loaded.Port);
        Assert.Equal("user1", loaded.Username);
        Assert.Equal("secret", loaded.Password);
        Assert.Equal("America/New_York", loaded.Timezone);
        Assert.Equal(85, loaded.LatencyMs);
        Assert.Equal(ProxyStatus.Online, loaded.Status);

        Assert.Single(await _db.Proxies.GetByStatusAsync(ProxyStatus.Online));
        Assert.Empty(await _db.Proxies.GetByStatusAsync(ProxyStatus.Offline));

        loaded.Status = ProxyStatus.Offline;
        loaded.LatencyMs = null;
        Assert.True(await _db.Proxies.UpdateAsync(loaded));
        Assert.Single(await _db.Proxies.GetByStatusAsync(ProxyStatus.Offline));

        // Direct SQL verifies database CHECK constraint protects port bounds even outside validator.
        await using (var conn = await _db.ConnectionFactory.OpenConnectionAsync())
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Proxies (Id, ProxyType, Host, Port, Status, CreatedAt, UpdatedAt)
                VALUES ('bad-port', 'Http', '127.0.0.1', 70000, 'Unknown', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                """;
            await Assert.ThrowsAsync<SqliteException>(() => cmd.ExecuteNonQueryAsync());
        }

        Assert.True(await _db.Proxies.DeleteAsync(created.Id));
        Assert.Null(await _db.Proxies.GetByIdAsync(created.Id));
    }

    [Fact]
    public async Task BrowserCores_FullCrud_AndSingleDefaultPerEngine()
    {
        var first = await _db.BrowserCores.CreateAsync(new BrowserCore
        {
            Name = "Portable Chromium 130",
            EngineType = BrowserEngineType.PortableChromium,
            Version = "130.0.0",
            ExecutablePath = "/cores/130/chrome",
            ChecksumSha256 = "abc123",
            IsDefault = true,
        });

        var second = await _db.BrowserCores.CreateAsync(new BrowserCore
        {
            Name = "Portable Chromium 131",
            EngineType = BrowserEngineType.PortableChromium,
            Version = "131.0.0",
            ExecutablePath = "/cores/131/chrome",
            IsDefault = true,
        });

        var firstReloaded = await _db.BrowserCores.GetByIdAsync(first.Id);
        var defaultCore = await _db.BrowserCores.GetDefaultAsync(BrowserEngineType.PortableChromium);

        Assert.NotNull(firstReloaded);
        Assert.False(firstReloaded.IsDefault);
        Assert.NotNull(defaultCore);
        Assert.Equal(second.Id, defaultCore.Id);

        firstReloaded.IsDefault = true;
        Assert.True(await _db.BrowserCores.UpdateAsync(firstReloaded));
        Assert.Equal(first.Id, (await _db.BrowserCores.GetDefaultAsync(BrowserEngineType.PortableChromium))!.Id);
        Assert.False((await _db.BrowserCores.GetByIdAsync(second.Id))!.IsDefault);

        Assert.Equal(2, (await _db.BrowserCores.GetByEngineAsync(BrowserEngineType.PortableChromium)).Count);
        Assert.True(await _db.BrowserCores.DeleteAsync(second.Id));
        Assert.Single(await _db.BrowserCores.GetAllAsync());
    }

    [Fact]
    public async Task Extensions_FullCrud()
    {
        var created = await _db.Extensions.CreateAsync(new BrowserExtension
        {
            Name = "uBlock Origin",
            Version = "1.60.0",
            Path = "/extensions/ublock",
            Description = "Content blocker",
            IsEnabledByDefault = true,
        });

        var loaded = await _db.Extensions.GetByIdAsync(created.Id);
        Assert.NotNull(loaded);
        Assert.True(loaded.IsEnabledByDefault);
        Assert.Equal("1.60.0", loaded.Version);

        loaded.IsEnabledByDefault = false;
        loaded.Version = "1.61.0";
        Assert.True(await _db.Extensions.UpdateAsync(loaded));
        var updated = await _db.Extensions.GetByIdAsync(created.Id);
        Assert.False(updated!.IsEnabledByDefault);
        Assert.Equal("1.61.0", updated.Version);

        Assert.Single(await _db.Extensions.GetAllAsync());
        Assert.True(await _db.Extensions.DeleteAsync(created.Id));
        Assert.Empty(await _db.Extensions.GetAllAsync());
    }

    [Fact]
    public async Task Profiles_FullCrud_Filters_SearchEscaping_AndTagRelations()
    {
        var group = await _db.Groups.CreateAsync(new ProfileGroup { Name = "E-Commerce" });
        var proxy = await _db.Proxies.CreateAsync(new ProxyServer { ProxyType = ProxyType.Http, Host = "198.51.100.5", Port = 8080 });
        var core = await _db.BrowserCores.CreateAsync(new BrowserCore
        {
            Name = "Chrome System",
            EngineType = BrowserEngineType.Chrome,
            Version = "159.0",
            ExecutablePath = "/usr/bin/google-chrome",
            IsSystemBrowser = true,
        });
        var tagA = await _db.Tags.CreateAsync(new Tag { Name = "US" });
        var tagB = await _db.Tags.CreateAsync(new Tag { Name = "Warmup" });

        var profile = await _db.Profiles.CreateAsync(new Profile
        {
            Name = "Shop_100%",
            GroupId = group.Id,
            ProxyId = proxy.Id,
            BrowserCoreId = core.Id,
            BrowserEngine = BrowserEngineType.Chrome,
            UserDataDir = "/profiles/shop-1",
            FingerprintSeed = "seed-42",
            FingerprintJson = """{"os":"linux","cpu":8}""",
            ExtensionIdsJson = """["ext-1"]""",
            StartupUrl = "https://example.com",
            Notes = "Primary account",
            Status = ProfileStatus.Stopped,
        });

        await _db.Profiles.CreateAsync(new Profile
        {
            Name = "ShopX100Z",
            BrowserEngine = BrowserEngineType.Brave,
            UserDataDir = "/profiles/shop-2",
            FingerprintSeed = "seed-99",
            Status = ProfileStatus.Running,
        });

        var loaded = await _db.Profiles.GetByIdAsync(profile.Id);
        Assert.NotNull(loaded);
        Assert.Equal("Shop_100%", loaded.Name);
        Assert.Equal("""{"os":"linux","cpu":8}""", loaded.FingerprintJson);
        Assert.Equal("""["ext-1"]""", loaded.ExtensionIdsJson);

        // Escaped LIKE query must match literal "_100%" only, not "X100Z".
        var literalMatches = await _db.Profiles.SearchAsync("_100%");
        Assert.Single(literalMatches);
        Assert.Equal(profile.Id, literalMatches[0].Id);

        Assert.Single(await _db.Profiles.GetByGroupAsync(group.Id));
        Assert.Single(await _db.Profiles.GetByEngineAsync(BrowserEngineType.Brave));
        Assert.Single(await _db.Profiles.GetByStatusAsync(ProfileStatus.Running));

        // Tag assignment with duplicates + add/remove.
        await _db.Profiles.SetTagsAsync(profile.Id, [tagA.Id, tagB.Id, tagA.Id]);
        Assert.Equal(2, (await _db.Profiles.GetTagIdsAsync(profile.Id)).Count);
        Assert.Single(await _db.Profiles.GetByTagAsync(tagA.Id));

        // Invalid tag inside SetTagsAsync must roll back so existing tags stay intact.
        await Assert.ThrowsAsync<SqliteException>(() => _db.Profiles.SetTagsAsync(profile.Id, [Guid.NewGuid()]));
        Assert.Equal(2, (await _db.Profiles.GetTagIdsAsync(profile.Id)).Count);

        // Missing profile throws explicitly.
        await Assert.ThrowsAsync<InvalidOperationException>(() => _db.Profiles.SetTagsAsync(Guid.NewGuid(), [tagA.Id]));

        Assert.True(await _db.Profiles.RemoveTagAsync(profile.Id, tagB.Id));
        Assert.Single(await _db.Profiles.GetTagIdsAsync(profile.Id));

        await _db.Profiles.AddTagAsync(profile.Id, tagB.Id);
        Assert.Equal(2, (await _db.Profiles.GetTagIdsAsync(profile.Id)).Count);

        // Deleting Tag cascades ProfileTags entry.
        Assert.True(await _db.Tags.DeleteAsync(tagB.Id));
        Assert.Single(await _db.Profiles.GetTagIdsAsync(profile.Id));

        // Deleting Group / Proxy / BrowserCore sets FKs on Profile to NULL without deleting Profile.
        Assert.True(await _db.Groups.DeleteAsync(group.Id));
        Assert.True(await _db.Proxies.DeleteAsync(proxy.Id));
        Assert.True(await _db.BrowserCores.DeleteAsync(core.Id));

        var afterFkDeletes = await _db.Profiles.GetByIdAsync(profile.Id);
        Assert.NotNull(afterFkDeletes);
        Assert.Null(afterFkDeletes.GroupId);
        Assert.Null(afterFkDeletes.ProxyId);
        Assert.Null(afterFkDeletes.BrowserCoreId);

        // Deleting Profile cascades remaining ProfileTags rows.
        Assert.True(await _db.Profiles.DeleteAsync(profile.Id));
        Assert.Empty(await _db.Profiles.GetTagIdsAsync(profile.Id));
    }

    [Fact]
    public async Task AppSettings_FullCrud_AndUpsert()
    {
        Assert.Null(await _db.Settings.GetAsync("nonexistent.key"));

        await _db.Settings.SetAsync("custom.flag", "true");
        Assert.Equal("true", await _db.Settings.GetAsync("custom.flag"));

        await _db.Settings.SetAsync("custom.flag", "false");
        Assert.Equal("false", await _db.Settings.GetAsync("custom.flag"));

        var all = await _db.Settings.GetAllAsync();
        Assert.Contains(all, s => s.Key == "custom.flag" && s.Value == "false");

        Assert.True(await _db.Settings.DeleteAsync("custom.flag"));
        Assert.False(await _db.Settings.DeleteAsync("custom.flag"));
        Assert.Null(await _db.Settings.GetAsync("custom.flag"));
    }

    [Fact]
    public async Task Database_PersistsDataAcrossReopenedConnectionFactory()
    {
        var group = await _db.Groups.CreateAsync(new ProfileGroup { Name = "PersistedGroup" });
        await _db.Profiles.CreateAsync(new Profile
        {
            Name = "PersistedProfile",
            GroupId = group.Id,
            BrowserEngine = BrowserEngineType.CocCoc,
            UserDataDir = "/profiles/persisted",
            FingerprintSeed = "seed-persist",
        });

        _db.ConnectionFactory.ClearPools();

        var reopenedFactory = new SqliteConnectionFactory(new SqliteOptions(_db.DatabasePath));
        var reopenedProfiles = new SqliteProfileRepository(reopenedFactory);
        var loaded = await reopenedProfiles.GetAllAsync();

        Assert.Single(loaded);
        Assert.Equal("PersistedProfile", loaded[0].Name);
        Assert.Equal(BrowserEngineType.CocCoc, loaded[0].BrowserEngine);
    }
}
