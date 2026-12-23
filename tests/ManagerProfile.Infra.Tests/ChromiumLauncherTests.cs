using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Launching;
using ManagerProfile.Infrastructure.Proxies;
using ManagerProfile.Platform.Browsers;

namespace ManagerProfile.Infra.Tests;

public sealed class ChromiumLauncherTests
{
    private readonly FingerprintGenerator _fingerprintGenerator = new();

    [Fact]
    public async Task LaunchAsync_SystemBrowserWithProxy_PollsCdp_AppliesOverrides_AndCleansUpOnStop()
    {
        await using var bridge = new LocalProxyBridge();
        var portAllocator = new DebugPortAllocator();
        var probe = new FakeFileProbe(["/usr/bin/google-chrome"]);
        MockCdpServer? cdpServer = null;
        IReadOnlyList<string> capturedArgs = [];
        FakeProcessHandle? processHandle = null;

        var starter = new FakeProcessStarter((_, args) =>
        {
            capturedArgs = args;
            var debugPort = ExtractPortArg(args, "--remote-debugging-port=");
            cdpServer = MockCdpServer.Start(debugPort);
            processHandle = new FakeProcessHandle(4242, () => cdpServer.DisposeAsync().AsTask());
            return processHandle;
        });

        await using var launcher = new ChromiumLauncher(
            proxyBridge: bridge,
            portAllocator: portAllocator,
            processStarter: starter,
            fileSystemProbe: probe,
            options: new ChromiumLauncherOptions { CdpReadyTimeout = TimeSpan.FromSeconds(5), CdpCommandTimeout = TimeSpan.FromSeconds(5) });

        var fp = _fingerprintGenerator.Generate(new FingerprintGenerationOptions(
            "cdp-sys-seed", FingerprintOs.Windows, BrowserEngineType.Chrome, Timezone: "UTC", Locale: "en-US"));

        var profile = new Profile
        {
            Name = "Chrome CDP Test",
            BrowserEngine = BrowserEngineType.Chrome,
            UserDataDir = "/tmp/p-cdp-1",
            FingerprintSeed = fp.Seed,
            FingerprintJson = fp.ToJson(),
        };

        var core = new BrowserCore
        {
            Name = "Chrome",
            EngineType = BrowserEngineType.Chrome,
            Version = "131.0.0",
            ExecutablePath = "/usr/bin/google-chrome",
            IsSystemBrowser = true,
        };

        var proxy = new ProxyServer
        {
            ProxyType = ProxyType.Http,
            Host = "127.0.0.1",
            Port = 8888,
            Username = "u",
            Password = "p",
            Timezone = "Asia/Ho_Chi_Minh",
            Locale = "vi-VN",
        };

        var session = await launcher.LaunchAsync(new BrowserLaunchRequest
        {
            Profile = profile,
            BrowserCore = core,
            Proxy = proxy,
            ExtensionPaths = ["/ext/uBlock"],
            GeolocationOverride = new GeolocationOverride(10.7769, 106.7009, 50),
        });

        try
        {
            Assert.Equal(profile.Id, session.ProfileId);
            Assert.Equal(4242, session.ProcessId);
            Assert.NotNull(session.LocalProxyPort);
            Assert.Contains($"--proxy-server=http://127.0.0.1:{session.LocalProxyPort}", capturedArgs);
            Assert.DoesNotContain(capturedArgs, a => a.StartsWith("--fingerprint", StringComparison.Ordinal));
            Assert.StartsWith($"ws://127.0.0.1:{session.RemoteDebuggingPort}/devtools/browser/", session.WebSocketDebuggerUrl);
            Assert.Equal(1, bridge.ActiveSessionCount);
            Assert.Equal(1, portAllocator.AllocatedCount);
            Assert.NotNull(cdpServer);

            var methods = cdpServer.ReceivedCommands.Select(c => c.Method).ToArray();
            Assert.Contains("Emulation.setTimezoneOverride", methods);
            Assert.Contains("Emulation.setLocaleOverride", methods);
            Assert.Contains("Emulation.setGeolocationOverride", methods);
            Assert.Contains("Emulation.setUserAgentOverride", methods);

            var tzCmd = cdpServer.ReceivedCommands.Single(c => c.Method == "Emulation.setTimezoneOverride");
            Assert.Equal("Asia/Ho_Chi_Minh", tzCmd.ParamsJson.GetProperty("timezoneId").GetString());
            Assert.Equal("mock-page-session-1", tzCmd.SessionId);

            var localeCmd = cdpServer.ReceivedCommands.Single(c => c.Method == "Emulation.setLocaleOverride");
            Assert.Equal("vi-VN", localeCmd.ParamsJson.GetProperty("locale").GetString());

            var uaCmd = cdpServer.ReceivedCommands.Single(c => c.Method == "Emulation.setUserAgentOverride");
            Assert.Equal(fp.UserAgent, uaCmd.ParamsJson.GetProperty("userAgent").GetString());
            Assert.True(uaCmd.ParamsJson.TryGetProperty("userAgentMetadata", out _));

            // Duplicate launch rejected while active.
            await Assert.ThrowsAsync<InvalidOperationException>(() => launcher.LaunchAsync(new BrowserLaunchRequest
            {
                Profile = profile,
                BrowserCore = core,
            }));
        }
        finally
        {
            Assert.True(await launcher.StopAsync(profile.Id));
        }

        Assert.False(session.IsRunning);
        Assert.True(processHandle!.Stopped);
        Assert.Equal(0, bridge.ActiveSessionCount);
        Assert.Equal(0, portAllocator.AllocatedCount);
        Assert.Empty(launcher.ActiveSessions);
    }

