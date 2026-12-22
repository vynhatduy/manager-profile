using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Infra.Tests;

public sealed class ProfileStorageServiceTests : IAsyncLifetime
{
    private readonly SqliteTestDatabase _db = new();
    private string _profilesRoot = string.Empty;
    private ProfileStorageService _storage = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _profilesRoot = Path.Combine(_db.TempDirectory, "profiles");
        _storage = new ProfileStorageService(new ProfileStorageOptions(_profilesRoot), _db.Profiles, _db.Extensions);
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task UserDataDirectories_AreIsolatedPerProfileAndPerEngine()
    {
        var profileId = Guid.NewGuid();
        var dirs = new HashSet<string>();

        foreach (var engine in Enum.GetValues<BrowserEngineType>())
        {
            var dir = await _storage.CreateUserDataDirectoryAsync(profileId, engine);
            Assert.True(Directory.Exists(dir));
            Assert.True(Directory.Exists(Path.Combine(dir, "Default")));
            Assert.True(dirs.Add(dir), $"Expected unique dir per engine for {engine}.");
        }

        Assert.Equal(5, dirs.Count);

        // Delete only Chrome directory; others remain intact.
        Assert.True(await _storage.DeleteUserDataDirectoryAsync(profileId, BrowserEngineType.Chrome));
        Assert.False(Directory.Exists(_storage.GetUserDataDirectory(profileId, BrowserEngineType.Chrome)));
        Assert.True(Directory.Exists(_storage.GetUserDataDirectory(profileId, BrowserEngineType.Edge)));

        // Delete remaining across all engines.
        Assert.True(await _storage.DeleteUserDataDirectoryAsync(profileId, engineType: null));
        foreach (var engine in Enum.GetValues<BrowserEngineType>())
        {
            Assert.False(Directory.Exists(_storage.GetUserDataDirectory(profileId, engine)));
        }

        Assert.False(await _storage.DeleteUserDataDirectoryAsync(profileId));
    }

    [Fact]
    public async Task CloneUserDataDirectoryAsync_CopiesProfileData_AndSkipsCacheAndLockJunkAndEscapingSymlinks()
    {
        var sourceId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var sourceDir = await _storage.CreateUserDataDirectoryAsync(sourceId, BrowserEngineType.Chrome);

        // Real data that must be copied.
        await WriteFileAsync(Path.Combine(sourceDir, "Default", "Preferences"), """{"intl":{"accept_languages":"en-US"}}""");
        await WriteFileAsync(Path.Combine(sourceDir, "Default", "Local Storage", "leveldb", "000001.ldb"), "storage-data");

        // Cache directories (at root and nested) that must be skipped.
        await WriteFileAsync(Path.Combine(sourceDir, "Cache", "c1.bin"), "junk");
        await WriteFileAsync(Path.Combine(sourceDir, "Default", "Cache", "c2.bin"), "junk");
        await WriteFileAsync(Path.Combine(sourceDir, "Default", "Code Cache", "js", "x.bin"), "junk");
        await WriteFileAsync(Path.Combine(sourceDir, "Default", "GPUCache", "g.bin"), "junk");
        await WriteFileAsync(Path.Combine(sourceDir, "GrShaderCache", "s.bin"), "junk");

        // Lock files that must be skipped (including dangling symlink like Chromium's SingletonLock).
        await WriteFileAsync(Path.Combine(sourceDir, "SingletonCookie"), "12345");
        await WriteFileAsync(Path.Combine(sourceDir, "SingletonSocket"), "sock");

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.CreateSymbolicLink(Path.Combine(sourceDir, "SingletonLock"), "nonexistent-host-12345");
            File.CreateSymbolicLink(Path.Combine(sourceDir, "escape-link"), Path.Combine(_db.TempDirectory, "outside.txt"));
        }

        // Guard: cloning onto itself fails.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _storage.CloneUserDataDirectoryAsync(sourceId, BrowserEngineType.Chrome, sourceId, BrowserEngineType.Chrome));

        var clonedDir = await _storage.CloneUserDataDirectoryAsync(
            sourceId, BrowserEngineType.Chrome,
            targetId, BrowserEngineType.Brave);

        // Real data preserved.
        Assert.True(File.Exists(Path.Combine(clonedDir, "Default", "Preferences")));
        Assert.Equal("storage-data", await File.ReadAllTextAsync(Path.Combine(clonedDir, "Default", "Local Storage", "leveldb", "000001.ldb")));

