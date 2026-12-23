using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Launching;
using ManagerProfile.Infrastructure.Proxies;
using ManagerProfile.Platform.Browsers;
using ManagerProfile.Platform.Processes;

namespace ManagerProfile.Infra.Tests;

public sealed class ProcessManagerTests
{
    [Fact]
    public async Task PosixProcessGroup_MeasuresAliveAndMemory_AndKillsParentAndGrandchildrenUnder3Seconds()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var tempDir = CreateTempDir();
        var pidFile = Path.Combine(tempDir, "pids.txt");
        var recordedPids = new List<int>();
        var profileId = Guid.NewGuid();

        await using var manager = new PosixProcessGroupManager();
        try
        {
            var script =
                $"echo $$ > '{pidFile}'; " +
                $"(sleep 30 & echo $! >> '{pidFile}'; sleep 30 & echo $! >> '{pidFile}'; wait)";

            var handle = manager.Start(profileId, "/bin/sh", ["-c", script]);

            recordedPids = await WaitForPidCountAsync(pidFile, expectedCount: 3, TimeSpan.FromSeconds(3));
            var snapshot = await WaitForProcessTreeAsync(manager, profileId, expectedMinCount: 3, TimeSpan.FromSeconds(3));

            Assert.True(handle.ProcessId > 0);
            Assert.NotNull(snapshot);
            Assert.True(snapshot.IsAlive);
            Assert.True(snapshot.MemoryBytes > 0, $"Expected MemoryBytes > 0, got {snapshot.MemoryBytes}.");
            Assert.True(snapshot.ProcessCount >= 3, $"Expected >= 3 processes in group, got {snapshot.ProcessCount}.");
            Assert.Equal(snapshot.ProcessId, snapshot.ProcessGroupId);
            Assert.True(manager.IsRunning(profileId));

            var sw = Stopwatch.StartNew();
            var stopped = await manager.StopAsync(profileId);
            sw.Stop();

            Assert.True(stopped);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Expected kill < 3s, took {sw.Elapsed.TotalMilliseconds:F0} ms.");
            Assert.False(manager.IsRunning(profileId));
            Assert.Empty(manager.ActiveProcesses);

            await AssertAllPidsGoneAsync(recordedPids, TimeSpan.FromSeconds(2));
        }
        finally
        {
            ForceKillBestEffort(recordedPids);
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public async Task PosixProcessGroup_DisposeAsync_KillsMultipleProfilesAndCleansAllOrphans()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var tempDir = CreateTempDir();
        var pidFile1 = Path.Combine(tempDir, "p1.pids");
        var pidFile2 = Path.Combine(tempDir, "p2.pids");
        var allPids = new List<int>();
        var manager = new PosixProcessGroupManager();

        try
        {
            manager.Start(Guid.NewGuid(), "/bin/sh", ["-c", $"echo $$ > '{pidFile1}'; sleep 30 & echo $! >> '{pidFile1}'; sleep 30 & echo $! >> '{pidFile1}'; wait"]);
            manager.Start(Guid.NewGuid(), "/bin/sh", ["-c", $"echo $$ > '{pidFile2}'; sleep 30 & echo $! >> '{pidFile2}'; sleep 30 & echo $! >> '{pidFile2}'; wait"]);

            allPids.AddRange(await WaitForPidCountAsync(pidFile1, 3, TimeSpan.FromSeconds(3)));
            allPids.AddRange(await WaitForPidCountAsync(pidFile2, 3, TimeSpan.FromSeconds(3)));
            Assert.Equal(2, manager.ActiveProcesses.Count);

            var sw = Stopwatch.StartNew();
            await manager.DisposeAsync();
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Expected DisposeAsync < 3s, took {sw.Elapsed.TotalMilliseconds:F0} ms.");
            Assert.Empty(manager.ActiveProcesses);
            await AssertAllPidsGoneAsync(allPids, TimeSpan.FromSeconds(2));

            Assert.Throws<ObjectDisposedException>(() => manager.Start(Guid.NewGuid(), "/bin/sh", ["-c", "exit 0"]));
        }
        finally
        {
            ForceKillBestEffort(allPids);
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public async Task PosixProcessGroup_StubbornProcessIgnoringSigTerm_EscalatesToSigKillUnder3Seconds()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var tempDir = CreateTempDir();
        var pidFile = Path.Combine(tempDir, "stubborn.pids");
        var readyFile = Path.Combine(tempDir, "ready.flag");
        var recordedPids = new List<int>();
        var profileId = Guid.NewGuid();

        await using var manager = new PosixProcessGroupManager();
        try
        {
            var script =
                $"trap '' TERM; echo $$ > '{pidFile}'; sleep 30 & echo $! >> '{pidFile}'; " +
                $"touch '{readyFile}'; wait";
            manager.Start(profileId, "/bin/sh", ["-c", script]);

            await WaitForFileAsync(readyFile, TimeSpan.FromSeconds(3));
            recordedPids = await WaitForPidCountAsync(pidFile, 2, TimeSpan.FromSeconds(3));

            var sw = Stopwatch.StartNew();
            var stopped = await manager.StopAsync(profileId);
            sw.Stop();

            Assert.True(stopped);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Expected SIGKILL escalation < 3s, took {sw.Elapsed.TotalMilliseconds:F0} ms.");
            await AssertAllPidsGoneAsync(recordedPids, TimeSpan.FromSeconds(2));
        }
        finally
        {
            ForceKillBestEffort(recordedPids);
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public async Task PosixProcessGroup_SpontaneousExit_RaisesEventAndReapsOrphanGrandchild()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var tempDir = CreateTempDir();
        var childPidFile = Path.Combine(tempDir, "orphan.pid");
        var recordedPids = new List<int>();
        var profileId = Guid.NewGuid();
        var exitTcs = new TaskCompletionSource<ManagedProcessExitedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var manager = new PosixProcessGroupManager();
        manager.ProcessExited += (_, e) =>
        {
            if (e.ProfileId == profileId)
            {
                exitTcs.TrySetResult(e);
            }
        };

        try
        {
            var script = $"sleep 30 & echo $! > '{childPidFile}'; sleep 0.25; exit 7";
            manager.Start(profileId, "/bin/sh", ["-c", script]);

            recordedPids = await WaitForPidCountAsync(childPidFile, 1, TimeSpan.FromSeconds(3));

            var args = await exitTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(profileId, args.ProfileId);
            Assert.False(args.WasRequestedStop);
            Assert.Equal(7, args.ExitCode);
            Assert.False(manager.IsRunning(profileId));
            Assert.Empty(manager.ActiveProcesses);

            await AssertAllPidsGoneAsync(recordedPids, TimeSpan.FromSeconds(2));
        }
        finally
        {
            ForceKillBestEffort(recordedPids);
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public async Task ChromiumLauncher_WithRealProcessManager_SpontaneousExitCleansProxyPortAndUpdatesSqlite()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var tempDir = CreateTempDir();
        var stopFlag = Path.Combine(tempDir, "exit.flag");
        var db = new SqliteTestDatabase();
        await db.InitializeAsync();

        await using var bridge = new LocalProxyBridge();
        var portAllocator = new DebugPortAllocator();
        await using var processManager = new PosixProcessGroupManager();
        var probe = new FakeShellProbe("/bin/sh");
        using var mockCdpHolder = new MockCdpHolder();

        var argBuilder = new SpyArgumentBuilder(
            new ChromiumArgumentBuilder(),
            stopFlag,
            mockCdpHolder);

        await using var launcher = new ChromiumLauncher(
            proxyBridge: bridge,
            argumentBuilder: argBuilder,
            portAllocator: portAllocator,
            fileSystemProbe: probe,
            options: new ChromiumLauncherOptions { CdpReadyTimeout = TimeSpan.FromSeconds(5), CdpCommandTimeout = TimeSpan.FromSeconds(5) },
            processManager: processManager,
            profileRepository: db.Profiles);

        var stoppedTcs = new TaskCompletionSource<BrowserSessionStoppedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        launcher.SessionStopped += (_, e) => stoppedTcs.TrySetResult(e);

        try
        {
            var profile = await db.Profiles.CreateAsync(new Profile
            {
                Name = "Real Exit Test",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = Path.Combine(tempDir, "udd"),
                Status = ProfileStatus.Stopped,
            });

            var core = await db.BrowserCores.CreateAsync(new BrowserCore
            {
                Name = "Mock Shell Browser",
                EngineType = BrowserEngineType.Chrome,
                Version = "131.0.0",
                ExecutablePath = "/bin/sh",
                IsSystemBrowser = true,
            });

            var proxy = await db.Proxies.CreateAsync(new ProxyServer
            {
                ProxyType = ProxyType.Http,
                Host = "127.0.0.1",
                Port = 8888,
                Timezone = "UTC",
                Locale = "en-US",
            });

            var session = await launcher.LaunchAsync(new BrowserLaunchRequest
            {
                Profile = profile,
                BrowserCore = core,
                Proxy = proxy,
            });

            Assert.True(session.IsRunning);
            Assert.Equal(1, bridge.ActiveSessionCount);
            Assert.Equal(1, portAllocator.AllocatedCount);
            Assert.Single(launcher.ActiveSessions);

            var snapshot = launcher.GetProcessSnapshot(profile.Id);
            Assert.NotNull(snapshot);
            Assert.True(snapshot.IsAlive);
            Assert.True(snapshot.MemoryBytes > 0);

            var runningProfile = await db.Profiles.GetByIdAsync(profile.Id);
            Assert.NotNull(runningProfile);
            Assert.Equal(ProfileStatus.Running, runningProfile.Status);
            Assert.NotNull(runningProfile.LastStartedAt);

            // Simulate user closing the browser window spontaneously.
            await File.WriteAllTextAsync(stopFlag, "stop");

            var stoppedEvent = await stoppedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(profile.Id, stoppedEvent.ProfileId);
            Assert.False(stoppedEvent.WasRequestedStop);
            Assert.Equal(0, stoppedEvent.ExitCode);

            Assert.False(session.IsRunning);
            Assert.Equal(0, bridge.ActiveSessionCount);
            Assert.Equal(0, portAllocator.AllocatedCount);
            Assert.Empty(launcher.ActiveSessions);
            Assert.False(processManager.IsRunning(profile.Id));

            var stoppedProfile = await db.Profiles.GetByIdAsync(profile.Id);
            Assert.NotNull(stoppedProfile);
            Assert.Equal(ProfileStatus.Stopped, stoppedProfile.Status);
            Assert.NotNull(stoppedProfile.LastStoppedAt);
        }
        finally
        {
            await File.WriteAllTextAsync(stopFlag, "stop");
            await db.DisposeAsync();
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public void LinuxProcMemoryReader_ParsesStatWithSpacesAndParens_AndIgnoresZombies()
    {
        var tempProc = CreateTempDir();
        try
        {
            // Root process with spaces and nested parens in comm.
            WriteFakeProc(tempProc, 100, "100 (my (weird) proc) S 1 100 100 0 -1", statusText: "Name:\tmy\nVmRSS:\t    2048 kB\n");
            // Live child falling back to statm (50 resident pages).
            WriteFakeProc(tempProc, 101, "101 (child) R 100 100 100 0 -1", statusText: null, statmText: "120 50 10 0 0 0 0");
            // Zombie child in same group must be excluded.
            WriteFakeProc(tempProc, 102, "102 (defunct) Z 100 100 100 0 -1", statusText: "VmRSS:\t    9999 kB\n");
            // Unrelated process in another group must be excluded.
            WriteFakeProc(tempProc, 200, "200 (other) S 1 200 200 0 -1", statusText: "VmRSS:\t    5000 kB\n");

            var measurement = LinuxProcMemoryReader.MeasureProcessTree(rootPid: 100, targetPgid: 100, parentPgid: 999, procRoot: tempProc);

            var expectedBytes = 2048L * 1024L + 50L * Environment.SystemPageSize;
            Assert.Equal(2, measurement.ProcessCount);
            Assert.Equal(expectedBytes, measurement.MemoryBytes);
            Assert.Contains(100, measurement.Pids);
            Assert.Contains(101, measurement.Pids);
            Assert.DoesNotContain(102, measurement.Pids);
            Assert.DoesNotContain(200, measurement.Pids);
            Assert.False(LinuxProcMemoryReader.IsProcessLiveNonZombie(102, tempProc));
            Assert.True(LinuxProcMemoryReader.IsProcessLiveNonZombie(100, tempProc));
        }
        finally
        {
            DeleteTempDir(tempProc);
        }
    }

    [Fact]
    public void LinuxProcMemoryReader_PrefersSmapsRollupPss_ThenRssAnon_ThenVmRss_ThenStatm()
    {
        var tempProc = CreateTempDir();
        try
        {
            // PID 100: has smaps_rollup Pss (1024 kB) AND inflated VmRSS (4096 kB) -> must use Pss!
            WriteFakeProc(
                tempProc, 100,
                "100 (chrome) S 1 100 100 0 -1",
                statusText: "Name:\tchrome\nRssAnon:\t    1500 kB\nVmRSS:\t    4096 kB\n",
                smapsRollupText: "55c42e800000-7fffa1200000 ---p 00000000 00:00 0 [rollup]\nRss:                4096 kB\nPss:                1024 kB\nShared_Clean:       3000 kB\n");

            // PID 101: no smaps_rollup, has RssAnon (512 kB) + VmRSS (3000 kB) -> must use RssAnon!
            WriteFakeProc(
                tempProc, 101,
                "101 (renderer) S 100 100 100 0 -1",
                statusText: "Name:\trenderer\nRssAnon:\t     512 kB\nVmRSS:\t    3000 kB\n");

            // PID 102: no smaps_rollup, no RssAnon, only VmRSS (256 kB) -> fallback VmRSS!
            WriteFakeProc(
                tempProc, 102,
                "102 (zygote) S 100 100 100 0 -1",
                statusText: "Name:\tzygote\nVmRSS:\t     256 kB\n");

            var measurement = LinuxProcMemoryReader.MeasureProcessTree(rootPid: 100, targetPgid: 100, parentPgid: 999, procRoot: tempProc);
            Assert.Equal(3, measurement.ProcessCount);
            Assert.Equal((1024L + 512L + 256L) * 1024L, measurement.MemoryBytes);
        }
        finally
        {
            DeleteTempDir(tempProc);
        }
    }

    [Fact]
    public void MacOsProcessMemoryReader_ParsePsOutput_HandlesGroupAndExcludesZombies()
    {
        const string psOutput = """
              100     1   100 S      2048
              101   100   100 R      1024
              102   100   100 Z      9999
              200     1   200 S      5000
            """;

        var measurement = MacOsProcessMemoryReader.ParsePsOutput(psOutput, rootPid: 100, targetPgid: 100, parentPgid: 999);
        Assert.Equal(2, measurement.ProcessCount);
        Assert.Equal((2048L + 1024L) * 1024L, measurement.MemoryBytes);
        Assert.Contains(100, measurement.Pids);
        Assert.Contains(101, measurement.Pids);
        Assert.DoesNotContain(102, measurement.Pids);
        Assert.DoesNotContain(200, measurement.Pids);
    }

    private static void WriteFakeProc(string procRoot, int pid, string statLine, string? statusText, string? statmText = null, string? smapsRollupText = null)
    {
        var dir = Path.Combine(procRoot, pid.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "stat"), statLine);
        if (statusText is not null)
        {
            File.WriteAllText(Path.Combine(dir, "status"), statusText);
        }

        if (statmText is not null)
        {
            File.WriteAllText(Path.Combine(dir, "statm"), statmText);
        }

        if (smapsRollupText is not null)
        {
            File.WriteAllText(Path.Combine(dir, "smaps_rollup"), smapsRollupText);
        }
    }

    private static async Task WaitForFileAsync(string path, TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if (File.Exists(path))
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"File '{path}' did not appear within {timeout}.");
    }

    private static async Task<List<int>> WaitForPidCountAsync(string pidFile, int expectedCount, TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if (File.Exists(pidFile))
            {
                var pids = File.ReadAllLines(pidFile)
                    .Select(line => int.TryParse(line.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : -1)
                    .Where(p => p > 0)
                    .Distinct()
                    .ToList();
                if (pids.Count >= expectedCount)
                {
                    return pids;
                }
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"Timed out waiting for {expectedCount} PIDs in '{pidFile}'.");
    }

    private static async Task<ManagedProcessSnapshot> WaitForProcessTreeAsync(
        IProcessManager manager,
        Guid profileId,
        int expectedMinCount,
        TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            var snap = manager.GetSnapshot(profileId);
            if (snap is not null && snap.ProcessCount >= expectedMinCount && snap.MemoryBytes > 0)
            {
                return snap;
            }

            await Task.Delay(25);
        }

        var last = manager.GetSnapshot(profileId);
        throw new TimeoutException(
            $"Timed out waiting for >= {expectedMinCount} live processes. Last snapshot: count={last?.ProcessCount}, mem={last?.MemoryBytes}.");
    }

    private static async Task AssertAllPidsGoneAsync(IReadOnlyList<int> pids, TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (true)
        {
            var survivors = pids.Where(pid => LinuxProcMemoryReader.IsProcessLiveNonZombie(pid)).ToArray();
            if (survivors.Length == 0)
            {
                return;
            }

            if (Environment.TickCount64 >= deadline)
            {
                Assert.Fail($"Orphan processes still alive after stop: {string.Join(", ", survivors)}");
            }

            await Task.Delay(25);
        }
    }

    private static void ForceKillBestEffort(IEnumerable<int> pids)
    {
        foreach (var pid in pids)
        {
            if (pid > 1 && pid != Environment.ProcessId)
            {
                PosixProcessNative.TrySignalProcess(pid, PosixProcessNative.SigKill);
            }
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ManagerProfileProcTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class FakeShellProbe(string shellPath) : IFileSystemProbe
    {
        public bool FileExists(string path) => string.Equals(path, shellPath, StringComparison.Ordinal);
        public bool DirectoryExists(string path) => false;
        public bool IsExecutable(string path) => FileExists(path);
        public void EnsureExecutable(string path) { }
        public void ApplyUnixPermissions(string path, int mode) { }
        public string? GetEnvironmentVariable(string name) => null;
        public string? GetHomeDirectory() => null;
        public IReadOnlyList<string> GetPathDirectories() => [];
    }

    private sealed class MockCdpHolder : IDisposable
    {
        public MinimalMockCdpServer? Server { get; set; }

        public void Dispose() => Server?.Dispose();
    }

    private sealed class SpyArgumentBuilder(
        IChromiumArgumentBuilder inner,
        string stopFlagPath,
        MockCdpHolder holder) : IChromiumArgumentBuilder
    {
        public IReadOnlyList<string> Build(ChromiumArgumentContext context)
        {
            _ = inner.Build(context);
            holder.Server?.Dispose();
            holder.Server = MinimalMockCdpServer.Start(context.RemoteDebuggingPort);
            return ["-c", $"while [ ! -f '{stopFlagPath}' ]; do sleep 0.05; done; exit 0"];
        }
    }

    private sealed class MinimalMockCdpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly int _port;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        private MinimalMockCdpServer(int port)
        {
            _port = port;
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            _loop = Task.Run(AcceptLoopAsync);
        }

        public static MinimalMockCdpServer Start(int port) => new(port);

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
                    var body = "{\"Browser\":\"Chrome/131.0.0.0\",\"Protocol-Version\":\"1.3\",\"webSocketDebuggerUrl\":\"ws://127.0.0.1:" + _port + "/devtools/browser/mock-proc\"}";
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
                    if (text is null) break;
                    using var doc = System.Text.Json.JsonDocument.Parse(text);
                    var id = doc.RootElement.GetProperty("id").GetInt32();
                    var method = doc.RootElement.GetProperty("method").GetString();
                    var sessionId = doc.RootElement.TryGetProperty("sessionId", out var sidProp) ? sidProp.GetString() : null;
                    string reply;
                    if (method == "Target.getTargets")
                    {
                        reply = "{\"id\":" + id + ",\"result\":{\"targetInfos\":[{\"targetId\":\"mock-page-proc\",\"type\":\"page\",\"url\":\"chrome://newtab/\"}]}}";
                    }
                    else if (method == "Target.attachToTarget")
                    {
                        reply = "{\"id\":" + id + ",\"result\":{\"sessionId\":\"mock-proc-session\"}}";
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

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _loop.Wait(TimeSpan.FromSeconds(1)); } catch { }
            _cts.Dispose();
        }
    }
}