    [Fact]
    public async Task LaunchAsync_PortableChromium_EnsuresExecutable_PassesCppFlags_AndSkipsRedundantUaOverride()
    {
        await using var bridge = new LocalProxyBridge();
        var portAllocator = new DebugPortAllocator();
        var probe = new FakeFileProbe(["/cores/fp/chrome"]);
        MockCdpServer? cdpServer = null;
        IReadOnlyList<string> capturedArgs = [];

        var starter = new FakeProcessStarter((_, args) =>
        {
            capturedArgs = args;
            var debugPort = ExtractPortArg(args, "--remote-debugging-port=");
            cdpServer = MockCdpServer.Start(debugPort);
            return new FakeProcessHandle(7777, () => cdpServer.DisposeAsync().AsTask());
        });

        await using var launcher = new ChromiumLauncher(
            proxyBridge: bridge,
            portAllocator: portAllocator,
            processStarter: starter,
            fileSystemProbe: probe);

        var fp = _fingerprintGenerator.Generate(new FingerprintGenerationOptions(
            "portable-launch-1", FingerprintOs.Linux, BrowserEngineType.PortableChromium, Timezone: "Europe/Berlin", Locale: "de-DE"));

        var session = await launcher.LaunchAsync(new BrowserLaunchRequest
        {
            Profile = new Profile
            {
                Name = "Portable Launch",
                BrowserEngine = BrowserEngineType.PortableChromium,
                UserDataDir = "/tmp/p-portable-1",
                FingerprintSeed = fp.Seed,
                FingerprintJson = fp.ToJson(),
            },
            BrowserCore = new BrowserCore
            {
                Name = "Fingerprint Chromium",
                EngineType = BrowserEngineType.PortableChromium,
                Version = "131.0.0",
                ExecutablePath = "/cores/fp/chrome",
            },
        });

        try
        {
            var expectedSeed = ChromiumArgumentBuilder.ToPositiveFingerprintSeed("portable-launch-1");
            Assert.Contains("/cores/fp/chrome", probe.EnsureExecutableCalledPaths);
            Assert.Contains("--disable-blink-features=AutomationControlled", capturedArgs);
            Assert.Contains($"--fingerprint={expectedSeed}", capturedArgs);
            Assert.Contains("--fingerprint-brand=Chrome", capturedArgs);
            Assert.Contains("--fingerprint-brand-version=131.0.0", capturedArgs);
            Assert.Contains("--timezone=Europe/Berlin", capturedArgs);
            Assert.DoesNotContain(capturedArgs, a => a.StartsWith("--user-agent=", StringComparison.Ordinal));
            Assert.Null(session.LocalProxyPort);

            var methods = cdpServer!.ReceivedCommands.Select(c => c.Method).ToArray();
            Assert.Contains("Emulation.setTimezoneOverride", methods);
            Assert.Contains("Emulation.setLocaleOverride", methods);
            Assert.DoesNotContain("Emulation.setUserAgentOverride", methods);
        }
        finally
        {
            await session.StopAsync();
        }
    }

