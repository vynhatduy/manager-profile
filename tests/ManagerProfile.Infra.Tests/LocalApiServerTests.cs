using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManagerProfile.Api;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Launching;
using ManagerProfile.Infrastructure.Proxies;
using ManagerProfile.Infrastructure.Storage;
using ManagerProfile.Platform.Browsers;

namespace ManagerProfile.Infra.Tests;

public sealed class LocalApiServerTests
{
    [Fact]
    public async Task HealthEndpoint_ReturnsOk_AndBindsLoopbackDynamicPort()
    {
        await using var fixture = await TestApiFixture.CreateAsync(new LocalApiOptions { Port = 0 });

        Assert.True(fixture.Server.IsRunning);
        Assert.NotNull(fixture.Server.ListeningPort);
        Assert.True(fixture.Server.ListeningPort > 0);
        Assert.StartsWith("http://127.0.0.1:", fixture.Server.ListeningUrl, StringComparison.Ordinal);

        using var response = await fixture.Client.GetAsync("/api/v1/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal(0, root.GetProperty("active_sessions").GetInt32());
        Assert.Equal(fixture.Server.ListeningUrl, root.GetProperty("listening_url").GetString());
        Assert.True(root.TryGetProperty("version", out _));
        Assert.True(root.TryGetProperty("timestamp", out _));
    }

    [Fact]
    public async Task EndToEndLifecycle_Create_Filter_Update_Start_CdpWs_Status_Stop_Delete()
    {
        await using var fixture = await TestApiFixture.CreateAsync(new LocalApiOptions { Port = 0 });

        var group = await fixture.Db.Groups.CreateAsync(new ProfileGroup { Name = "Automation" });
        var tagA = await fixture.Db.Tags.CreateAsync(new Tag { Name = "vip" });
        var tagB = await fixture.Db.Tags.CreateAsync(new Tag { Name = "smoke" });
        var proxy = await fixture.Db.Proxies.CreateAsync(new ProxyServer
        {
            Name = "Local Mock Proxy",
            ProxyType = ProxyType.Http,
            Host = "127.0.0.1",
            Port = 8888,
            Username = "u",
            Password = "p",
            Timezone = "Asia/Ho_Chi_Minh",
            Locale = "vi-VN",
        });

        await fixture.Db.BrowserCores.CreateAsync(new BrowserCore
        {
            Name = "Chrome System",
            EngineType = BrowserEngineType.Chrome,
            Version = "131.0.0",
            ExecutablePath = "/usr/bin/google-chrome",
            IsSystemBrowser = true,
            IsDefault = true,
        });

        // 1. POST /api/v1/profiles (auto-generates fingerprint and creates isolated user-data-dir).
        var createPayload = new
        {
            name = "API E2E Profile",
            group_id = group.Id,
            proxy_id = proxy.Id,
            browser_engine = "Chrome",
            tag_ids = new[] { tagA.Id },
            notes = "initial note",
        };
        using var createResp = await fixture.PostJsonAsync("/api/v1/profiles", createPayload);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);

        using var createdDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
        var created = createdDoc.RootElement;
        var profileId = created.GetProperty("id").GetGuid();
        var userDataDir = created.GetProperty("user_data_dir").GetString()!;
        Assert.Equal("API E2E Profile", created.GetProperty("name").GetString());
        Assert.Equal("Stopped", created.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(created.GetProperty("fingerprint_seed").GetString()));
        Assert.NotEqual("{}", created.GetProperty("fingerprint_json").GetString());
        Assert.True(Directory.Exists(userDataDir));

        // 2. GET /api/v1/profiles filters (groupId, tag name, tag id, status, search).
        AssertSingleProfile(await fixture.GetJsonAsync($"/api/v1/profiles?groupId={group.Id}"), profileId);
        AssertSingleProfile(await fixture.GetJsonAsync("/api/v1/profiles?tag=vip"), profileId);
        AssertSingleProfile(await fixture.GetJsonAsync($"/api/v1/profiles?tag={tagA.Id}"), profileId);
        AssertSingleProfile(await fixture.GetJsonAsync("/api/v1/profiles?status=Stopped"), profileId);
        AssertSingleProfile(await fixture.GetJsonAsync("/api/v1/profiles?search=initial%20note"), profileId);
        Assert.Equal(0, (await fixture.GetJsonAsync("/api/v1/profiles?tag=nonexistent")).RootElement.GetArrayLength());

        // 3. PUT /api/v1/profiles/{id}.
        using var updateResp = await fixture.PutJsonAsync($"/api/v1/profiles/{profileId}", new
        {
            name = "API E2E Updated",
            notes = "updated note",
            tag_ids = new[] { tagA.Id, tagB.Id },
        });
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        using var updatedDoc = JsonDocument.Parse(await updateResp.Content.ReadAsStringAsync());
        Assert.Equal("API E2E Updated", updatedDoc.RootElement.GetProperty("name").GetString());
        Assert.Equal(2, updatedDoc.RootElement.GetProperty("tag_ids").GetArrayLength());

        // 4. POST /api/v1/profiles/{id}/start (empty body).
        using var startResp = await fixture.Client.PostAsync($"/api/v1/profiles/{profileId}/start", content: null);
        Assert.Equal(HttpStatusCode.OK, startResp.StatusCode);

        using var startDoc = JsonDocument.Parse(await startResp.Content.ReadAsStringAsync());
        var startRoot = startDoc.RootElement;
        Assert.Equal(profileId, startRoot.GetProperty("profile_id").GetGuid());
        Assert.Equal(4242, startRoot.GetProperty("pid").GetInt32());
        var debugPort = startRoot.GetProperty("remote_debugging_port").GetInt32();
        var wsEndpoint = startRoot.GetProperty("ws_endpoint").GetString()!;
        var proxyLocalPort = startRoot.GetProperty("proxy_local_port").GetInt32();
        Assert.True(debugPort > 0);
        Assert.True(proxyLocalPort > 0);
        Assert.StartsWith($"ws://127.0.0.1:{debugPort}/", wsEndpoint, StringComparison.Ordinal);
        Assert.Equal("Running", startRoot.GetProperty("status").GetString());
        Assert.Equal(1, fixture.ProxyBridge.ActiveSessionCount);
        Assert.Equal(1, fixture.PortAllocator.AllocatedCount);

        // 5. Connect real ClientWebSocket to ws_endpoint returned by REST API and run a CDP command.
        using (var ws = new ClientWebSocket())
        {
            await ws.ConnectAsync(new Uri(wsEndpoint), CancellationToken.None);
            var cmdBytes = Encoding.UTF8.GetBytes("""{"id":99,"method":"Browser.getVersion","params":{}}""");
            await ws.SendAsync(cmdBytes, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);

            var recvBuf = new byte[4096];
            var recv = await ws.ReceiveAsync(recvBuf, CancellationToken.None);
            var replyText = Encoding.UTF8.GetString(recvBuf, 0, recv.Count);
            using var replyDoc = JsonDocument.Parse(replyText);
            Assert.Equal(99, replyDoc.RootElement.GetProperty("id").GetInt32());
            Assert.Equal("Chrome/131.0.0.0", replyDoc.RootElement.GetProperty("result").GetProperty("product").GetString());
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
        }

        // 6. GET /api/v1/profiles/{id}/status while running.
        using var statusRunningDoc = await fixture.GetJsonAsync($"/api/v1/profiles/{profileId}/status");
        var statusRunning = statusRunningDoc.RootElement;
        Assert.Equal("Running", statusRunning.GetProperty("status").GetString());
        Assert.Equal(4242, statusRunning.GetProperty("pid").GetInt32());
        Assert.True(statusRunning.GetProperty("ram_bytes").GetInt64() >= 0);
        Assert.Equal(debugPort, statusRunning.GetProperty("remote_debugging_port").GetInt32());
        Assert.Equal(wsEndpoint, statusRunning.GetProperty("ws_endpoint").GetString());
        Assert.Equal(proxyLocalPort, statusRunning.GetProperty("proxy_local_port").GetInt32());

        // 7. Starting again or deleting while running returns 409 Conflict.
        using var dupStart = await fixture.Client.PostAsync($"/api/v1/profiles/{profileId}/start", content: null);
        Assert.Equal(HttpStatusCode.Conflict, dupStart.StatusCode);

        using var conflictDelete = await fixture.Client.DeleteAsync($"/api/v1/profiles/{profileId}");
        Assert.Equal(HttpStatusCode.Conflict, conflictDelete.StatusCode);

        // 8. POST /api/v1/profiles/{id}/stop.
        using var stopResp = await fixture.Client.PostAsync($"/api/v1/profiles/{profileId}/stop", content: null);
        Assert.Equal(HttpStatusCode.OK, stopResp.StatusCode);
        using var stopDoc = JsonDocument.Parse(await stopResp.Content.ReadAsStringAsync());
        Assert.True(stopDoc.RootElement.GetProperty("stopped").GetBoolean());
        Assert.Equal("Stopped", stopDoc.RootElement.GetProperty("status").GetString());
        Assert.Equal(0, fixture.ProxyBridge.ActiveSessionCount);
        Assert.Equal(0, fixture.PortAllocator.AllocatedCount);

        using var statusStoppedDoc = await fixture.GetJsonAsync($"/api/v1/profiles/{profileId}/status");
        var statusStopped = statusStoppedDoc.RootElement;
        Assert.Equal("Stopped", statusStopped.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, statusStopped.GetProperty("pid").ValueKind);
        Assert.Equal(JsonValueKind.Null, statusStopped.GetProperty("ws_endpoint").ValueKind);
        Assert.Equal(JsonValueKind.Null, statusStopped.GetProperty("proxy_local_port").ValueKind);

        // 9. DELETE /api/v1/profiles/{id} soft-deletes (keeps user-data-dir); ?permanent=true purges DB and disk.
        using var deleteResp = await fixture.Client.DeleteAsync($"/api/v1/profiles/{profileId}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResp.StatusCode);
        var softDeleted = await fixture.Db.Profiles.GetByIdAsync(profileId);
        Assert.NotNull(softDeleted);
        Assert.NotNull(softDeleted!.DeletedAtUtc);
        Assert.True(Directory.Exists(userDataDir));
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync($"/api/v1/profiles/{profileId}")).StatusCode);

