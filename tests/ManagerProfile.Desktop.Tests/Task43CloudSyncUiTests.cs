using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;

namespace ManagerProfile.Desktop.Tests;

public sealed class Task43CloudSyncUiTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-ui-task43-{Guid.NewGuid():N}");

    public Task43CloudSyncUiTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task SettingsAndDashboard_CloudSyncConfig_TestConnection_PushPull_LockConflict_AndForceUnlock()
    {
        var dbPath = Path.Combine(_tempRoot, "ui.db");
        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var groups = new SqliteGroupRepository(connFactory);
        var tags = new SqliteTagRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settingsRepo = new SqliteAppSettingsRepository(connFactory);
        var fakeCloud = new FakeCloudSyncService();

        var p1 = new Profile { Name = "Cloud Profile 1", BrowserEngine = BrowserEngineType.Chrome, UserDataDir = "/tmp/p1" };
        await profiles.CreateAsync(p1);

        // 1. SettingsViewModel Cloud Sync load / provider switch / test connection / save.
        var settingsVm = new SettingsViewModel(
            settingsRepo,
            "/tmp/profiles",
            "/tmp/cores",
            cloudSyncService: fakeCloud);

        await settingsVm.LoadAsync();
        Assert.True(settingsVm.HasCloudSync);
        Assert.True(settingsVm.IsCloudS3Selected);
        Assert.False(settingsVm.IsCloudSftpSelected);

        settingsVm.CloudEnabled = true;
        settingsVm.S3Endpoint = "https://acc.r2.cloudflarestorage.com";
        settingsVm.S3Bucket = "profiles-bucket";
        settingsVm.S3AccessKeyId = "KEY";
        settingsVm.S3SecretAccessKey = "SECRET";
        await settingsVm.TestCloudConnectionCommand.ExecuteAsync(null);
        Assert.True(settingsVm.CloudTestSuccess);
        Assert.Contains("Connected", settingsVm.CloudTestMessage);

        await settingsVm.SaveCommand.ExecuteAsync(null);
        Assert.Empty(settingsVm.ValidationError);
        Assert.True(fakeCloud.Settings.Enabled);
        Assert.Equal("profiles-bucket", fakeCloud.Settings.S3Bucket);

        settingsVm.SelectedCloudProviderOption = settingsVm.CloudProviderOptions.Single(o => o.Value == CloudStorageProviderKind.Sftp);
        Assert.False(settingsVm.IsCloudS3Selected);
        Assert.True(settingsVm.IsCloudSftpSelected);

        // 2. Dashboard Cloud Push, Lock Conflict on Pull, Force Unlock, and Refresh Status.
        using var dashboard = new ProfilesDashboardViewModel(
            profiles,
            groups,
            tags,
            proxies,
            cores,
            extensions,
            new StubProfileStorage(),
            new StubLauncher(),
            cloudSyncService: fakeCloud);

        await dashboard.LoadAsync();
        Assert.True(dashboard.HasCloudSync);
        var row = Assert.Single(dashboard.FilteredProfiles);

        await row.CloudPushCommand.ExecuteAsync(null);
        Assert.Equal(ProfileCloudSyncState.Synced, row.CloudSyncState);
        Assert.Equal("Đã đồng bộ", row.CloudSyncLabel);

        // Simulate lock conflict from another machine on pull.
        fakeCloud.SimulateLockConflict = true;
        await row.CloudPullCommand.ExecuteAsync(null);
        Assert.Equal(ProfileCloudSyncState.LockedByOther, row.CloudSyncState);
        Assert.Equal("Đang bị khóa", row.CloudSyncLabel);
        Assert.Contains("other-pc", dashboard.FeedbackMessage);

        // Bulk Force Unlock clears lock.
        row.IsSelected = true;
        await dashboard.ForceUnlockSelectedCommand.ExecuteAsync(null);
        Assert.False(fakeCloud.SimulateLockConflict);
        Assert.Equal(ProfileCloudSyncState.NotSynced, row.CloudSyncState);

        // Pull now succeeds.
        await dashboard.CloudPullSelectedCommand.ExecuteAsync(null);
        Assert.Equal(ProfileCloudSyncState.Synced, row.CloudSyncState);

        // Refresh statuses updates rows cleanly.
        await dashboard.RefreshCloudStatusesCommand.ExecuteAsync(null);
        Assert.Equal(ProfileCloudSyncState.Synced, row.CloudSyncState);

        connFactory.ClearPools();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    private sealed class FakeCloudSyncService : ICloudSyncService
    {
        public CloudSyncSettings Settings { get; set; } = new() { MachineId = "local-pc" };
        public bool SimulateLockConflict { get; set; }

        public Task<CloudSyncSettings> LoadSettingsAsync(CancellationToken ct = default) => Task.FromResult(Settings.Clone());

        public Task SaveSettingsAsync(CloudSyncSettings settings, CancellationToken ct = default)
        {
            Settings = settings.Clone();
            return Task.CompletedTask;
        }

        public Task<CloudConnectionTestResult> TestConnectionAsync(CloudSyncSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new CloudConnectionTestResult(true, "Connected (12 ms).", 12, 1));

        public Task<CloudSyncOperationResult> PushProfileAsync(Guid profileId, bool forceUnlock = false, CancellationToken ct = default) =>
            Task.FromResult(new CloudSyncOperationResult(true, profileId, "Pushed cleanly."));

        public Task<CloudSyncOperationResult> PullProfileAsync(Guid profileId, bool forceUnlock = false, CancellationToken ct = default)
        {
            if (SimulateLockConflict && !forceUnlock)
            {
                return Task.FromResult(new CloudSyncOperationResult(
                    false, profileId, "Profile is locked by machine 'other-pc'.", IsLockConflict: true, LockOwnerMachineId: "other-pc"));
            }

            return Task.FromResult(new CloudSyncOperationResult(true, profileId, "Pulled cleanly."));
        }

        public Task<CloudSyncOperationResult> ForceUnlockAsync(Guid profileId, CancellationToken ct = default)
        {
            SimulateLockConflict = false;
            return Task.FromResult(new CloudSyncOperationResult(true, profileId, "Force unlocked."));
        }

        public Task<ProfileSyncStatus> GetSyncStatusAsync(Guid profileId, CancellationToken ct = default) =>
            Task.FromResult(new ProfileSyncStatus(profileId, ProfileCloudSyncState.Synced, HasRemoteBackup: true, Message: "Synced"));

        public Task<IReadOnlyDictionary<Guid, ProfileSyncStatus>> GetSyncStatusesAsync(IEnumerable<Guid> profileIds, CancellationToken ct = default)
        {
            IReadOnlyDictionary<Guid, ProfileSyncStatus> map = profileIds.ToDictionary(
                id => id,
                id => new ProfileSyncStatus(id, ProfileCloudSyncState.Synced, HasRemoteBackup: true, Message: "Synced"));
            return Task.FromResult(map);
        }

        public Task ReleaseOwnedLocksAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubProfileStorage : IProfileStorageService
    {
        public string ProfilesRootDirectory => "/tmp/profiles";
        public string GetUserDataDirectory(Guid profileId, BrowserEngineType engineType) => $"/tmp/profiles/{profileId:D}";
        public Task<string> CreateUserDataDirectoryAsync(Guid profileId, BrowserEngineType engineType, CancellationToken ct = default) => Task.FromResult(GetUserDataDirectory(profileId, engineType));
        public Task<string> CloneUserDataDirectoryAsync(Guid s, BrowserEngineType se, Guid t, BrowserEngineType te, bool overwrite = false, CancellationToken ct = default) => Task.FromResult(GetUserDataDirectory(t, te));
        public Task<bool> DeleteUserDataDirectoryAsync(Guid profileId, BrowserEngineType? engineType = null, CancellationToken ct = default) => Task.FromResult(true);
        public Task<int> ImportCookiesAsync(Guid p, BrowserEngineType e, string f, CookieFormat fmt, CancellationToken ct = default) => Task.FromResult(0);
        public Task<IReadOnlyList<BrowserCookie>> LoadCookiesAsync(Guid p, BrowserEngineType e, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BrowserCookie>>([]);
        public Task<int> ExportCookiesAsync(Guid p, BrowserEngineType e, string f, CookieFormat fmt, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> ImportBookmarksAsync(Guid p, BrowserEngineType e, string f, CancellationToken ct = default) => Task.FromResult(0);
        public Task<BookmarkDocument> LoadBookmarksAsync(Guid p, BrowserEngineType e, CancellationToken ct = default) => Task.FromResult(new BookmarkDocument());
        public Task ExportBookmarksAsync(Guid p, BrowserEngineType e, string f, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<Guid>> GetProfileExtensionIdsAsync(Guid p, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Guid>>([]);
        public Task<IReadOnlyList<BrowserExtension>> GetProfileExtensionsAsync(Guid p, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BrowserExtension>>([]);
        public Task SetProfileExtensionsAsync(Guid p, IEnumerable<Guid> ids, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddProfileExtensionAsync(Guid p, Guid extId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> RemoveProfileExtensionAsync(Guid p, Guid extId, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class StubLauncher : IBrowserLauncher
    {
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped { add { } remove { } }
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => [];
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(true);
        public Task StopAllAsync(CancellationToken ct = default) => Task.CompletedTask;
        public IBrowserLaunchSession? GetSession(Guid profileId) => null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