    [Fact]
    public async Task LaunchAsync_WhenCdpTimesOut_CleansUpProcessProxyAndDebugPort()
    {
        await using var bridge = new LocalProxyBridge();
        var portAllocator = new DebugPortAllocator();
        var probe = new FakeFileProbe(["/usr/bin/google-chrome"]);
        FakeProcessHandle? handle = null;

        var starter = new FakeProcessStarter((_, _) =>
        {
            handle = new FakeProcessHandle(9999);
            return handle;
        });

        await using var launcher = new ChromiumLauncher(
            proxyBridge: bridge,
            portAllocator: portAllocator,
            processStarter: starter,
            fileSystemProbe: probe,
            options: new ChromiumLauncherOptions { CdpReadyTimeout = TimeSpan.FromMilliseconds(350) });

        await Assert.ThrowsAsync<TimeoutException>(() => launcher.LaunchAsync(new BrowserLaunchRequest
        {
            Profile = new Profile { Name = "Timeout Profile", UserDataDir = "/tmp/t1" },
            BrowserCore = new BrowserCore { Name = "Chrome", EngineType = BrowserEngineType.Chrome, Version = "131", ExecutablePath = "/usr/bin/google-chrome" },
            Proxy = new ProxyServer { ProxyType = ProxyType.Http, Host = "127.0.0.1", Port = 8888 },
        }));

        Assert.True(handle!.Stopped);
        Assert.Equal(0, bridge.ActiveSessionCount);
        Assert.Equal(0, portAllocator.AllocatedCount);
        Assert.Empty(launcher.ActiveSessions);
    }

    [Fact]
    public async Task LaunchAsync_WhenCdpReturnsError_ThrowsAndCleansUpEverything()
    {
        await using var bridge = new LocalProxyBridge();
        var portAllocator = new DebugPortAllocator();
        var probe = new FakeFileProbe(["/usr/bin/google-chrome"]);
        MockCdpServer? cdpServer = null;
        FakeProcessHandle? handle = null;

        var starter = new FakeProcessStarter((_, args) =>
        {
            var debugPort = ExtractPortArg(args, "--remote-debugging-port=");
            cdpServer = MockCdpServer.Start(debugPort, failMethod: "Emulation.setTimezoneOverride");
            handle = new FakeProcessHandle(5555, () => cdpServer.DisposeAsync().AsTask());
            return handle;
        });

        await using var launcher = new ChromiumLauncher(
            proxyBridge: bridge,
            portAllocator: portAllocator,
            processStarter: starter,
            fileSystemProbe: probe);

        await Assert.ThrowsAsync<InvalidOperationException>(() => launcher.LaunchAsync(new BrowserLaunchRequest
        {
            Profile = new Profile { Name = "Error Profile", UserDataDir = "/tmp/e1" },
            BrowserCore = new BrowserCore { Name = "Chrome", EngineType = BrowserEngineType.Chrome, Version = "131", ExecutablePath = "/usr/bin/google-chrome" },
            Proxy = new ProxyServer { ProxyType = ProxyType.Http, Host = "127.0.0.1", Port = 8888, Timezone = "Invalid/Zone" },
        }));

        Assert.True(handle!.Stopped);
        Assert.Equal(0, bridge.ActiveSessionCount);
        Assert.Equal(0, portAllocator.AllocatedCount);
        Assert.Empty(launcher.ActiveSessions);
    }