        using var permDeleteResp = await fixture.Client.DeleteAsync($"/api/v1/profiles/{profileId}?permanent=true");
        Assert.Equal(HttpStatusCode.NoContent, permDeleteResp.StatusCode);
        Assert.Null(await fixture.Db.Profiles.GetByIdAsync(profileId));
        Assert.False(Directory.Exists(userDataDir));
    }

    [Fact]
    public async Task ErrorResponses_AndForceDelete_WorkCleanly()
    {
        await using var fixture = await TestApiFixture.CreateAsync(new LocalApiOptions { Port = 0 });
        var missingId = Guid.NewGuid();

        // 404 on unknown profile across endpoints.
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync($"/api/v1/profiles/{missingId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.PutJsonAsync($"/api/v1/profiles/{missingId}", new { name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.DeleteAsync($"/api/v1/profiles/{missingId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.PostAsync($"/api/v1/profiles/{missingId}/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.PostAsync($"/api/v1/profiles/{missingId}/stop", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync($"/api/v1/profiles/{missingId}/status")).StatusCode);

        // 400 on invalid GUID & invalid query parameters.
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.GetAsync("/api/v1/profiles/not-a-guid")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.GetAsync("/api/v1/profiles?groupId=bad")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.GetAsync("/api/v1/profiles?status=Banana")).StatusCode);

        // 400 on empty name, malformed JSON, nonexistent proxy_id, and inconsistent fingerprint.
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.PostJsonAsync("/api/v1/profiles", new { name = "   " })).StatusCode);

        using var badJsonContent = new StringContent("{not-json", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.PostAsync("/api/v1/profiles", badJsonContent)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.PostJsonAsync("/api/v1/profiles", new
        {
            name = "Bad FK",
            proxy_id = Guid.NewGuid(),
        })).StatusCode);

        var contradictoryFp = new FingerprintGenerator().Generate(new FingerprintGenerationOptions(
            "seed-x", FingerprintOs.Windows, BrowserEngineType.Chrome));
        contradictoryFp.WebGl = new WebGlFingerprint("Apple Inc.", "Apple M3", "Apple Inc.", "Apple M3");
        using var badFpResp = await fixture.PostJsonAsync("/api/v1/profiles", new
        {
            name = "Bad FP",
            fingerprint_json = contradictoryFp.ToJson(),
        });
        Assert.Equal(HttpStatusCode.BadRequest, badFpResp.StatusCode);
        using var badFpDoc = JsonDocument.Parse(await badFpResp.Content.ReadAsStringAsync());
        Assert.Equal("inconsistent_fingerprint", badFpDoc.RootElement.GetProperty("error").GetString());
        Assert.True(badFpDoc.RootElement.GetProperty("details").GetArrayLength() > 0);

        // Force delete stops running profile and cleans SQLite + disk.
        await fixture.Db.BrowserCores.CreateAsync(new BrowserCore
        {
            Name = "Chrome",
            EngineType = BrowserEngineType.Chrome,
            Version = "131.0.0",
            ExecutablePath = "/usr/bin/google-chrome",
            IsSystemBrowser = true,
            IsDefault = true,
        });

        using var createResp = await fixture.PostJsonAsync("/api/v1/profiles", new { name = "Force Delete Target" });
        using var createdDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
        var id = createdDoc.RootElement.GetProperty("id").GetGuid();
        var udd = createdDoc.RootElement.GetProperty("user_data_dir").GetString()!;

        using var startResp = await fixture.Client.PostAsync($"/api/v1/profiles/{id}/start", null);
        Assert.Equal(HttpStatusCode.OK, startResp.StatusCode);
        Assert.Equal(1, fixture.PortAllocator.AllocatedCount);

        using var forceDeleteResp = await fixture.Client.DeleteAsync($"/api/v1/profiles/{id}?force=true");
        Assert.Equal(HttpStatusCode.NoContent, forceDeleteResp.StatusCode);
        Assert.Equal(0, fixture.PortAllocator.AllocatedCount);
        var softDeletedForce = await fixture.Db.Profiles.GetByIdAsync(id);
        Assert.NotNull(softDeletedForce);
        Assert.NotNull(softDeletedForce!.DeletedAtUtc);
        Assert.True(Directory.Exists(udd));

        using var permForceDeleteResp = await fixture.Client.DeleteAsync($"/api/v1/profiles/{id}?permanent=true");
        Assert.Equal(HttpStatusCode.NoContent, permForceDeleteResp.StatusCode);
        Assert.Null(await fixture.Db.Profiles.GetByIdAsync(id));
        Assert.False(Directory.Exists(udd));
    }

    [Fact]
    public async Task PortConfiguration_ReadsAppSettings_AndBlocksNonLoopbackByDefault()
    {
        var freePort = GetFreeLoopbackPort();
        await using var fixture = await TestApiFixture.CreateAsync(
            new LocalApiOptions { Port = null },
            configuredAppSettingPort: freePort);

        Assert.Equal(freePort, fixture.Server.ListeningPort);
        Assert.Equal($"http://127.0.0.1:{freePort}", fixture.Server.ListeningUrl);

        Assert.Throws<InvalidOperationException>(() =>
            LocalApiServer.ResolveBindAddress("0.0.0.0", allowNonLoopback: false));

        Assert.Equal(IPAddress.Loopback, LocalApiServer.ResolveBindAddress("localhost", allowNonLoopback: false));
        Assert.Equal(IPAddress.Any, LocalApiServer.ResolveBindAddress("0.0.0.0", allowNonLoopback: true));
    }

    [Fact]
    public async Task StartupUrls_RoundTripAndValidation_WorkViaLocalRestApi()
    {
        await using var fixture = await TestApiFixture.CreateAsync(new LocalApiOptions { Port = 0 });

        using var invalidResp = await fixture.PostJsonAsync("/api/v1/profiles", new
        {
            name = "Bad URLs Profile",
            startup_urls = new[] { "javascript:alert(1)" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidResp.StatusCode);

        using var createResp = await fixture.PostJsonAsync("/api/v1/profiles", new
        {
            name = "Multi URL Profile",
            startup_urls = new[] { "https://alpha.example", "http://beta.example/path", "https://alpha.example" },
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        using var createdDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
        var id = createdDoc.RootElement.GetProperty("id").GetGuid();
        Assert.Equal("https://alpha.example", createdDoc.RootElement.GetProperty("startup_url").GetString());
        var urls = createdDoc.RootElement.GetProperty("startup_urls").EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray();
        Assert.Equal(["https://alpha.example", "http://beta.example/path"], urls);

        using var updateResp = await fixture.PutJsonAsync($"/api/v1/profiles/{id}", new
        {
            startup_urls = new[] { "https://gamma.example" },
        });
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        using var updatedDoc = JsonDocument.Parse(await updateResp.Content.ReadAsStringAsync());
        Assert.Equal("https://gamma.example", updatedDoc.RootElement.GetProperty("startup_url").GetString());
        Assert.Single(updatedDoc.RootElement.GetProperty("startup_urls").EnumerateArray());
    }

    private static void AssertSingleProfile(JsonDocument doc, Guid expectedId)
    {
        using (doc)
        {
            Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
            Assert.Equal(1, doc.RootElement.GetArrayLength());
            Assert.Equal(expectedId, doc.RootElement[0].GetProperty("id").GetGuid());
        }
    }

    private static int GetFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class TestApiFixture : IAsyncDisposable
    {
        private readonly string _tempRoot;
        private readonly List<MockCdpServer> _cdpServers;

        public SqliteTestDatabase Db { get; }
        public ProfileStorageService Storage { get; }
        public LocalProxyBridge ProxyBridge { get; }
        public DebugPortAllocator PortAllocator { get; }
        public ChromiumLauncher Launcher { get; }
        public LocalApiServer Server { get; }
        public HttpClient Client { get; }

        private TestApiFixture(
            string tempRoot,
            SqliteTestDatabase db,
            ProfileStorageService storage,
            LocalProxyBridge proxyBridge,
            DebugPortAllocator portAllocator,
            ChromiumLauncher launcher,
            LocalApiServer server,
            HttpClient client,
            List<MockCdpServer> cdpServers)
        {
            _tempRoot = tempRoot;
            _cdpServers = cdpServers;
            Db = db;
            Storage = storage;
            ProxyBridge = proxyBridge;
            PortAllocator = portAllocator;
            Launcher = launcher;
            Server = server;
            Client = client;
        }

        public static async Task<TestApiFixture> CreateAsync(LocalApiOptions options, int? configuredAppSettingPort = null)
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileApiTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);

            var db = new SqliteTestDatabase();
            await db.InitializeAsync();
            if (configuredAppSettingPort.HasValue)
            {
                await db.Settings.SetAsync(LocalApiOptions.PortSettingKey, configuredAppSettingPort.Value.ToString());
            }

            var storage = new ProfileStorageService(
                new ProfileStorageOptions(Path.Combine(tempRoot, "profiles")),
                db.Profiles,
                db.Extensions);

            var bridge = new LocalProxyBridge();
            var allocator = new DebugPortAllocator();
            var cdpServers = new List<MockCdpServer>();
            var probe = new FakeFileProbe(["/usr/bin/google-chrome"]);

            var starter = new FakeProcessStarter((_, args) =>
            {
                var portArg = args.Single(a => a.StartsWith("--remote-debugging-port=", StringComparison.Ordinal));
                var debugPort = int.Parse(portArg["--remote-debugging-port=".Length..]);
                var cdp = MockCdpServer.Start(debugPort);
                lock (cdpServers)
                {
                    cdpServers.Add(cdp);
                }

                return new FakeProcessHandle(4242, () => cdp.DisposeAsync().AsTask());
            });

            var launcher = new ChromiumLauncher(
                proxyBridge: bridge,
                portAllocator: allocator,
                processStarter: starter,
                fileSystemProbe: probe,
                options: new ChromiumLauncherOptions { CdpReadyTimeout = TimeSpan.FromSeconds(5), CdpCommandTimeout = TimeSpan.FromSeconds(5) },
                profileRepository: db.Profiles);

            var server = new LocalApiServer(new LocalApiDependencies
            {
                Profiles = db.Profiles,
                Groups = db.Groups,
                Tags = db.Tags,
                Proxies = db.Proxies,
                BrowserCores = db.BrowserCores,
                Extensions = db.Extensions,
                AppSettings = db.Settings,
                ProfileStorage = storage,
                FingerprintGenerator = new FingerprintGenerator(),
                BrowserLauncher = launcher,
            }, options);

            var baseUrl = await server.StartAsync();
            var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(baseUrl),
            };

            var fixture = new TestApiFixture(tempRoot, db, storage, bridge, allocator, launcher, server, client, cdpServers);
            return fixture;
        }

        public Task<HttpResponseMessage> PostJsonAsync(string url, object payload) =>
            Client.PostAsync(url, new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"));

        public Task<HttpResponseMessage> PutJsonAsync(string url, object payload) =>
            Client.PutAsync(url, new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"));

        public async Task<JsonDocument> GetJsonAsync(string url)
        {
            using var resp = await Client.GetAsync(url);
            resp.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Server.DisposeAsync();
            await Launcher.DisposeAsync();
            await ProxyBridge.DisposeAsync();
            foreach (var cdp in _cdpServers)
            {
                await cdp.DisposeAsync();
            }

            await Db.DisposeAsync();
            try
            {
                if (Directory.Exists(_tempRoot))
                {
                    Directory.Delete(_tempRoot, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private sealed class FakeFileProbe(IEnumerable<string> existingFiles) : IFileSystemProbe
    {
        private readonly HashSet<string> _files = new(existingFiles, StringComparer.Ordinal);
        public bool FileExists(string path) => _files.Contains(path);
        public bool DirectoryExists(string path) => false;
        public bool IsExecutable(string path) => _files.Contains(path);
        public void EnsureExecutable(string path) { }
        public void ApplyUnixPermissions(string path, int mode) { }
        public string? GetEnvironmentVariable(string name) => null;
        public string? GetHomeDirectory() => null;
        public IReadOnlyList<string> GetPathDirectories() => [];
    }

    private sealed class FakeProcessStarter(Func<string, IReadOnlyList<string>, IBrowserProcessHandle> onStart) : IBrowserProcessStarter
    {
        public IBrowserProcessHandle Start(string executablePath, IReadOnlyList<string> arguments) =>
            onStart(executablePath, arguments);
    }

    private sealed class FakeProcessHandle(int pid, Func<Task>? onStop = null) : IBrowserProcessHandle
    {
        private int _stopped;
        public int ProcessId => pid;
        public bool HasExited => Volatile.Read(ref _stopped) != 0;

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            if (onStop is not null)
            {
                await onStop();
            }
        }

        public ValueTask DisposeAsync() => new(StopAsync());
    }

    private sealed class MockCdpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly int _port;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private int _disposed;

        private MockCdpServer(int port)
        {
            _port = port;
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            _loop = Task.Run(AcceptLoopAsync);
        }

        public static MockCdpServer Start(int port) => new(port);

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    _ = Task.Run(() => HandleClientAsync(client));
                }
                catch
                {
                    break;
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var header = await ReadHeaderAsync(stream);
                if (header is null) return;

                if (header.StartsWith("GET /json/version ", StringComparison.Ordinal))
                {
                    var body = "{\"Browser\":\"Chrome/131.0.0.0\",\"Protocol-Version\":\"1.3\",\"webSocketDebuggerUrl\":\"ws://127.0.0.1:" + _port + "/devtools/browser/mock-api\"}";
                    var bodyBytes = Encoding.UTF8.GetBytes(body);
                    var resp = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(resp);
                    await stream.WriteAsync(bodyBytes);
                    await stream.FlushAsync();
                    return;
                }

                var wsKey = header.Split("\r\n")
                    .FirstOrDefault(l => l.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))?
                    .Split(':', 2)[1].Trim();
                if (string.IsNullOrEmpty(wsKey)) return;

                var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(wsKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                var upgrade = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n");
                await stream.WriteAsync(upgrade);
                await stream.FlushAsync();

                while (!_cts.IsCancellationRequested)
                {
                    var text = await ReadTextFrameAsync(stream);
                    if (text is null)
                    {
                        try
                        {
                            await stream.WriteAsync(new byte[] { 0x88, 0x00 });
                            await stream.FlushAsync();
                        }
                        catch
                        {
                        }

                        break;
                    }

                    using var doc = JsonDocument.Parse(text);
                    var id = doc.RootElement.GetProperty("id").GetInt32();
                    var method = doc.RootElement.GetProperty("method").GetString();
                    var sessionId = doc.RootElement.TryGetProperty("sessionId", out var sidProp) ? sidProp.GetString() : null;
                    string reply;
                    if (method == "Browser.getVersion")
                    {
                        reply = "{\"id\":" + id + ",\"result\":{\"product\":\"Chrome/131.0.0.0\"}}";
                    }
                    else if (method == "Target.getTargets")
                    {
                        reply = "{\"id\":" + id + ",\"result\":{\"targetInfos\":[{\"targetId\":\"mock-page-api\",\"type\":\"page\",\"url\":\"chrome://newtab/\"}]}}";
                    }
                    else if (method == "Target.attachToTarget")
                    {
                        reply = "{\"id\":" + id + ",\"result\":{\"sessionId\":\"mock-api-session\"}}";
                    }
                    else if (method is not null &&
                             (method.StartsWith("Emulation.", StringComparison.Ordinal) || method.StartsWith("Network.", StringComparison.Ordinal)) &&
                             string.IsNullOrWhiteSpace(sessionId))
                    {
                        reply = "{\"id\":" + id + ",\"error\":{\"code\":-32601,\"message\":\"'" + method + "' wasn't found\"}}";
                    }
                    else
                    {
                        reply = "{\"id\":" + id + ",\"result\":{}}";
                    }

                    await SendTextFrameAsync(stream, reply);
                }
            }
        }

        private static async Task<string?> ReadHeaderAsync(NetworkStream stream)
        {
            var bytes = new List<byte>();
            var b = new byte[1];
            while (bytes.Count < 8192)
            {
                if (await stream.ReadAsync(b) == 0) return null;
                bytes.Add(b[0]);
                var n = bytes.Count;
                if (n >= 4 && bytes[n - 4] == '\r' && bytes[n - 3] == '\n' && bytes[n - 2] == '\r' && bytes[n - 1] == '\n')
                {
                    return Encoding.ASCII.GetString(bytes.ToArray(), 0, n - 4);
                }
            }

            return null;
        }

        private static async Task<string?> ReadTextFrameAsync(NetworkStream stream)
        {
            var head = new byte[2];
            if (!await TryReadExactAsync(stream, head)) return null;
            if ((head[0] & 0x0F) == 0x08) return null;
            var masked = (head[1] & 0x80) != 0;
            long len = head[1] & 0x7F;
            if (len == 126)
            {
                var ext = new byte[2];
                if (!await TryReadExactAsync(stream, ext)) return null;
                len = BinaryPrimitives.ReadUInt16BigEndian(ext);
            }
            else if (len == 127)
            {
                var ext = new byte[8];
                if (!await TryReadExactAsync(stream, ext)) return null;
                len = (long)BinaryPrimitives.ReadUInt64BigEndian(ext);
            }

            var mask = new byte[4];
            if (masked && !await TryReadExactAsync(stream, mask)) return null;
            var payload = new byte[len];
            if (!await TryReadExactAsync(stream, payload)) return null;
            if (masked)
            {
                for (var i = 0; i < payload.Length; i++) payload[i] ^= mask[i % 4];
            }

            return Encoding.UTF8.GetString(payload);
        }

        private static async Task SendTextFrameAsync(NetworkStream stream, string text)
        {
            var payload = Encoding.UTF8.GetBytes(text);
            using var ms = new MemoryStream();
            ms.WriteByte(0x81);
            ms.WriteByte((byte)payload.Length);
            ms.Write(payload);
            await stream.WriteAsync(ms.ToArray());
            await stream.FlushAsync();
        }

        private static async Task<bool> TryReadExactAsync(NetworkStream stream, byte[] buffer)
        {
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(offset));
                if (read == 0) return false;
                offset += read;
            }

            return true;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _cts.Cancel();
            _listener.Stop();
            try { await _loop; } catch { }
            _cts.Dispose();
        }
    }
}
