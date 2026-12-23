using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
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
using ManagerProfile.Platform.Processes;

namespace ManagerProfile.Infra.Tests;

public sealed class ResourceLimiterTests
{
    [Fact]
    public void ChromiumArgumentBuilder_MapsResourceLimitFlags_AndOmitsWhenDisabled()
    {
        var builder = new ChromiumArgumentBuilder();

        var defaultArgs = builder.Build(new ChromiumArgumentContext
        {
            EngineType = BrowserEngineType.Chrome,
            UserDataDir = "/tmp/rl-default",
            RemoteDebuggingPort = 9222,
            ResourceLimits = new ResourceLimitConfig { RamOptimizationMode = RamOptimizationMode.Standard },
        });
        Assert.DoesNotContain(defaultArgs, a => a.StartsWith("--blink-settings=", StringComparison.Ordinal));
        Assert.DoesNotContain(defaultArgs, a => a == "--mute-audio");
        Assert.DoesNotContain(defaultArgs, a => a == "--disable-gpu");
        Assert.DoesNotContain(defaultArgs, a => a.StartsWith("--js-flags=", StringComparison.Ordinal));

        var limitedArgs = builder.Build(new ChromiumArgumentContext
        {
            EngineType = BrowserEngineType.PortableChromium,
            UserDataDir = "/tmp/rl-limited",
            RemoteDebuggingPort = 9223,
            ResourceLimits = new ResourceLimitConfig
            {
                RamOptimizationMode = RamOptimizationMode.Standard,
                BlockImages = true,
                BlockMedia = true,
                DisableGpu = true,
                MaxMemoryMb = 512,
            },
        });
        Assert.Contains("--blink-settings=imagesEnabled=false", limitedArgs);
        Assert.Contains("--mute-audio", limitedArgs);
        Assert.Contains("--autoplay-policy=user-gesture-required", limitedArgs);
        Assert.Contains("--disable-gpu", limitedArgs);
        Assert.Contains("--js-flags=--max-old-space-size=384", limitedArgs);
    }

    [Fact]
    public async Task ChromiumLauncher_SendsNetworkEnableAndSetBlockedUrls_ViaCdp()
    {
        await using var bridge = new LocalProxyBridge();
        var portAllocator = new DebugPortAllocator();
        var probe = new FakeFileProbe(["/usr/bin/google-chrome"]);
        MockCdpServer? cdpServer = null;

        var starter = new FakeProcessStarter((_, args) =>
        {
            var debugPort = int.Parse(args.Single(a => a.StartsWith("--remote-debugging-port=", StringComparison.Ordinal))["--remote-debugging-port=".Length..]);
            cdpServer = MockCdpServer.Start(debugPort);
            return new FakeProcessHandle(3131, () => cdpServer.DisposeAsync().AsTask());
        });

        await using var launcher = new ChromiumLauncher(
            proxyBridge: bridge,
            portAllocator: portAllocator,
            processStarter: starter,
            fileSystemProbe: probe);

        var limits = new ResourceLimitConfig
        {
            BlockImages = true,
            BlockMedia = true,
            BlockFonts = true,
            BlockedUrlPatterns = ["*doubleclick.net*", " *analytics.example.com* "],
        };

        var session = await launcher.LaunchAsync(new BrowserLaunchRequest
        {
            Profile = new Profile
            {
                Name = "Blocked Profile",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = "/tmp/blocked-1",
                ResourceLimitJson = limits.ToJson(),
            },
            BrowserCore = new BrowserCore
            {
                Name = "Chrome",
                EngineType = BrowserEngineType.Chrome,
                Version = "131.0.0",
                ExecutablePath = "/usr/bin/google-chrome",
                IsSystemBrowser = true,
            },
        });

        try
        {
            Assert.NotNull(cdpServer);
            var methods = cdpServer.ReceivedCommands.Select(c => c.Method).ToArray();
            Assert.Contains("Network.enable", methods);
            Assert.Contains("Network.setBlockedURLs", methods);

            var blockCmd = cdpServer.ReceivedCommands.Single(c => c.Method == "Network.setBlockedURLs");
            var urls = blockCmd.ParamsJson.GetProperty("urls").EnumerateArray().Select(e => e.GetString()).ToArray();
            Assert.Contains("*.png", urls);
            Assert.Contains("*.mp4", urls);
            Assert.Contains("*.woff2", urls);
            Assert.Contains("*doubleclick.net*", urls);
            Assert.Contains("*analytics.example.com*", urls);
        }
        finally
        {
            await session.StopAsync();
        }
    }