    [Fact]
    public async Task LaunchAsync_WhenProcessExitsEarly_AbortsImmediatelyWithExitCodeStderrHintAndCleanup()
    {
        await using var bridge = new LocalProxyBridge();
        var portAllocator = new DebugPortAllocator();
        var probe = new FakeFileProbe(["/cores/chrome"]);

        var starter = new FakeProcessStarter((_, _) => new FakeProcessHandle(
            pid: 7070,
            exitedImmediately: true,
            exitCode: 127,
            stderrTail: "/cores/chrome: error while loading shared libraries: libnss3.so: cannot open shared object file"));

        await using var launcher = new ChromiumLauncher(
            proxyBridge: bridge,
            portAllocator: portAllocator,
            processStarter: starter,
            fileSystemProbe: probe,
            options: new ChromiumLauncherOptions { CdpReadyTimeout = TimeSpan.FromSeconds(15) });

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => launcher.LaunchAsync(new BrowserLaunchRequest
        {
            Profile = new Profile { Name = "Crash Profile", UserDataDir = "/tmp/c1" },
            BrowserCore = new BrowserCore { Name = "Chrome", EngineType = BrowserEngineType.Chrome, Version = "159", ExecutablePath = "/cores/chrome" },
            Proxy = new ProxyServer { ProxyType = ProxyType.Http, Host = "127.0.0.1", Port = 8888 },
        }));
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Expected fast abort, took {sw.Elapsed}.");
        Assert.Contains("127", ex.Message);
        Assert.Contains("libnss3.so", ex.Message);
        Assert.Contains("thiếu thư viện runtime", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, bridge.ActiveSessionCount);
        Assert.Equal(0, portAllocator.AllocatedCount);
        Assert.Empty(launcher.ActiveSessions);
    }

    [Fact]
    public async Task LaunchAsync_RealPosixProcessExitingEarly_CapturesStderrTailAndFailsFast()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var scriptPath = Path.Combine(Path.GetTempPath(), $"mp-early-exit-{Guid.NewGuid():N}.sh");
        await File.WriteAllTextAsync(scriptPath, "#!/bin/sh\necho \"No usable sandbox!\" >&2\nexit 133\n");
        File.SetUnixFileMode(scriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        try
        {
            await using var bridge = new LocalProxyBridge();
            var portAllocator = new DebugPortAllocator();
            await using var launcher = new ChromiumLauncher(
                proxyBridge: bridge,
                portAllocator: portAllocator,
                options: new ChromiumLauncherOptions { CdpReadyTimeout = TimeSpan.FromSeconds(15) });

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => launcher.LaunchAsync(new BrowserLaunchRequest
            {
                Profile = new Profile { Name = "Real Exit", UserDataDir = "/tmp/re1" },
                BrowserCore = new BrowserCore { Name = "Chrome", EngineType = BrowserEngineType.Chrome, Version = "159", ExecutablePath = scriptPath },
            }));
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), $"Expected fast abort, took {sw.Elapsed}.");
            Assert.Contains("133", ex.Message);
            Assert.Contains("No usable sandbox", ex.Message);
            Assert.Contains("MP_DISABLE_CHROMIUM_SANDBOX=1", ex.Message);
            Assert.Equal(0, portAllocator.AllocatedCount);
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { }
        }
    }

    [Fact]
    public async Task LaunchAsync_IsolatesCocCocAndChromeProfiles_AndRejectsMismatchedCoreEngine()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"mp-iso-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var dbPath = Path.Combine(tempRoot, "iso.db");
            var profilesRoot = Path.Combine(tempRoot, "profiles");
            var connFactory = new ManagerProfile.Infrastructure.Data.SqliteConnectionFactory(
                new ManagerProfile.Infrastructure.Data.SqliteOptions(dbPath));
            await new ManagerProfile.Infrastructure.Data.Migrations.DatabaseMigrator(connFactory).InitializeAsync();

            var profiles = new ManagerProfile.Infrastructure.Data.Repositories.SqliteProfileRepository(connFactory);
            var extensions = new ManagerProfile.Infrastructure.Data.Repositories.SqliteExtensionRepository(connFactory);
            var storage = new ManagerProfile.Infrastructure.Storage.ProfileStorageService(
                new ManagerProfile.Infrastructure.Storage.ProfileStorageOptions(profilesRoot), profiles, extensions);

            var id1 = Guid.NewGuid();
            var id2 = Guid.NewGuid();
            var p1 = await profiles.CreateAsync(new Profile
            {
                Id = id1,
                Name = "CocCoc One",
                BrowserEngine = BrowserEngineType.CocCoc,
                UserDataDir = await storage.CreateUserDataDirectoryAsync(id1, BrowserEngineType.CocCoc),
            });
            var p2 = await profiles.CreateAsync(new Profile
            {
                Id = id2,
                Name = "Chrome Two",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = await storage.CreateUserDataDirectoryAsync(id2, BrowserEngineType.Chrome),
            });

            // Structure must be <profiles_root>/<profile_id>/<engine_type>.
            Assert.Equal(Path.Combine(profilesRoot, id1.ToString("D"), "coccoc"), p1.UserDataDir);
            Assert.Equal(Path.Combine(profilesRoot, id2.ToString("D"), "chrome"), p2.UserDataDir);
            Assert.NotEqual(p1.UserDataDir, p2.UserDataDir);

            // Re-read from SQLite after creating Profile 2 -> Profile 1 engine & path must remain untouched.
            var reloaded1 = await profiles.GetByIdAsync(id1);
            Assert.Equal(BrowserEngineType.CocCoc, reloaded1!.BrowserEngine);
            Assert.Equal(p1.UserDataDir, reloaded1.UserDataDir);

            var recorded = new List<(string Exe, IReadOnlyList<string> Args)>();
            var servers = new List<MockCdpServer>();
            var probe = new FakeFileProbe(["/opt/coccoc/coccoc-browser", "/usr/bin/google-chrome"]);
            var starter = new FakeProcessStarter((exe, args) =>
            {
                recorded.Add((exe, args));
                var debugPort = ExtractPortArg(args, "--remote-debugging-port=");
                var srv = MockCdpServer.Start(debugPort);
                servers.Add(srv);
                return new FakeProcessHandle(5000 + recorded.Count, () => srv.DisposeAsync().AsTask());
            });
            var portAllocator = new DebugPortAllocator();

            await using var launcher = new ChromiumLauncher(
                new LocalProxyBridge(),
                cdpClientFactory: () => new CdpClient(),
                processStarter: starter,
                fileSystemProbe: probe,
                portAllocator: portAllocator,
                options: new ChromiumLauncherOptions { CdpReadyTimeout = TimeSpan.FromSeconds(5), CdpCommandTimeout = TimeSpan.FromSeconds(5) });

            var cocCocCore = new BrowserCore { Name = "CocCoc", EngineType = BrowserEngineType.CocCoc, Version = "156", ExecutablePath = "/opt/coccoc/coccoc-browser" };
            var chromeCore = new BrowserCore { Name = "Chrome", EngineType = BrowserEngineType.Chrome, Version = "159", ExecutablePath = "/usr/bin/google-chrome" };

            // Mismatched core MUST throw InvalidOperationException immediately.
            await Assert.ThrowsAsync<InvalidOperationException>(() => launcher.LaunchAsync(new BrowserLaunchRequest
            {
                Profile = p1,
                BrowserCore = chromeCore,
            }));

            await using var s1 = await launcher.LaunchAsync(new BrowserLaunchRequest { Profile = p1, BrowserCore = cocCocCore });
            await using var s2 = await launcher.LaunchAsync(new BrowserLaunchRequest { Profile = p2, BrowserCore = chromeCore });

            Assert.Equal("/opt/coccoc/coccoc-browser", recorded[0].Exe);
            Assert.Equal("/usr/bin/google-chrome", recorded[1].Exe);
            Assert.Contains($"--user-data-dir={p1.UserDataDir}", recorded[0].Args);
            Assert.Contains($"--user-data-dir={p2.UserDataDir}", recorded[1].Args);
            if (OperatingSystem.IsLinux())
            {
                Assert.Contains("--password-store=basic", recorded[0].Args);
                Assert.Contains("--password-store=basic", recorded[1].Args);
            }

            connFactory.ClearPools();
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task CdpClient_PurgeMemoryAsync_SendsPurgeCommand_FallsBackToCollectGarbage_AndHandlesClosedGracefully()
    {
        var portAllocator = new DebugPortAllocator();
        var port1 = portAllocator.Allocate();
        var port2 = portAllocator.Allocate();
        try
        {
            // 1. Primary path: Memory.forciblyPurgeJavaScriptMemory sent to page session.
            await using var server1 = MockCdpServer.Start(port1);
            await using var client1 = new CdpClient();
            var info1 = await client1.WaitForEndpointAsync(port1, TimeSpan.FromSeconds(5));
            await client1.ConnectAsync(info1.WebSocketDebuggerUrl);

            var purged1 = await client1.PurgeMemoryAsync();
            Assert.Equal(1, purged1);
            Assert.Contains(server1.ReceivedCommands, c => c.Method == "Memory.forciblyPurgeJavaScriptMemory" && !string.IsNullOrWhiteSpace(c.SessionId));

            // 2. Fallback path: when Memory.forciblyPurgeJavaScriptMemory fails, falls back to HeapProfiler.collectGarbage.
            await using var server2 = MockCdpServer.Start(port2, failMethod: "Memory.forciblyPurgeJavaScriptMemory");
            await using var client2 = new CdpClient();
            var info2 = await client2.WaitForEndpointAsync(port2, TimeSpan.FromSeconds(5));
            await client2.ConnectAsync(info2.WebSocketDebuggerUrl);

            var purged2 = await client2.PurgeMemoryAsync();
            Assert.Equal(1, purged2);
            Assert.Contains(server2.ReceivedCommands, c => c.Method == "HeapProfiler.collectGarbage" && !string.IsNullOrWhiteSpace(c.SessionId));

            // 3. Disconnected/closed client returns 0 without throwing.
            await client1.CloseAsync();
            Assert.Equal(0, await client1.PurgeMemoryAsync());
        }
        finally
        {
            portAllocator.Release(port1);
            portAllocator.Release(port2);
        }
    }

    [Fact]
    public async Task LaunchAsync_DirectProfileWithEmptyOrAutoTimezone_DoesNotSendTimezoneOrLocaleCdpOverrides()
    {
        await using var bridge = new LocalProxyBridge();
        var portAllocator = new DebugPortAllocator();
        var probe = new FakeFileProbe(["/cores/fp/chrome"]);
        MockCdpServer? cdpServer = null;
        IReadOnlyList<string> capturedArgs = [];

        var starter = new FakeProcessStarter((_, args) =>
        {
            capturedArgs = args;
            var debugPort = ExtractPortArg(args, "--remote-debugging-port=");
            cdpServer = MockCdpServer.Start(debugPort, browserVersion: "Chrome/148.0.7778.215");
            return new FakeProcessHandle(6060, () => cdpServer.DisposeAsync().AsTask());
        });

        await using var launcher = new ChromiumLauncher(
            proxyBridge: bridge,
            portAllocator: portAllocator,
            processStarter: starter,
            fileSystemProbe: probe,
            options: new ChromiumLauncherOptions { CdpReadyTimeout = TimeSpan.FromSeconds(5), CdpCommandTimeout = TimeSpan.FromSeconds(5) });

        var fp = _fingerprintGenerator.Generate(new FingerprintGenerationOptions(
            "direct-portable-seed", FingerprintOs.Linux, BrowserEngineType.PortableChromium));

        Assert.Equal(string.Empty, fp.Timezone);
        Assert.Equal(string.Empty, fp.Locale);

        await using var session = await launcher.LaunchAsync(new BrowserLaunchRequest
        {
            Profile = new Profile
            {
                Name = "Direct Auto",
                BrowserEngine = BrowserEngineType.PortableChromium,
                UserDataDir = "/tmp/p-direct-auto",
                FingerprintSeed = fp.Seed,
                FingerprintJson = fp.ToJson(),
            },
            BrowserCore = new BrowserCore
            {
                Name = "Portable Chromium",
                EngineType = BrowserEngineType.PortableChromium,
                Version = "148.0.7778.215",
                ExecutablePath = "/cores/fp/chrome",
            },
        });

        Assert.DoesNotContain(capturedArgs, a => a.StartsWith("--timezone=", StringComparison.Ordinal));
        Assert.DoesNotContain(capturedArgs, a => a.StartsWith("--lang=", StringComparison.Ordinal));
        Assert.DoesNotContain(capturedArgs, a => a.StartsWith("--user-agent=", StringComparison.Ordinal));
        Assert.Contains("--fingerprint-brand=Chrome", capturedArgs);
        Assert.Contains("--fingerprint-brand-version=148.0.7778.215", capturedArgs);

        var methods = cdpServer!.ReceivedCommands.Select(c => c.Method).ToArray();
        Assert.DoesNotContain("Emulation.setTimezoneOverride", methods);
        Assert.DoesNotContain("Emulation.setLocaleOverride", methods);
        Assert.DoesNotContain("Emulation.setUserAgentOverride", methods);
    }

    [Theory]
    [InlineData(BrowserEngineType.Chrome, "Chrome/159.0.8154.112", "159.0.8154.112")]
    [InlineData(BrowserEngineType.CocCoc, "Chrome/156.0.8078.102", "156.0.8078.102")]
    public async Task LaunchAsync_SystemBrowser_SkipsCdpUserAgentOverrideWhenVersionMismatchesBinary(
        BrowserEngineType engine,
        string cdpBrowserHeader,
        string coreVersion)
    {
        await using var bridge = new LocalProxyBridge();
        var portAllocator = new DebugPortAllocator();
        var exePath = $"/opt/browsers/{engine.ToString().ToLowerInvariant()}";
        var probe = new FakeFileProbe([exePath]);
        MockCdpServer? cdpServer = null;

        var starter = new FakeProcessStarter((_, args) =>
        {
            var debugPort = ExtractPortArg(args, "--remote-debugging-port=");
            cdpServer = MockCdpServer.Start(debugPort, browserVersion: cdpBrowserHeader);
            return new FakeProcessHandle(8080, () => cdpServer.DisposeAsync().AsTask());
        });

        await using var launcher = new ChromiumLauncher(
            proxyBridge: bridge,
            portAllocator: portAllocator,
            processStarter: starter,
            fileSystemProbe: probe,
            options: new ChromiumLauncherOptions { CdpReadyTimeout = TimeSpan.FromSeconds(5), CdpCommandTimeout = TimeSpan.FromSeconds(5) });

        // Deliberately generate stale Chrome/131 fingerprint against newer v156/v159 binary.
        var staleFp = _fingerprintGenerator.Generate(new FingerprintGenerationOptions(
            "stale-ua-seed", FingerprintOs.Linux, engine, BrowserVersion: "131.0.6778.108"));

        await using var session = await launcher.LaunchAsync(new BrowserLaunchRequest
        {
            Profile = new Profile
            {
                Name = "Stale UA System",
                BrowserEngine = engine,
                UserDataDir = $"/tmp/p-stale-{engine}",
                FingerprintSeed = staleFp.Seed,
                FingerprintJson = staleFp.ToJson(),
            },
            BrowserCore = new BrowserCore
            {
                Name = engine.ToString(),
                EngineType = engine,
                Version = coreVersion,
                ExecutablePath = exePath,
                IsSystemBrowser = true,
            },
        });

        var methods = cdpServer!.ReceivedCommands.Select(c => c.Method).ToArray();
        Assert.DoesNotContain("Emulation.setUserAgentOverride", methods);
        Assert.DoesNotContain("Emulation.setTimezoneOverride", methods);
        Assert.DoesNotContain("Emulation.setLocaleOverride", methods);
    }

    [Fact]
    public async Task CdpClient_ApplyEmulationOverridesAsync_DefensivelySkipsAutoTimezoneAndLocale()
    {
        var portAllocator = new DebugPortAllocator();
        var port = portAllocator.Allocate();
        try
        {
            await using var server = MockCdpServer.Start(port);
            await using var client = new CdpClient();
            var info = await client.WaitForEndpointAsync(port, TimeSpan.FromSeconds(5));
            await client.ConnectAsync(info.WebSocketDebuggerUrl);

            await client.ApplyEmulationOverridesAsync(new CdpEmulationOverrides(
                TimezoneId: "Auto",
                Locale: "  auto  "));

            var methods = server.ReceivedCommands.Select(c => c.Method).ToArray();
            Assert.DoesNotContain("Emulation.setTimezoneOverride", methods);
            Assert.DoesNotContain("Emulation.setLocaleOverride", methods);
        }
        finally
        {
            portAllocator.Release(port);
        }
    }

    private static int ExtractPortArg(IReadOnlyList<string> args, string prefix)
    {
        var match = args.Single(a => a.StartsWith(prefix, StringComparison.Ordinal));
        return int.Parse(match[prefix.Length..]);
    }

    private sealed class FakeFileProbe(IEnumerable<string> existingFiles) : IFileSystemProbe
    {
        private readonly HashSet<string> _files = new(existingFiles, StringComparer.Ordinal);
        public List<string> EnsureExecutableCalledPaths { get; } = [];
        public bool FileExists(string path) => _files.Contains(path);
        public bool DirectoryExists(string path) => false;
        public bool IsExecutable(string path) => _files.Contains(path);
        public void EnsureExecutable(string path) => EnsureExecutableCalledPaths.Add(path);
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

    private sealed class FakeProcessHandle(
        int pid,
        Func<Task>? onStop = null,
        bool exitedImmediately = false,
        int? exitCode = null,
        string? stderrTail = null) : IBrowserProcessHandle
    {
        public int ProcessId => pid;
        public bool HasExited => exitedImmediately || Stopped;
        public int? ExitCode => exitCode;
        public string? StandardErrorTail => stderrTail;
        public bool Stopped { get; private set; }

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            if (Stopped) return;
            Stopped = true;
            if (onStop is not null)
            {
                await onStop();
            }
        }

        public ValueTask DisposeAsync() => new(StopAsync());
    }

    private sealed record RecordedCdpCommand(string Method, JsonElement ParamsJson, string? SessionId = null);

    private sealed class MockCdpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly int _port;
        private readonly string? _failMethod;
        private readonly string _browserVersion;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        public ConcurrentQueue<RecordedCdpCommand> ReceivedCommands { get; } = new();

        private MockCdpServer(int port, string? failMethod, string browserVersion)
        {
            _port = port;
            _failMethod = failMethod;
            _browserVersion = browserVersion;
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            _loop = Task.Run(AcceptLoopAsync);
        }

        public static MockCdpServer Start(int port, string? failMethod = null, string browserVersion = "Chrome/131.0.0.0") =>
            new(port, failMethod, browserVersion);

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
                    var body = $$"""{"Browser":"{{_browserVersion}}","Protocol-Version":"1.3","webSocketDebuggerUrl":"ws://127.0.0.1:{{_port}}/devtools/browser/mock-1"}""";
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

                // Emit an unsolicited CDP event first to verify client ignores non-id notifications.
                await SendTextFrameAsync(stream, """{"method":"Target.targetCreated","params":{}}""");

                while (!_cts.IsCancellationRequested)
                {
                    var text = await ReadWebSocketTextFrameAsync(stream);
                    if (text is null) break;

                    using var doc = JsonDocument.Parse(text);
                    var id = doc.RootElement.GetProperty("id").GetInt32();
                    var method = doc.RootElement.GetProperty("method").GetString()!;
                    var sessionId = doc.RootElement.TryGetProperty("sessionId", out var sidProp) ? sidProp.GetString() : null;
                    var paramsEl = doc.RootElement.TryGetProperty("params", out var p) ? p.Clone() : default;
                    ReceivedCommands.Enqueue(new RecordedCdpCommand(method, paramsEl, sessionId));

                    string responseJson;
                    if (string.Equals(method, _failMethod, StringComparison.Ordinal))
                    {
                        responseJson = "{\"id\":" + id + ",\"error\":{\"code\":-32602,\"message\":\"Simulated CDP error\"}}";
                    }
                    else if (string.Equals(method, "Target.getTargets", StringComparison.Ordinal))
                    {
                        responseJson = "{\"id\":" + id + ",\"result\":{\"targetInfos\":[{\"targetId\":\"mock-page-1\",\"type\":\"page\",\"url\":\"chrome://newtab/\"}]}}";
                    }
                    else if (string.Equals(method, "Target.attachToTarget", StringComparison.Ordinal))
                    {
                        responseJson = "{\"id\":" + id + ",\"result\":{\"sessionId\":\"mock-page-session-1\"}}";
                    }
                    else if ((method.StartsWith("Emulation.", StringComparison.Ordinal) || method.StartsWith("Network.", StringComparison.Ordinal)) &&
                             string.IsNullOrWhiteSpace(sessionId))
                    {
                        responseJson = "{\"id\":" + id + ",\"error\":{\"code\":-32601,\"message\":\"'" + method + "' wasn't found\"}}";
                    }
                    else
                    {
                        responseJson = "{\"id\":" + id + ",\"result\":{}}";
                    }

                    await SendTextFrameAsync(stream, responseJson);
                }
            }
        }

        private static async Task<string?> ReadHeaderAsync(NetworkStream stream)
        {
            var bytes = new List<byte>();
            var single = new byte[1];
            while (bytes.Count < 8192)
            {
                var read = await stream.ReadAsync(single);
                if (read == 0) return null;
                bytes.Add(single[0]);
                var n = bytes.Count;
                if (n >= 4 && bytes[n - 4] == '\r' && bytes[n - 3] == '\n' && bytes[n - 2] == '\r' && bytes[n - 1] == '\n')
                {
                    return Encoding.ASCII.GetString(bytes.ToArray(), 0, n - 4);
                }
            }

            return null;
        }

        private static async Task<string?> ReadWebSocketTextFrameAsync(NetworkStream stream)
        {
            var head = new byte[2];
            if (!await TryReadExactAsync(stream, head)) return null;

            var opcode = head[0] & 0x0F;
            if (opcode == 0x08) return null; // Close frame

            var masked = (head[1] & 0x80) != 0;
            long length = head[1] & 0x7F;
            if (length == 126)
            {
                var ext = new byte[2];
                if (!await TryReadExactAsync(stream, ext)) return null;
                length = BinaryPrimitives.ReadUInt16BigEndian(ext);
            }
            else if (length == 127)
            {
                var ext = new byte[8];
                if (!await TryReadExactAsync(stream, ext)) return null;
                length = (long)BinaryPrimitives.ReadUInt64BigEndian(ext);
            }

            var mask = new byte[4];
            if (masked && !await TryReadExactAsync(stream, mask)) return null;

            var payload = new byte[length];
            if (!await TryReadExactAsync(stream, payload)) return null;

            if (masked)
            {
                for (var i = 0; i < payload.Length; i++)
                {
                    payload[i] ^= mask[i % 4];
                }
            }

            return Encoding.UTF8.GetString(payload);
        }

        private static async Task SendTextFrameAsync(NetworkStream stream, string text)
        {
            var payload = Encoding.UTF8.GetBytes(text);
            using var ms = new MemoryStream();
            ms.WriteByte(0x81); // FIN + text opcode
            if (payload.Length < 126)
            {
                ms.WriteByte((byte)payload.Length);
            }
            else if (payload.Length <= ushort.MaxValue)
            {
                ms.WriteByte(126);
                var lenBytes = new byte[2];
                BinaryPrimitives.WriteUInt16BigEndian(lenBytes, (ushort)payload.Length);
                ms.Write(lenBytes);
            }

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
            _cts.Cancel();
            _listener.Stop();
            try { await _loop; } catch { }
            _cts.Dispose();
        }
    }
}