        // Cache and lock junk skipped.
        Assert.False(Directory.Exists(Path.Combine(clonedDir, "Cache")));
        Assert.False(Directory.Exists(Path.Combine(clonedDir, "Default", "Cache")));
        Assert.False(Directory.Exists(Path.Combine(clonedDir, "Default", "Code Cache")));
        Assert.False(Directory.Exists(Path.Combine(clonedDir, "Default", "GPUCache")));
        Assert.False(Directory.Exists(Path.Combine(clonedDir, "GrShaderCache")));
        Assert.False(File.Exists(Path.Combine(clonedDir, "SingletonLock")));
        Assert.False(File.Exists(Path.Combine(clonedDir, "SingletonCookie")));
        Assert.False(File.Exists(Path.Combine(clonedDir, "SingletonSocket")));
        Assert.False(File.Exists(Path.Combine(clonedDir, "escape-link")));
        Assert.False(Directory.Exists(Path.Combine(_profilesRoot, ".tmp")));

        // Duplicate target rejected without overwrite, accepted with overwrite.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _storage.CloneUserDataDirectoryAsync(sourceId, BrowserEngineType.Chrome, targetId, BrowserEngineType.Brave, overwrite: false));

        await _storage.CloneUserDataDirectoryAsync(sourceId, BrowserEngineType.Chrome, targetId, BrowserEngineType.Brave, overwrite: true);
        Assert.True(File.Exists(Path.Combine(clonedDir, "Default", "Preferences")));
    }

    [Fact]
    public async Task Cookies_ImportExport_JsonAndPlaywrightAndNetscape_RoundTrip()
    {
        var profileId = Guid.NewGuid();
        var editThisCookieJson = """
            [
              {
                "domain": ".example.com",
                "name": "session_id",
                "value": "abc123",
                "path": "/",
                "expirationDate": 1900000000,
                "httpOnly": true,
                "secure": true,
                "sameSite": "no_restriction",
                "hostOnly": false
              },
              {
                "domain": "app.example.com",
                "name": "theme",
                "value": "dark",
                "path": "/dashboard",
                "httpOnly": false,
                "secure": false,
                "sameSite": "lax",
                "hostOnly": true
              }
            ]
            """;

        var jsonPath = Path.Combine(_db.TempDirectory, "cookies-in.json");
        await WriteFileAsync(jsonPath, editThisCookieJson);

        Assert.Equal(2, await _storage.ImportCookiesAsync(profileId, BrowserEngineType.Chrome, jsonPath, CookieFormat.Json));
        var loaded = await _storage.LoadCookiesAsync(profileId, BrowserEngineType.Chrome);
        Assert.Equal(2, loaded.Count);
        Assert.Equal("None", loaded[0].SameSite);
        Assert.True(loaded[0].HttpOnly);
        Assert.Null(loaded[1].ExpiresUnixSeconds);

        // Export to Netscape cookies.txt and verify #HttpOnly_ prefix + re-import.
        var netscapePath = Path.Combine(_db.TempDirectory, "cookies.txt");
        Assert.Equal(2, await _storage.ExportCookiesAsync(profileId, BrowserEngineType.Chrome, netscapePath, CookieFormat.Netscape));
        var netscapeText = await File.ReadAllTextAsync(netscapePath);
        Assert.Contains("# Netscape HTTP Cookie File", netscapeText);
        Assert.Contains("#HttpOnly_.example.com\tTRUE\t/\tTRUE\t1900000000\tsession_id\tabc123", netscapeText);
        Assert.Contains("app.example.com\tFALSE\t/dashboard\tFALSE\t0\ttheme\tdark", netscapeText);

        var secondProfileId = Guid.NewGuid();
        Assert.Equal(2, await _storage.ImportCookiesAsync(secondProfileId, BrowserEngineType.Edge, netscapePath, CookieFormat.Netscape));
        var reimported = await _storage.LoadCookiesAsync(secondProfileId, BrowserEngineType.Edge);
        Assert.True(reimported[0].HttpOnly);
        Assert.False(reimported[0].HostOnly);
        Assert.Equal(1900000000, reimported[0].ExpiresUnixSeconds);
        Assert.True(reimported[1].HostOnly);
        Assert.Null(reimported[1].ExpiresUnixSeconds);

        // Playwright storageState.json format compatibility.
        var playwrightJson = """
            {
              "cookies": [
                {
                  "name": "pw_sid",
                  "value": "xyz",
                  "domain": ".playwright.dev",
                  "path": "/",
                  "expires": -1,
                  "httpOnly": true,
                  "secure": true,
                  "sameSite": "Strict"
                }
              ],
              "origins": []
            }
            """;
        var pwPath = Path.Combine(_db.TempDirectory, "storage-state.json");
        await WriteFileAsync(pwPath, playwrightJson);
        Assert.Equal(1, await _storage.ImportCookiesAsync(profileId, BrowserEngineType.Brave, pwPath, CookieFormat.Json));
        var pwCookies = await _storage.LoadCookiesAsync(profileId, BrowserEngineType.Brave);
        Assert.Equal("pw_sid", pwCookies[0].Name);
        Assert.Null(pwCookies[0].ExpiresUnixSeconds);
        Assert.Equal("Strict", pwCookies[0].SameSite);

        // Malformed Netscape line throws FormatException.
        var badNetscape = Path.Combine(_db.TempDirectory, "bad.txt");
        await WriteFileAsync(badNetscape, "only\tthree\tcolumns");
        await Assert.ThrowsAsync<FormatException>(() => _storage.ImportCookiesAsync(profileId, BrowserEngineType.Chrome, badNetscape, CookieFormat.Netscape));
    }

    [Fact]
    public async Task Bookmarks_ImportExport_AndValidation()
    {
        var profileId = Guid.NewGuid();
        var chromiumBookmarksJson = """
            {
              "checksum": "",
              "version": 1,
              "roots": {
                "bookmark_bar": {
                  "id": "1",
                  "name": "Bookmarks bar",
                  "type": "folder",
                  "children": [
                    { "id": "2", "name": "Example", "type": "url", "url": "https://example.com" },
                    {
                      "id": "3",
                      "name": "Work",
                      "type": "folder",
                      "children": [
                        { "id": "4", "name": "GitHub", "type": "url", "url": "https://github.com" }
                      ]
                    }
                  ]
                },
                "other": {
                  "id": "5",
                  "name": "Other bookmarks",
                  "type": "folder",
                  "children": [
                    { "id": "6", "name": "Docs", "type": "url", "url": "https://learn.microsoft.com" }
                  ]
                },
                "synced": { "id": "7", "name": "Mobile bookmarks", "type": "folder", "children": [] }
              }
            }
            """;

        var sourcePath = Path.Combine(_db.TempDirectory, "bookmarks-in.json");
        await WriteFileAsync(sourcePath, chromiumBookmarksJson);

        Assert.Equal(3, await _storage.ImportBookmarksAsync(profileId, BrowserEngineType.Chrome, sourcePath));
        var loaded = await _storage.LoadBookmarksAsync(profileId, BrowserEngineType.Chrome);
        Assert.Equal(2, loaded.BookmarkBar.Count);
        Assert.Single(loaded.BookmarkBar[1].Children);
        Assert.Single(loaded.Other);

        var exportPath = Path.Combine(_db.TempDirectory, "bookmarks-out.json");
        await _storage.ExportBookmarksAsync(profileId, BrowserEngineType.Chrome, exportPath);
        Assert.True(File.Exists(exportPath));

        var missingBookmarksId = Guid.NewGuid();
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            _storage.ExportBookmarksAsync(missingBookmarksId, BrowserEngineType.Chrome, exportPath));

        var invalidJson = Path.Combine(_db.TempDirectory, "bookmarks-bad.json");
        await WriteFileAsync(invalidJson, """{"notRoots": true}""");
        await Assert.ThrowsAsync<FormatException>(() =>
            _storage.ImportBookmarksAsync(profileId, BrowserEngineType.Chrome, invalidJson));
    }

    [Fact]
    public async Task ProfileExtensions_ManageAndResolveAgainstSqlite()
    {
        var ext1 = await _db.Extensions.CreateAsync(new BrowserExtension { Name = "uBlock", Path = "/ext/ublock" });
        var ext2 = await _db.Extensions.CreateAsync(new BrowserExtension { Name = "CookieEditor", Path = "/ext/cookies" });
        var profile = await _db.Profiles.CreateAsync(new Profile
        {
            Name = "ExtProfile",
            BrowserEngine = BrowserEngineType.Chrome,
            UserDataDir = "/tmp/p-ext",
            FingerprintSeed = "seed-ext",
        });

        await _storage.SetProfileExtensionsAsync(profile.Id, [ext1.Id, ext2.Id, ext1.Id]);
        var ids = await _storage.GetProfileExtensionIdsAsync(profile.Id);
        Assert.Equal(2, ids.Count);

        var resolved = await _storage.GetProfileExtensionsAsync(profile.Id);
        Assert.Equal(2, resolved.Count);
        Assert.Contains(resolved, e => e.Name == "uBlock");
        Assert.Contains(resolved, e => e.Name == "CookieEditor");

        Assert.True(await _storage.RemoveProfileExtensionAsync(profile.Id, ext1.Id));
        Assert.False(await _storage.RemoveProfileExtensionAsync(profile.Id, ext1.Id));
        Assert.Single(await _storage.GetProfileExtensionIdsAsync(profile.Id));

        await _storage.AddProfileExtensionAsync(profile.Id, ext1.Id);
        Assert.Equal(2, (await _storage.GetProfileExtensionIdsAsync(profile.Id)).Count);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _storage.SetProfileExtensionsAsync(profile.Id, [Guid.NewGuid()]));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _storage.SetProfileExtensionsAsync(Guid.NewGuid(), [ext1.Id]));
    }

    private static async Task WriteFileAsync(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
    }
}
