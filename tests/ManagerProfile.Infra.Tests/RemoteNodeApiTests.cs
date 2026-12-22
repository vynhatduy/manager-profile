using ManagerProfile.Api;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Automation;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Infra.Tests;

public sealed class RemoteNodeApiTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-node-api-{Guid.NewGuid():N}");

    public RemoteNodeApiTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task NonLoopbackWithoutApiKey_Throws_AndRemoteNodeClientAuthenticatesWithXApiKey()
    {
        var dbPath = Path.Combine(_tempRoot, "node.db");
        var profilesDir = Path.Combine(_tempRoot, "profiles");
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var groups = new SqliteGroupRepository(connFactory);
        var tags = new SqliteTagRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settings = new SqliteAppSettingsRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);
        var fakeLauncher = new RecordingLauncher();

        var deps = new LocalApiDependencies
        {
            Profiles = profiles,
            Groups = groups,
            Tags = tags,
            Proxies = proxies,
            BrowserCores = cores,
            Extensions = extensions,
            AppSettings = settings,
            ProfileStorage = storage,
            FingerprintGenerator = new FingerprintGenerator(),
            BrowserLauncher = fakeLauncher,
        };

        // 1. Refuse binding non-loopback without API key.
        await using (var unsafeServer = new LocalApiServer(deps, new LocalApiOptions
        {
            Host = "0.0.0.0",
            Port = 0,
            AllowNonLoopbackHost = true,
            ApiKey = null,
        }))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => unsafeServer.StartAsync());
        }

        // Seed browser core + profile.
        await cores.CreateAsync(new BrowserCore
        {
            Name = "Chrome",
            EngineType = BrowserEngineType.Chrome,
            Version = "131.0.0",
            ExecutablePath = "/usr/bin/google-chrome",
            IsSystemBrowser = true,
            IsDefault = true,
            IsInstalled = true,
        });
        var profile = await profiles.CreateAsync(new Profile
        {
            Name = "Remote Worker Profile",
            BrowserEngine = BrowserEngineType.Chrome,
            UserDataDir = storage.GetUserDataDirectory(Guid.NewGuid(), BrowserEngineType.Chrome),
        });

        // 2. Start authenticated headless API server on loopback ephemeral port.
        await using var server = new LocalApiServer(deps, new LocalApiOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            ApiKey = "super-secret-node-key",
            ForceHeadless = true,
        });
        var baseUrl = await server.StartAsync();
        var client = new RemoteNodeClient();

        // Missing key -> 401
        var noKeyNode = new RemoteNode { Name = "VPS-1", BaseUrl = baseUrl, ApiKey = "" };
        var noKeyHealth = await client.CheckHealthAsync(noKeyNode);
        Assert.False(noKeyHealth.Success);
        Assert.Equal(401, noKeyHealth.StatusCode);

        // Wrong key -> 401
        var wrongKeyNode = new RemoteNode { Name = "VPS-1", BaseUrl = baseUrl, ApiKey = "wrong" };
        var wrongHealth = await client.CheckHealthAsync(wrongKeyNode);
        Assert.False(wrongHealth.Success);
        Assert.Equal(401, wrongHealth.StatusCode);

        // Valid key -> full lifecycle works and launches headless=true
        var validNode = new RemoteNode { Name = "VPS-1", BaseUrl = baseUrl, ApiKey = "super-secret-node-key" };
        var okHealth = await client.CheckHealthAsync(validNode);
        Assert.True(okHealth.Success, okHealth.Message);
        Assert.Equal(200, okHealth.StatusCode);

        var (listOk, _, listedProfiles, listStatus) = await client.ListProfilesAsync(validNode);
        Assert.True(listOk);
        Assert.Equal(200, listStatus);
        Assert.Single(listedProfiles);
        Assert.Equal(profile.Id, listedProfiles[0].Id);

        var started = await client.StartProfileAsync(validNode, profile.Id, headless: true);
        Assert.True(started.Success, started.Message);
        Assert.True(fakeLauncher.LastHeadlessFlag);
        Assert.Equal(5555, started.Pid);

        var stopped = await client.StopProfileAsync(validNode, profile.Id);
        Assert.True(stopped.Success, stopped.Message);

        // Test RemoteNodeRepository persistence in AppSettings.
        var nodeRepo = new SqliteAppSettingsRemoteNodeRepository(settings);
        var saved = await nodeRepo.UpsertAsync(validNode);
        Assert.Single(await nodeRepo.GetAllAsync());
        Assert.True(await nodeRepo.DeleteAsync(saved.Id));
        Assert.Empty(await nodeRepo.GetAllAsync());

        connFactory.ClearPools();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    private sealed class RecordingLauncher : IBrowserLauncher
    {
        private readonly Dictionary<Guid, IBrowserLaunchSession> _sessions = [];
        public bool? LastHeadlessFlag { get; private set; }
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped { add { } remove { } }
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => _sessions.Values.ToArray();
        public IBrowserLaunchSession? GetSession(Guid profileId) => _sessions.TryGetValue(profileId, out var s) ? s : null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];

        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default)
        {
            LastHeadlessFlag = request.Headless;
            IBrowserLaunchSession session = new FakeSession(request.Profile.Id);
            _sessions[request.Profile.Id] = session;
            return Task.FromResult(session);
        }

        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default) =>
            Task.FromResult(_sessions.Remove(profileId));

        public Task StopAllAsync(CancellationToken ct = default)
        {
            _sessions.Clear();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private sealed class FakeSession(Guid profileId) : IBrowserLaunchSession
        {
            public Guid ProfileId { get; } = profileId;
            public BrowserEngineType EngineType => BrowserEngineType.Chrome;
            public int ProcessId => 5555;
            public int RemoteDebuggingPort => 9223;
            public string WebSocketDebuggerUrl => "ws://127.0.0.1:9223/devtools/browser/test";
            public int? LocalProxyPort => null;
            public string UserDataDir => "/tmp/udd";
            public DateTimeOffset StartedAt => DateTimeOffset.UtcNow;
            public bool IsRunning => true;
            public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