    [Fact]
    public void WindowsJobObjectNative_CreateLimitInfo_SetsJobMemoryFlagAndBytes()
    {
        Assert.Equal(0x00000200u, WindowsJobObjectNative.JOB_OBJECT_LIMIT_JOB_MEMORY);

        var noMem = WindowsJobObjectNative.CreateLimitInfo(killOnClose: true, maxMemoryMb: 0);
        Assert.Equal(WindowsJobObjectNative.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE, noMem.BasicLimitInformation.LimitFlags);
        Assert.Equal(UIntPtr.Zero, noMem.JobMemoryLimit);

        var limited = WindowsJobObjectNative.CreateLimitInfo(killOnClose: true, maxMemoryMb: 512);
        Assert.Equal(
            WindowsJobObjectNative.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | WindowsJobObjectNative.JOB_OBJECT_LIMIT_JOB_MEMORY,
            limited.BasicLimitInformation.LimitFlags);
        Assert.Equal((UIntPtr)(512UL * 1024UL * 1024UL), limited.JobMemoryLimit);
    }

    [Fact]
    public async Task PosixProcessGroup_MonitorsIsOverMemoryLimit_WithoutSudo()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        await using var manager = new PosixProcessGroupManager();
        var lowId = Guid.NewGuid();
        var highId = Guid.NewGuid();

        // Allocate > 2 MB of real private memory so accurate Linux PSS exceeds the 1 MB threshold
        // (plain `sh` + `sleep` shares libc and is under 1 MB PSS).
        manager.Start(lowId, "/bin/sh", ["-c", "a=\"$(dd if=/dev/zero bs=1024 count=2560 2>/dev/null | tr '\\0' 'a')\"; sleep 20 & wait"], launchOptions: new ProcessLaunchOptions(ProcessCpuPriority.BelowNormal, MaxMemoryMb: 1));
        manager.Start(highId, "/bin/sh", ["-c", "sleep 20 & wait"], launchOptions: new ProcessLaunchOptions(ProcessCpuPriority.Normal, MaxMemoryMb: 512));

