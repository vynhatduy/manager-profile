using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Infra.Tests;

public sealed class FirstRunStorageTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-firstrun-{Guid.NewGuid():N}");

    public FirstRunStorageTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task LoadAndCheckConfigured_RejectsMissingOrInvalidPath_AndUpdatesStorageServiceDynamically()
    {
        var dbPath = Path.Combine(_tempRoot, "first-run.db");
        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var settings = new SqliteAppSettingsRepository(connFactory);
        var profiles = new SqliteProfileRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);

        // 1. Fresh DB -> unconfigured.
        var (ok1, _, _) = await ProfileStoragePathProvider.LoadAndCheckConfiguredAsync(settings);
        Assert.False(ok1);

        // 2. Empty/invalid path rejected by validator.
        Assert.False(ProfileStoragePathProvider.ValidateWritableDirectory("   ", true, out _, out var err1));
        Assert.False(string.IsNullOrWhiteSpace(err1));

        // 3. A regular file path cannot be used as a directory.
        var blockingFile = Path.Combine(_tempRoot, "not-a-dir");
        await File.WriteAllTextAsync(blockingFile, "block");
        Assert.False(ProfileStoragePathProvider.ValidateWritableDirectory(blockingFile, true, out _, out var err2));
        Assert.False(string.IsNullOrWhiteSpace(err2));

        // 4. Dynamic provider immediately redirects ProfileStorageService after UpdateProfilesRoot.
        var initialDir = Path.Combine(_tempRoot, "initial-profiles");
        var newDir = Path.Combine(_tempRoot, "chosen-profiles");
        var pathProvider = new ProfileStoragePathProvider(initialDir);
        var storage = new ProfileStorageService(pathProvider, profiles, extensions);

        Assert.True(ProfileStoragePathProvider.ValidateWritableDirectory(newDir, true, out var normalized, out _));
        await settings.SetAsync(IProfileStoragePathProvider.ProfilesRootSettingKey, normalized!);
        await settings.SetAsync(IProfileStoragePathProvider.ProfilesRootConfiguredSettingKey, "true");
        pathProvider.UpdateProfilesRoot(normalized!);

        var (ok2, loadedPath, _) = await ProfileStoragePathProvider.LoadAndCheckConfiguredAsync(settings);
        Assert.True(ok2);
        Assert.Equal(Path.GetFullPath(newDir), loadedPath);

        var profileId = Guid.NewGuid();
        var createdDir = await storage.CreateUserDataDirectoryAsync(profileId, BrowserEngineType.Chrome);
        Assert.StartsWith(Path.GetFullPath(newDir), createdDir, StringComparison.Ordinal);
        Assert.True(Directory.Exists(createdDir));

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
