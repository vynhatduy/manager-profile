using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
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
using ManagerProfile.Core.Security;
using ManagerProfile.Core.Vpn;
using ManagerProfile.Infrastructure.Browsers;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Launching;
using ManagerProfile.Infrastructure.Proxies;
using ManagerProfile.Infrastructure.Storage;
using ManagerProfile.Infrastructure.Vpn;

namespace ManagerProfile.Infra.Tests;

public sealed class VpnIntegrationTests
{
    private static readonly string SamplePrivKey = Convert.ToBase64String(Enumerable.Range(10, 32).Select(i => (byte)i).ToArray());
    private static readonly string SamplePubKey = Convert.ToBase64String(Enumerable.Range(42, 32).Select(i => (byte)i).ToArray());

    private static string SampleWireGuardConf(string name = "WG-Test") => $"""
        # Name = {name}
        [Interface]
        PrivateKey = {SamplePrivKey}
        Address = 10.7.0.2/32

        [Peer]
        PublicKey = {SamplePubKey}
        Endpoint = 203.0.113.10:51820
        """;

    [Fact]
    public async Task V009ToV010Migration_BackfillsNetworkMode_AndPreservesExistingData()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "mig.db")));
        try
        {
            var v9Migrations = DatabaseMigrator.DefaultMigrations().Where(m => m.Version <= 9).ToArray();
            await new DatabaseMigrator(factory, v9Migrations).InitializeAsync();

            var proxyId = Guid.NewGuid();
            var profileWithProxyId = Guid.NewGuid();
            var profileDirectId = Guid.NewGuid();
            var now = SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow);

            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var seedCmd = conn.CreateCommand();
                seedCmd.CommandText = """
                    INSERT INTO Proxies (Id, ProxyType, Host, Port, Status, CreatedAt, UpdatedAt)
                    VALUES ($proxyId, 'Http', '10.1.1.1', 8080, 'Online', $now, $now);

                    INSERT INTO Profiles (Id, Name, ProxyId, BrowserEngine, UserDataDir, FingerprintSeed, FingerprintJson, ResourceLimitJson, ExtensionIdsJson, StartupUrlsJson, Status, CreatedAt, UpdatedAt)
                    VALUES ($pProxy, 'With Proxy', $proxyId, 'Chrome', '/tmp/p1', 's1', '{}', '{}', '[]', '[]', 'Stopped', $now, $now);

                    INSERT INTO Profiles (Id, Name, ProxyId, BrowserEngine, UserDataDir, FingerprintSeed, FingerprintJson, ResourceLimitJson, ExtensionIdsJson, StartupUrlsJson, Status, CreatedAt, UpdatedAt)
                    VALUES ($pDirect, 'Direct', NULL, 'Chrome', '/tmp/p2', 's2', '{}', '{}', '[]', '[]', 'Stopped', $now, $now);
                    """;
                seedCmd.Parameters.AddWithValue("$proxyId", proxyId.ToString("D"));
                seedCmd.Parameters.AddWithValue("$pProxy", profileWithProxyId.ToString("D"));
                seedCmd.Parameters.AddWithValue("$pDirect", profileDirectId.ToString("D"));
                seedCmd.Parameters.AddWithValue("$now", now);
                await seedCmd.ExecuteNonQueryAsync();
            }

            var fullMigrator = new DatabaseMigrator(factory);
            await fullMigrator.InitializeAsync();
            Assert.Equal(11, await fullMigrator.GetCurrentSchemaVersionAsync());

            var profileRepo = new SqliteProfileRepository(factory);
            var migratedProxy = await profileRepo.GetByIdAsync(profileWithProxyId);
            var migratedDirect = await profileRepo.GetByIdAsync(profileDirectId);

            Assert.NotNull(migratedProxy);
            Assert.Equal(ProfileNetworkMode.Proxy, migratedProxy!.NetworkMode);
            Assert.Equal(proxyId, migratedProxy.ProxyId);
            Assert.Null(migratedProxy.VpnProfileId);

            Assert.NotNull(migratedDirect);
            Assert.Equal(ProfileNetworkMode.Direct, migratedDirect!.NetworkMode);
            Assert.Null(migratedDirect.ProxyId);
            Assert.Null(migratedDirect.VpnProfileId);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task SqliteVpnProfileRepository_EncryptsRawConfig_AndHandlesDeleteSafely()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "vpn-repo.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var vpnRepo = new SqliteVpnProfileRepository(factory, protector);
            var profileRepo = new SqliteProfileRepository(factory);

            var raw = SampleWireGuardConf("WG-Secret");
            var created = await vpnRepo.CreateAsync(VpnConfigParser.ToVpnProfile(
                VpnConfigParser.Instance.ParseSingle(raw).Config!));

            // Confirm SQLite raw value is encrypted with enc:v1: and does NOT contain plaintext private key.
            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT RawConfigOrUri FROM VpnProfiles WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", created.Id.ToString("D"));
                var rawInDb = (string)(await cmd.ExecuteScalarAsync())!;
                Assert.StartsWith(ISecretProtector.EncryptedPrefix, rawInDb, StringComparison.Ordinal);
                Assert.DoesNotContain(SamplePrivKey, rawInDb, StringComparison.Ordinal);
            }

            // Decrypted read round-trips cleanly.
            var loaded = await vpnRepo.GetByIdAsync(created.Id);
            Assert.NotNull(loaded);
            Assert.Equal(raw, loaded!.RawConfigOrUri);

            // Deleting while a referencing profile is Running throws InvalidOperationException.
            var p = await profileRepo.CreateAsync(new Profile
            {
                Name = "VPN Running Profile",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = Path.Combine(tempDir, "ud"),
                NetworkMode = ProfileNetworkMode.Vpn,
                VpnProfileId = created.Id,
                Status = ProfileStatus.Running,
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() => vpnRepo.DeleteAsync(created.Id));

            // Once stopped, deleting resets profile NetworkMode to Direct and VpnProfileId to null.
            p.Status = ProfileStatus.Stopped;
            await profileRepo.UpdateAsync(p);
            Assert.True(await vpnRepo.DeleteAsync(created.Id));

            var afterDelete = await profileRepo.GetByIdAsync(p.Id);
            Assert.NotNull(afterDelete);
            Assert.Equal(ProfileNetworkMode.Direct, afterDelete!.NetworkMode);
            Assert.Null(afterDelete.VpnProfileId);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task SingBoxEngineManager_ResolvesOrder_AndVerifiesSha256OnDownload()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "sb.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var settings = new SqliteAppSettingsRepository(factory);
            var coresDir = Path.Combine(tempDir, "cores");
            var coreOpts = new CoreManagerOptions(coresDir);

            // Verify built-in URLs for all 4 runtimes.
            Assert.EndsWith("windows-amd64.zip", SingBoxEngineManager.CreateBuiltInDescriptor("win-x64").DownloadUrl);
            Assert.EndsWith("linux-amd64.tar.gz", SingBoxEngineManager.CreateBuiltInDescriptor("linux-x64").DownloadUrl);
            Assert.EndsWith("darwin-arm64.tar.gz", SingBoxEngineManager.CreateBuiltInDescriptor("osx-arm64").DownloadUrl);
            Assert.EndsWith("darwin-amd64.tar.gz", SingBoxEngineManager.CreateBuiltInDescriptor("osx-x64").DownloadUrl);

            // Build an in-memory .tar.gz containing a fake sing-box binary.
            var binaryName = OperatingSystem.IsWindows() ? "sing-box.exe" : "sing-box";
            var archiveBytes = OperatingSystem.IsWindows()
                ? CreateZipBytes(binaryName, "fake-sing-box"u8.ToArray())
                : CreateTarGzBytes(binaryName, "fake-sing-box"u8.ToArray());
            var actualSha = Convert.ToHexString(SHA256.HashData(archiveBytes)).ToLowerInvariant();
            var fakeUrl = OperatingSystem.IsWindows()
                ? "https://mirror.local/sing-box.zip"
                : "https://mirror.local/sing-box.tar.gz";

            await settings.SetAsync(VpnSafetySettings.SingBoxDownloadUrlSettingKey, fakeUrl);
            await settings.SetAsync(VpnSafetySettings.SingBoxSha256SettingKey, "0000000000000000000000000000000000000000000000000000000000000000");

            using var httpClient = new HttpClient(new StaticBytesHandler(archiveBytes));
            var manager = new SingBoxEngineManager(settings, coreOpts, httpClient);

            // Mismatched SHA-256 fails cleanly.
            var badInstall = await manager.EnsureInstalledAsync();
            Assert.False(badInstall.Success);
            Assert.Contains("SHA-256", badInstall.Message, StringComparison.OrdinalIgnoreCase);

            // Matching SHA-256 installs binary into <cores_dir>/vpn/sing-box/.
            await settings.SetAsync(VpnSafetySettings.SingBoxSha256SettingKey, actualSha);
            var okInstall = await manager.EnsureInstalledAsync();
            Assert.True(okInstall.Success, okInstall.Message);
            Assert.True(File.Exists(okInstall.BinaryPath));

            var managedStatus = await manager.GetStatusAsync();
            Assert.True(managedStatus.IsReady);
            Assert.Equal("managed", managedStatus.Source);

            // AppSettings binary path override takes priority over managed directory.
            var overrideBin = Path.Combine(tempDir, "custom-sing-box");
            await File.WriteAllBytesAsync(overrideBin, "override"u8.ToArray());
            await settings.SetAsync(VpnSafetySettings.SingBoxBinaryPathSettingKey, overrideBin);
            var overrideStatus = await manager.GetStatusAsync();
            Assert.True(overrideStatus.IsReady);
            Assert.Equal("settings", overrideStatus.Source);
            Assert.Equal(Path.GetFullPath(overrideBin), overrideStatus.BinaryPath);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task SingBoxVpnTunnelManager_WritesChmod600Config_AndDeletesTempFileOnStopAndError()
    {
        var tempDir = CreateTempDir();
        try
        {
            var fakeEngine = new StubSingBoxEngine("/usr/bin/fake-sing-box");
            var runtimeDir = Path.Combine(tempDir, "vpn-runtime");
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var capturedArgs = new List<string>();
                var starter = new FakeVpnProcessStarter(args => capturedArgs.AddRange(args));

                // 1. Success path: port becomes ready, temp config exists with 0600 on POSIX, deleted on stop.
                await using var manager = new SingBoxVpnTunnelManager(
                    fakeEngine,
                    processStarter: starter,
                    tempConfigDirectory: runtimeDir,
                    readyTimeout: TimeSpan.FromSeconds(2),
                    portReadinessProbe: (_, _) => Task.FromResult(true));

                var vpn = VpnConfigParser.ToVpnProfile(VpnConfigParser.Instance.ParseSingle(SampleWireGuardConf()).Config!);
                var session = await manager.StartTunnelAsync(vpn);

                Assert.InRange(session.LocalPort, 1, 65535);
                Assert.True(File.Exists(session.TempConfigPath));
                Assert.Equal(["run", "-c", session.TempConfigPath], capturedArgs);

                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                {
                    var mode = File.GetUnixFileMode(session.TempConfigPath);
                    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
                }

                Assert.True(await manager.StopTunnelAsync(session.TunnelId));
                Assert.False(File.Exists(session.TempConfigPath));
                Assert.Empty(manager.ActiveTunnels);

                // 2. Early exit path: deletes temp config and surfaces stderr in Vietnamese.
                var exitingStarter = new FakeVpnProcessStarter(_ => { }, exitImmediately: true, stderr: "invalid config field");
                await using var failManager = new SingBoxVpnTunnelManager(
                    fakeEngine,
                    processStarter: exitingStarter,
                    tempConfigDirectory: runtimeDir,
                    readyTimeout: TimeSpan.FromSeconds(2),
                    portReadinessProbe: (_, _) => Task.FromResult(false));

                var ex = await Assert.ThrowsAsync<VpnUnreachableException>(() => failManager.StartTunnelAsync(vpn));
                Assert.Contains("invalid config field", ex.Message, StringComparison.Ordinal);
                Assert.Empty(Directory.GetFiles(runtimeDir, "*.json"));

                // 3. Timeout path: deletes temp config and surfaces timeout error in Vietnamese.
                var hangingStarter = new FakeVpnProcessStarter(_ => { }, exitImmediately: false);
                await using var timeoutManager = new SingBoxVpnTunnelManager(
                    fakeEngine,
                    processStarter: hangingStarter,
                    tempConfigDirectory: runtimeDir,
                    readyTimeout: TimeSpan.FromMilliseconds(250),
                    portReadinessProbe: (_, _) => Task.FromResult(false));

                var timeoutEx = await Assert.ThrowsAsync<VpnUnreachableException>(() => timeoutManager.StartTunnelAsync(vpn));
                Assert.Contains("Hết thời gian chờ", timeoutEx.Message, StringComparison.Ordinal);
                Assert.Empty(Directory.GetFiles(runtimeDir, "*.json"));
            }
            finally
            {
                listener.Stop();
            }
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task ChromiumLauncher_VpnMode_EnforcesKillSwitch_AndPassesLocalPortAndStopsTunnel()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "launcher-vpn.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var vpnRepo = new SqliteVpnProfileRepository(factory);
            var settings = new SqliteAppSettingsRepository(factory);
            var profileRepo = new SqliteProfileRepository(factory);

            var fakeExe = Path.Combine(tempDir, "chrome");
            await File.WriteAllTextAsync(fakeExe, "bin");
            var core = new BrowserCore
            {
                Name = "Chrome",
                EngineType = BrowserEngineType.Chrome,
                Version = "130.0.0.0",
                ExecutablePath = fakeExe,
                IsInstalled = true,
                IsDefault = true,
            };

            var vpn = await vpnRepo.CreateAsync(VpnConfigParser.ToVpnProfile(
                VpnConfigParser.Instance.ParseSingle(SampleWireGuardConf("US-WG")).Config!));

            var profile = await profileRepo.CreateAsync(new Profile
            {
                Name = "VPN Profile",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = Path.Combine(tempDir, "ud-vpn"),
                NetworkMode = ProfileNetworkMode.Vpn,
                VpnProfileId = vpn.Id,
            });

            var fakeTunnel = new FakeTunnelManager();
            var deadChecker = new FakeVpnChecker(online: false, error: "handshake timeout");
            IReadOnlyList<string>? launchedArgs = null;
            var procStarter = new RecordingBrowserStarter(args => launchedArgs = args);
            CdpEmulationOverrides? appliedOverrides = null;
            await using var proxyBridge = new LocalProxyBridge();

            await using (var launcherDead = new ChromiumLauncher(
                proxyBridge: proxyBridge,
                cdpClientFactory: () => new FakeCdpClient(o => appliedOverrides = o),
                processStarter: procStarter,
                profileRepository: profileRepo,
                settingsRepository: settings,
                vpnProfileRepository: vpnRepo,
                vpnTunnelManager: fakeTunnel,
                singBoxEngineManager: new StubSingBoxEngine("/usr/bin/sing-box"),
                vpnChecker: deadChecker))
            {
                var ex = await Assert.ThrowsAsync<VpnUnreachableException>(() =>
                    launcherDead.LaunchAsync(new BrowserLaunchRequest { Profile = profile, BrowserCore = core }));
                Assert.Contains("Đã chặn mở trình duyệt", ex.Message, StringComparison.Ordinal);
                Assert.Equal(0, procStarter.StartCount);
                Assert.Equal(1, fakeTunnel.StartedCount);
                Assert.Equal(1, fakeTunnel.StoppedCount);
                Assert.Empty(fakeTunnel.ActiveTunnels);
                var deadVpn = await vpnRepo.GetByIdAsync(vpn.Id);
                Assert.Equal(VpnStatus.Dead, deadVpn!.Status);
            }

            // Live VPN launches browser with --proxy-server=http://127.0.0.1:<vpnLocalPort> and GeoIP override.
            var liveChecker = new FakeVpnChecker(online: true, ip: "198.51.100.42", cc: "DE", tz: "Europe/Berlin", locale: "de-DE");
            await using (var launcherLive = new ChromiumLauncher(
                proxyBridge: proxyBridge,
                cdpClientFactory: () => new FakeCdpClient(o => appliedOverrides = o),
                processStarter: procStarter,
                profileRepository: profileRepo,
                settingsRepository: settings,
                vpnProfileRepository: vpnRepo,
                vpnTunnelManager: fakeTunnel,
                singBoxEngineManager: new StubSingBoxEngine("/usr/bin/sing-box"),
                vpnChecker: liveChecker))
            {
                var session = await launcherLive.LaunchAsync(new BrowserLaunchRequest { Profile = profile, BrowserCore = core });
                Assert.Equal(ProfileNetworkMode.Vpn, session.NetworkMode);
                Assert.Equal(fakeTunnel.LastPort, session.VpnLocalPort);
                Assert.NotNull(launchedArgs);
                Assert.Contains($"--proxy-server=http://127.0.0.1:{fakeTunnel.LastPort}", launchedArgs!);
                Assert.Equal("Europe/Berlin", appliedOverrides?.TimezoneId);
                Assert.Equal("de-DE", appliedOverrides?.Locale);

                Assert.True(await launcherLive.StopAsync(profile.Id));
                Assert.Equal(2, fakeTunnel.StoppedCount);
                Assert.Empty(fakeTunnel.ActiveTunnels);
            }

            // Direct mode starts neither proxy bridge nor VPN tunnel.
            var directProfile = await profileRepo.CreateAsync(new Profile
            {
                Name = "Direct Profile",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = Path.Combine(tempDir, "ud-direct"),
                NetworkMode = ProfileNetworkMode.Direct,
            });
            launchedArgs = null;
            var startsBeforeDirect = fakeTunnel.StartedCount;
            await using (var launcherDirect = new ChromiumLauncher(
                proxyBridge: proxyBridge,
                cdpClientFactory: () => new FakeCdpClient(_ => { }),
                processStarter: procStarter,
                profileRepository: profileRepo,
                settingsRepository: settings,
                vpnProfileRepository: vpnRepo,
                vpnTunnelManager: fakeTunnel,
                singBoxEngineManager: new StubSingBoxEngine("/usr/bin/sing-box"),
                vpnChecker: liveChecker))
            {
                var directSession = await launcherDirect.LaunchAsync(new BrowserLaunchRequest { Profile = directProfile, BrowserCore = core });
                Assert.Equal(ProfileNetworkMode.Direct, directSession.NetworkMode);
                Assert.Null(directSession.LocalProxyPort);
                Assert.Null(directSession.VpnLocalPort);
                Assert.Equal(startsBeforeDirect, fakeTunnel.StartedCount);
                Assert.DoesNotContain(launchedArgs!, a => a.StartsWith("--proxy-server=", StringComparison.Ordinal));
                await launcherDirect.StopAsync(directProfile.Id);
            }
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task LocalApiServer_VpnEndpoints_NeverLeakSecrets_AndRoundTripProfileNetworkMode()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "api-vpn.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var profiles = new SqliteProfileRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var tags = new SqliteTagRepository(factory);
            var proxies = new SqliteProxyRepository(factory, protector);
            var vpns = new SqliteVpnProfileRepository(factory, protector);
            var cores = new SqliteBrowserCoreRepository(factory);
            var extensions = new SqliteExtensionRepository(factory);
            var settings = new SqliteAppSettingsRepository(factory, protector);
            var storage = new ProfileStorageService(new ProfileStorageOptions(Path.Combine(tempDir, "profiles")), profiles, extensions);

            var fakeExe = Path.Combine(tempDir, "chrome");
            await File.WriteAllTextAsync(fakeExe, "bin");
            var core = await cores.CreateAsync(new BrowserCore
            {
                Name = "Chrome",
                EngineType = BrowserEngineType.Chrome,
                Version = "130.0.0.0",
                ExecutablePath = fakeExe,
                IsInstalled = true,
                IsDefault = true,
            });

            var fakeTunnel = new FakeTunnelManager();
            var deadChecker = new FakeVpnChecker(online: false, error: "unreachable");
            await using var proxyBridge = new LocalProxyBridge();
            await using var launcher = new ChromiumLauncher(
                proxyBridge: proxyBridge,
                cdpClientFactory: () => new FakeCdpClient(_ => { }),
                processStarter: new RecordingBrowserStarter(_ => { }),
                profileRepository: profiles,
                settingsRepository: settings,
                vpnProfileRepository: vpns,
                vpnTunnelManager: fakeTunnel,
                singBoxEngineManager: new StubSingBoxEngine("/usr/bin/sing-box"),
                vpnChecker: deadChecker);

            await using var server = new LocalApiServer(new LocalApiDependencies
            {
                Profiles = profiles,
                Groups = groups,
                Tags = tags,
                Proxies = proxies,
                VpnProfiles = vpns,
                VpnConfigParser = new VpnConfigParser(),
                VpnChecker = deadChecker,
                BrowserCores = cores,
                Extensions = extensions,
                AppSettings = settings,
                ProfileStorage = storage,
                FingerprintGenerator = new FingerprintGenerator(),
                BrowserLauncher = launcher,
            }, new LocalApiOptions { Port = 0 });

            var baseUrl = await server.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };

            // 1. POST /api/v1/vpns
            var createVpnRes = await http.PostAsJsonAsync("/api/v1/vpns", new
            {
                name = "API-WG",
                raw_config_or_uri = SampleWireGuardConf("API-WG"),
            });
            Assert.Equal(HttpStatusCode.Created, createVpnRes.StatusCode);
            var createVpnJson = await createVpnRes.Content.ReadAsStringAsync();
            Assert.DoesNotContain(SamplePrivKey, createVpnJson, StringComparison.Ordinal);
            using var createdDoc = JsonDocument.Parse(createVpnJson);
            var vpnId = createdDoc.RootElement.GetProperty("id").GetGuid();

            // 2. POST /api/v1/vpns/import
            var importRes = await http.PostAsJsonAsync("/api/v1/vpns/import", new
            {
                content = "trojan://secretpass@tj.example.com:443#TJ-API\nbad-line",
            });
            Assert.Equal(HttpStatusCode.OK, importRes.StatusCode);
            var importJson = await importRes.Content.ReadAsStringAsync();
            Assert.DoesNotContain("secretpass", importJson, StringComparison.Ordinal);
            using var importDoc = JsonDocument.Parse(importJson);
            Assert.Equal(1, importDoc.RootElement.GetProperty("imported").GetArrayLength());
            Assert.Equal(1, importDoc.RootElement.GetProperty("errors").GetArrayLength());

            // 3. GET /api/v1/vpns never leaks raw config/secrets.
            var listJson = await http.GetStringAsync("/api/v1/vpns");
            Assert.DoesNotContain(SamplePrivKey, listJson, StringComparison.Ordinal);
            Assert.DoesNotContain("secretpass", listJson, StringComparison.Ordinal);
            Assert.DoesNotContain("raw_config_or_uri", listJson, StringComparison.Ordinal);

            // 4. PUT /api/v1/vpns/{id}
            var putRes = await http.PutAsJsonAsync($"/api/v1/vpns/{vpnId}", new { name = "API-WG-Renamed", notes = "Updated" });
            Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
            var putJson = await putRes.Content.ReadAsStringAsync();
            Assert.Contains("API-WG-Renamed", putJson, StringComparison.Ordinal);
            Assert.DoesNotContain(SamplePrivKey, putJson, StringComparison.Ordinal);

            // 5. POST /api/v1/vpns/{id}/check
            var checkRes = await http.PostAsync($"/api/v1/vpns/{vpnId}/check", null);
            Assert.Equal(HttpStatusCode.OK, checkRes.StatusCode);
            using var checkDoc = JsonDocument.Parse(await checkRes.Content.ReadAsStringAsync());
            Assert.False(checkDoc.RootElement.GetProperty("is_online").GetBoolean());

            // 6. Round-trip network_mode = "vpn" on /api/v1/profiles
            var createProfRes = await http.PostAsJsonAsync("/api/v1/profiles", new
            {
                name = "API VPN Profile",
                browser_engine = "Chrome",
                browser_core_id = core.Id,
                network_mode = "vpn",
                vpn_profile_id = vpnId,
            });
            Assert.Equal(HttpStatusCode.Created, createProfRes.StatusCode);
            using var profDoc = JsonDocument.Parse(await createProfRes.Content.ReadAsStringAsync());
            var profileId = profDoc.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("vpn", profDoc.RootElement.GetProperty("network_mode").GetString());
            Assert.Equal(vpnId, profDoc.RootElement.GetProperty("vpn_profile_id").GetGuid());

            // 7. Start fails with 502 and error_code = "vpn_unreachable" when kill-switch blocks.
            var startRes = await http.PostAsJsonAsync($"/api/v1/profiles/{profileId}/start", new { headless = true });
            Assert.Equal(HttpStatusCode.BadGateway, startRes.StatusCode);
            using var startErr = JsonDocument.Parse(await startRes.Content.ReadAsStringAsync());
            Assert.Equal("vpn_unreachable", startErr.RootElement.GetProperty("error_code").GetString());

            // 8. DELETE /api/v1/vpns/{id} succeeds and detaches profile to "direct".
            var delRes = await http.DeleteAsync($"/api/v1/vpns/{vpnId}");
            Assert.Equal(HttpStatusCode.NoContent, delRes.StatusCode);
            var reloadedProfJson = await http.GetStringAsync($"/api/v1/profiles/{profileId}");
            using var reloadedProfDoc = JsonDocument.Parse(reloadedProfJson);
            Assert.Equal("direct", reloadedProfDoc.RootElement.GetProperty("network_mode").GetString());
            Assert.Equal(JsonValueKind.Null, reloadedProfDoc.RootElement.GetProperty("vpn_profile_id").ValueKind);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task VpnCheckerService_UpdatesDatabase_AndAlwaysStopsTempTunnel()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "checker.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var vpnRepo = new SqliteVpnProfileRepository(factory);
            var vpn = await vpnRepo.CreateAsync(VpnConfigParser.ToVpnProfile(
                VpnConfigParser.Instance.ParseSingle(SampleWireGuardConf("Check-WG")).Config!));

            var fakeTunnel = new FakeTunnelManager();
            var okChecker = new VpnCheckerService(
                fakeTunnel,
                vpnRepo,
                handlerFactory: _ => new StaticJsonHandler("""{"success":true,"ip":"198.51.100.99","country_code":"NL","timezone":{"id":"Europe/Amsterdam"}}"""));

            var liveResult = await okChecker.CheckVpnAsync(vpn.Id);
            Assert.True(liveResult.IsOnline);
            Assert.Equal(1, fakeTunnel.StartedCount);
            Assert.Equal(1, fakeTunnel.StoppedCount);
            Assert.Empty(fakeTunnel.ActiveTunnels);

            var updatedLive = await vpnRepo.GetByIdAsync(vpn.Id);
            Assert.Equal(VpnStatus.Live, updatedLive!.Status);
            Assert.Equal("198.51.100.99", updatedLive.LastCheckedIp);
            Assert.Equal("NL", updatedLive.CountryCode);
            Assert.Equal("Europe/Amsterdam", updatedLive.Timezone);

            var failChecker = new VpnCheckerService(
                fakeTunnel,
                vpnRepo,
                handlerFactory: _ => new ThrowingHandler());
            var deadResult = await failChecker.CheckVpnAsync(vpn.Id);
            Assert.False(deadResult.IsOnline);
            Assert.Equal(2, fakeTunnel.StartedCount);
            Assert.Equal(2, fakeTunnel.StoppedCount);
            var updatedDead = await vpnRepo.GetByIdAsync(vpn.Id);
            Assert.Equal(VpnStatus.Dead, updatedDead!.Status);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task VpnCheckerService_AutoDownloadsSingBoxWhenMissing_AndChecksTunnel()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "checker-autodl.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var vpnRepo = new SqliteVpnProfileRepository(factory);
            var vpn = await vpnRepo.CreateAsync(VpnConfigParser.ToVpnProfile(
                VpnConfigParser.Instance.ParseSingle(SampleWireGuardConf("AutoDL-WG")).Config!));

            var engine = new ToggleSingBoxEngine(initiallyReady: false, installSucceeds: true, binaryPath: "/tmp/sing-box");
            var fakeTunnel = new FakeTunnelManager();
            var checker = new VpnCheckerService(
                fakeTunnel,
                vpnRepo,
                handlerFactory: _ => new StaticJsonHandler("""{"success":true,"ip":"162.159.192.1","country_code":"US","timezone":{"id":"America/New_York"}}"""),
                singBoxEngineManager: engine);

            var result = await checker.CheckVpnAsync(vpn.Id);
            Assert.True(result.IsOnline, result.ErrorMessage);
            Assert.Equal(1, engine.EnsureInstalledCallCount);
            Assert.Equal(1, fakeTunnel.StartedCount);
            Assert.Equal(1, fakeTunnel.StoppedCount);

            var updated = await vpnRepo.GetByIdAsync(vpn.Id);
            Assert.Equal(VpnStatus.Live, updated!.Status);
            Assert.Equal("162.159.192.1", updated.LastCheckedIp);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task VpnCheckerService_WhenSingBoxDownloadFails_PreservesPreviousStatusAndReturnsError()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "checker-dlfail.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var vpnRepo = new SqliteVpnProfileRepository(factory);
            var unknownVpn = await vpnRepo.CreateAsync(VpnConfigParser.ToVpnProfile(
                VpnConfigParser.Instance.ParseSingle(SampleWireGuardConf("Unknown-WG")).Config!));

            var liveVpn = VpnConfigParser.ToVpnProfile(
                VpnConfigParser.Instance.ParseSingle(SampleWireGuardConf("Live-WG")).Config!);
            liveVpn.Status = VpnStatus.Live;
            liveVpn.LatencyMs = 45;
            liveVpn.LastCheckedIp = "198.51.100.5";
            liveVpn.CountryCode = "SG";
            liveVpn = await vpnRepo.CreateAsync(liveVpn);

            const string expectedError = "Tải hoặc giải nén sing-box thất bại: HTTP 503.";
            var engine = new ToggleSingBoxEngine(initiallyReady: false, installSucceeds: false, errorMessage: expectedError);
            var fakeTunnel = new FakeTunnelManager();
            var checker = new VpnCheckerService(fakeTunnel, vpnRepo, singBoxEngineManager: engine);

            var rUnknown = await checker.CheckVpnAsync(unknownVpn.Id);
            Assert.False(rUnknown.IsOnline);
            Assert.Equal(expectedError, rUnknown.ErrorMessage);
            Assert.Equal(0, fakeTunnel.StartedCount);
            Assert.Equal(VpnStatus.Unknown, (await vpnRepo.GetByIdAsync(unknownVpn.Id))!.Status);

            var rLive = await checker.CheckVpnAsync(liveVpn.Id);
            Assert.False(rLive.IsOnline);
            Assert.Equal(expectedError, rLive.ErrorMessage);
            var reloadedLive = await vpnRepo.GetByIdAsync(liveVpn.Id);
            Assert.Equal(VpnStatus.Live, reloadedLive!.Status);
            Assert.Equal(45, reloadedLive.LatencyMs);
            Assert.Equal("198.51.100.5", reloadedLive.LastCheckedIp);
            Assert.Equal("SG", reloadedLive.CountryCode);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task VpnCheckerService_WhenTunnelThrowsBinaryMissing_PreservesStatus()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "checker-binmiss.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var vpnRepo = new SqliteVpnProfileRepository(factory);
            var vpn = await vpnRepo.CreateAsync(VpnConfigParser.ToVpnProfile(
                VpnConfigParser.Instance.ParseSingle(SampleWireGuardConf("Missing-WG")).Config!));

            var checker = new VpnCheckerService(new ThrowingBinaryMissingTunnelManager("Chưa cài đặt lõi sing-box v1.11.15."), vpnRepo);
            var result = await checker.CheckVpnAsync(vpn.Id);
            Assert.False(result.IsOnline);
            Assert.Contains("sing-box", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(VpnStatus.Unknown, (await vpnRepo.GetByIdAsync(vpn.Id))!.Status);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    private static byte[] CreateTarGzBytes(string entryName, byte[] payload)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionMode.Compress, leaveOpen: true))
        using (var tar = new TarWriter(gz, leaveOpen: true))
        {
            var entry = new PaxTarEntry(TarEntryType.RegularFile, entryName)
            {
                DataStream = new MemoryStream(payload),
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            };
            tar.WriteEntry(entry);
        }

        return ms.ToArray();
    }

    private static byte[] CreateZipBytes(string entryName, byte[] payload)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry(entryName);
            using var es = entry.Open();
            es.Write(payload);
        }

        return ms.ToArray();
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ManagerProfileVpnTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupTempDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch { }
    }

    private sealed class StaticBytesHandler(byte[] data) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(data),
            });
    }

    private sealed class StaticJsonHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("simulated tunnel failure");
    }

    private sealed class StubSingBoxEngine(string binaryPath) : ISingBoxEngineManager
    {
        public string PinnedVersion => VpnSafetySettings.PinnedSingBoxVersion;
        public string GetCurrentRuntimeId() => "linux-x64";
        public Task<VpnBinaryStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new VpnBinaryStatus(true, binaryPath, "managed", PinnedVersion, false, "ready"));
        public Task<VpnBinaryInstallResult> EnsureInstalledAsync(IProgress<VpnBinaryDownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new VpnBinaryInstallResult(true, binaryPath, false, "ready"));
    }

    private sealed class ToggleSingBoxEngine(
        bool initiallyReady,
        bool installSucceeds,
        string binaryPath = "/tmp/sing-box",
        string errorMessage = "download failed") : ISingBoxEngineManager
    {
        private bool _isReady = initiallyReady;
        public int EnsureInstalledCallCount { get; private set; }
        public string PinnedVersion => VpnSafetySettings.PinnedSingBoxVersion;
        public string GetCurrentRuntimeId() => "linux-x64";

        public Task<VpnBinaryStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_isReady
                ? new VpnBinaryStatus(true, binaryPath, "managed", PinnedVersion, false, "ready")
                : new VpnBinaryStatus(false, null, null, PinnedVersion, true, "missing"));

        public Task<VpnBinaryInstallResult> EnsureInstalledAsync(
            IProgress<VpnBinaryDownloadProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            EnsureInstalledCallCount++;
            if (installSucceeds)
            {
                _isReady = true;
                return Task.FromResult(new VpnBinaryInstallResult(true, binaryPath, false, "installed"));
            }

            return Task.FromResult(new VpnBinaryInstallResult(false, null, false, errorMessage));
        }
    }

    private sealed class ThrowingBinaryMissingTunnelManager(string message) : IVpnTunnelManager
    {
        public IReadOnlyList<VpnTunnelSession> ActiveTunnels => [];
        public VpnTunnelSession? GetTunnel(Guid tunnelId) => null;
        public Task<VpnTunnelSession> StartTunnelAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default) =>
            throw new VpnBinaryMissingException(message);
        public Task<bool> StopTunnelAsync(Guid tunnelId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task StopAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeVpnProcessStarter(Action<IReadOnlyList<string>> onStart, bool exitImmediately = false, string? stderr = null) : IVpnProcessStarter
    {
        public IBrowserProcessHandle Start(Guid tunnelId, string executablePath, IReadOnlyList<string> arguments, string? workingDirectory = null)
        {
            onStart(arguments);
            return new FakeProcessHandle(4321, exitImmediately, stderr);
        }
    }

    private sealed class FakeProcessHandle(int pid, bool hasExited = false, string? stderr = null) : IBrowserProcessHandle
    {
        public int ProcessId => pid;
        public bool HasExited { get; private set; } = hasExited;
        public int? ExitCode => HasExited ? 1 : null;
        public string? StandardErrorTail => stderr;
        public Task StopAsync(CancellationToken cancellationToken = default) { HasExited = true; return Task.CompletedTask; }
        public ValueTask DisposeAsync() { HasExited = true; return ValueTask.CompletedTask; }
    }

    private sealed class FakeTunnelManager : IVpnTunnelManager
    {
        private readonly Dictionary<Guid, VpnTunnelSession> _tunnels = [];
        public int StartedCount { get; private set; }
        public int StoppedCount { get; private set; }
        public int LastPort { get; private set; } = 19100;
        public IReadOnlyList<VpnTunnelSession> ActiveTunnels => _tunnels.Values.ToArray();
        public VpnTunnelSession? GetTunnel(Guid tunnelId) => _tunnels.GetValueOrDefault(tunnelId);

        public Task<VpnTunnelSession> StartTunnelAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default)
        {
            StartedCount++;
            LastPort++;
            var session = new VpnTunnelSession(Guid.NewGuid(), vpnProfile.Id, LastPort, 9001, $"/tmp/fake-{Guid.NewGuid():N}.json", DateTimeOffset.UtcNow);
            _tunnels[session.TunnelId] = session;
            return Task.FromResult(session);
        }

        public Task<bool> StopTunnelAsync(Guid tunnelId, CancellationToken cancellationToken = default)
        {
            if (_tunnels.Remove(tunnelId))
            {
                StoppedCount++;
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }

        public Task StopAllAsync(CancellationToken cancellationToken = default)
        {
            StoppedCount += _tunnels.Count;
            _tunnels.Clear();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeVpnChecker(
        bool online,
        string? ip = null,
        string? cc = null,
        string? tz = null,
        string? locale = null,
        string? error = null) : IVpnCheckerService
    {
        public Task<VpnCheckResult> CheckTunnelPortAsync(int localPort, CancellationToken cancellationToken = default) =>
            Task.FromResult(new VpnCheckResult(online, online ? 42 : null, ip, cc, tz, locale, error, DateTimeOffset.UtcNow));

        public Task<VpnCheckResult> CheckVpnProfileAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default) =>
            CheckTunnelPortAsync(19000, cancellationToken);

        public Task<VpnCheckResult> CheckVpnAsync(Guid vpnProfileId, CancellationToken cancellationToken = default) =>
            CheckTunnelPortAsync(19000, cancellationToken);
    }

    private sealed class RecordingBrowserStarter(Action<IReadOnlyList<string>> onStart) : IBrowserProcessStarter
    {
        public int StartCount { get; private set; }
        public IBrowserProcessHandle Start(string executablePath, IReadOnlyList<string> arguments)
        {
            StartCount++;
            onStart(arguments);
            return new FakeProcessHandle(7777);
        }
    }

    private sealed class FakeCdpClient(Action<CdpEmulationOverrides> onApply) : ICdpClient
    {
        public bool IsConnected { get; private set; }
        public Task<CdpVersionInfo> WaitForEndpointAsync(int remoteDebuggingPort, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CdpVersionInfo("Chrome/130.0.0.0", $"ws://127.0.0.1:{remoteDebuggingPort}/devtools/browser/fake"));
        public Task ConnectAsync(string webSocketDebuggerUrl, CancellationToken cancellationToken = default)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }
        public Task<JsonElement> SendCommandAsync(string method, object? parameters = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(JsonDocument.Parse("{}").RootElement.Clone());
        public Task ApplyEmulationOverridesAsync(CdpEmulationOverrides overrides, CancellationToken cancellationToken = default)
        {
            onApply(overrides);
            return Task.CompletedTask;
        }
        public Task ApplyBlockedUrlsAsync(IReadOnlyList<string> patterns, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<int> PurgeMemoryAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task CloseAsync(CancellationToken cancellationToken = default)
        {
            IsConnected = false;
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync()
        {
            IsConnected = false;
            return ValueTask.CompletedTask;
        }
    }
}