        try
        {
            // Give child sleep processes a moment to spawn and allocate RSS (> 1 MB total on Linux).
            ManagedProcessSnapshot? lowSnap = null;
            for (var i = 0; i < 40; i++)
            {
                lowSnap = manager.GetSnapshot(lowId);
                if (lowSnap is { MemoryBytes: > 1024L * 1024L })
                {
                    break;
                }

                await Task.Delay(25);
            }

            Assert.NotNull(lowSnap);
            Assert.True(lowSnap.MemoryBytes > 1024L * 1024L);
            Assert.Equal(1024L * 1024L, lowSnap.MaxMemoryBytes);
            Assert.True(lowSnap.IsOverMemoryLimit);

            var highSnap = manager.GetSnapshot(highId);
            Assert.NotNull(highSnap);
            Assert.Equal(512L * 1024L * 1024L, highSnap.MaxMemoryBytes);
            Assert.False(highSnap.IsOverMemoryLimit);
        }
        finally
        {
            await manager.StopAllAsync();
        }
    }

    [Fact]
    public async Task LocalApiServer_ResourceLimitsRoundTrip_OverMemoryStatus_AndValidation()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileApiRlTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        var db = new SqliteTestDatabase();
        await db.InitializeAsync();
        await using var bridge = new LocalProxyBridge();
        var allocator = new DebugPortAllocator();
        var storage = new ProfileStorageService(new ProfileStorageOptions(Path.Combine(tempRoot, "profiles")), db.Profiles, db.Extensions);
        MockCdpServer? cdp = null;

        var launcher = new ChromiumLauncher(
            proxyBridge: bridge,
            portAllocator: allocator,
            processStarter: new FakeProcessStarter((_, args) =>
            {
                var p = int.Parse(args.Single(a => a.StartsWith("--remote-debugging-port=", StringComparison.Ordinal))["--remote-debugging-port=".Length..]);
                cdp = MockCdpServer.Start(p);
                return new FakeProcessHandle(5050, () => cdp.DisposeAsync().AsTask());
            }),
            fileSystemProbe: new FakeFileProbe(["/usr/bin/google-chrome"]),
            profileRepository: db.Profiles);

        await using var server = new LocalApiServer(new LocalApiDependencies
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
        }, new LocalApiOptions { Port = 0 });

        try
        {
            var baseUrl = await server.StartAsync();
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(baseUrl) };

            await db.BrowserCores.CreateAsync(new BrowserCore { Name = "Chrome", EngineType = BrowserEngineType.Chrome, Version = "131", ExecutablePath = "/usr/bin/google-chrome", IsDefault = true });

            // Invalid negative max_memory_mb -> 400.
            using var badResp = await client.PostAsync(
                "/api/v1/profiles",
                new StringContent("""{"name":"Bad","resource_limits":{"max_memory_mb":-10}}""", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);

            // Create with resource_limits.
            using var createResp = await client.PostAsync(
                "/api/v1/profiles",
                new StringContent(
                    """{"name":"RL API","resource_limits":{"block_images":true,"block_media":true,"block_fonts":false,"blocked_url_patterns":["*ads.test*"],"cpu_priority":"BelowNormal","max_memory_mb":256,"disable_gpu":true}}""",
                    Encoding.UTF8,
                    "application/json"));
            Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);

            using var createdDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
            var id = createdDoc.RootElement.GetProperty("id").GetGuid();
            var rl = createdDoc.RootElement.GetProperty("resource_limits");
            Assert.True(rl.GetProperty("block_images").GetBoolean());
            Assert.True(rl.GetProperty("block_media").GetBoolean());
            Assert.Equal("BelowNormal", rl.GetProperty("cpu_priority").GetString());
            Assert.Equal(256, rl.GetProperty("max_memory_mb").GetInt32());
            Assert.True(rl.GetProperty("disable_gpu").GetBoolean());

            // Start -> status exposes over_memory_limit.
            using var startResp = await client.PostAsync($"/api/v1/profiles/{id}/start", null);
            Assert.Equal(HttpStatusCode.OK, startResp.StatusCode);
            Assert.Contains("Network.setBlockedURLs", cdp!.ReceivedCommands.Select(c => c.Method));

            using var statusResp = await client.GetAsync($"/api/v1/profiles/{id}/status");
            using var statusDoc = JsonDocument.Parse(await statusResp.Content.ReadAsStringAsync());
            Assert.False(statusDoc.RootElement.GetProperty("over_memory_limit").GetBoolean());

            await client.PostAsync($"/api/v1/profiles/{id}/stop", null);
        }
        finally
        {
            await launcher.DisposeAsync();
            await db.DisposeAsync();
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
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
        public IBrowserProcessHandle Start(string executablePath, IReadOnlyList<string> arguments) => onStart(executablePath, arguments);
    }

    private sealed class FakeProcessHandle(int pid, Func<Task>? onStop = null) : IBrowserProcessHandle
    {
        private int _stopped;
        public int ProcessId => pid;
        public bool HasExited => Volatile.Read(ref _stopped) != 0;
        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            if (onStop is not null) await onStop();
        }
        public ValueTask DisposeAsync() => new(StopAsync());
    }

    private sealed record RecordedCmd(string Method, JsonElement ParamsJson);

    private sealed class MockCdpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly int _port;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private int _disposed;

        public ConcurrentQueue<RecordedCmd> ReceivedCommands { get; } = new();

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
                catch { break; }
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
                    var body = "{\"Browser\":\"Chrome/131.0.0.0\",\"Protocol-Version\":\"1.3\",\"webSocketDebuggerUrl\":\"ws://127.0.0.1:" + _port + "/devtools/browser/mock-rl\"}";
                    var bodyBytes = Encoding.UTF8.GetBytes(body);
                    var resp = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(resp);
                    await stream.WriteAsync(bodyBytes);
                    await stream.FlushAsync();
                    return;
                }

                var wsKey = header.Split("\r\n").FirstOrDefault(l => l.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))?.Split(':', 2)[1].Trim();
                if (string.IsNullOrEmpty(wsKey)) return;
                var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(wsKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"));
                await stream.FlushAsync();

                while (!_cts.IsCancellationRequested)
                {
                    var text = await ReadTextFrameAsync(stream);
                    if (text is null)
                    {
                        try { await stream.WriteAsync(new byte[] { 0x88, 0x00 }); await stream.FlushAsync(); } catch { }
                        break;
                    }

                    using var doc = JsonDocument.Parse(text);
                    var id = doc.RootElement.GetProperty("id").GetInt32();
                    var method = doc.RootElement.GetProperty("method").GetString()!;
                    var sessionId = doc.RootElement.TryGetProperty("sessionId", out var sidProp) ? sidProp.GetString() : null;
                    var paramsEl = doc.RootElement.TryGetProperty("params", out var p) ? p.Clone() : default;
                    ReceivedCommands.Enqueue(new RecordedCmd(method, paramsEl));

                    string reply;
                    if (string.Equals(method, "Target.getTargets", StringComparison.Ordinal))
                    {
                        reply = "{\"id\":" + id + ",\"result\":{\"targetInfos\":[{\"targetId\":\"mock-page-rl\",\"type\":\"page\",\"url\":\"chrome://newtab/\"}]}}";
                    }
                    else if (string.Equals(method, "Target.attachToTarget", StringComparison.Ordinal))
                    {
                        reply = "{\"id\":" + id + ",\"result\":{\"sessionId\":\"mock-rl-session\"}}";
                    }
                    else if ((method.StartsWith("Emulation.", StringComparison.Ordinal) || method.StartsWith("Network.", StringComparison.Ordinal)) &&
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
                    return Encoding.ASCII.GetString(bytes.ToArray(), 0, n - 4);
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
            if (len == 126) { var ext = new byte[2]; if (!await TryReadExactAsync(stream, ext)) return null; len = BinaryPrimitives.ReadUInt16BigEndian(ext); }
            else if (len == 127) { var ext = new byte[8]; if (!await TryReadExactAsync(stream, ext)) return null; len = (long)BinaryPrimitives.ReadUInt64BigEndian(ext); }
            var mask = new byte[4];
            if (masked && !await TryReadExactAsync(stream, mask)) return null;
            var payload = new byte[len];
            if (!await TryReadExactAsync(stream, payload)) return null;
            if (masked) for (var i = 0; i < payload.Length; i++) payload[i] ^= mask[i % 4];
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
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _cts.Cancel();
            _listener.Stop();
            try { await _loop; } catch { }
            _cts.Dispose();
        }
    }
}
