using System.Net;
using System.Text;
using System.Text.Json;
using ManagerProfile.Api;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;
using ManagerProfile.Core.Security;
using ManagerProfile.Core.Vpn;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Launching;
using ManagerProfile.Infrastructure.Phones;
using ManagerProfile.Infrastructure.Proxies;
using ManagerProfile.Infrastructure.Storage;
using ManagerProfile.Infrastructure.Vpn;

namespace ManagerProfile.Infra.Tests;

public sealed class PhoneVpnIntegrationTests
{
    private static readonly string SamplePrivKey = Convert.ToBase64String(Enumerable.Range(10, 32).Select(i => (byte)i).ToArray());
    private static readonly string SamplePubKey = Convert.ToBase64String(Enumerable.Range(42, 32).Select(i => (byte)i).ToArray());

    private static string SampleWgConf => $"""
        [Interface]
        PrivateKey = {SamplePrivKey}
        Address = 172.16.0.2/32
        DNS = 1.1.1.1

        [Peer]
        PublicKey = {SamplePubKey}
        Endpoint = 162.159.192.1:2408
        """;

    [Fact]
    public async Task V011ToV012Migration_BackfillsProxyNetworkMode_DefaultsSimFalse_AndRoundTripsVpnFields()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"v12-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var dbPath = Path.Combine(tempDir, "upgrade-v12.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            var v11 = DatabaseMigrator.DefaultMigrations().Where(m => m.Version <= 11).ToArray();
            await new DatabaseMigrator(factory, v11).InitializeAsync();
            Assert.Equal(11, await new DatabaseMigrator(factory, v11).GetCurrentSchemaVersionAsync());

            var proxyRepo = new SqliteProxyRepository(factory);
            var proxy = await proxyRepo.CreateAsync(new ProxyServer
            {
                Name = "Legacy Proxy",
                ProxyType = ProxyType.Http,
                Host = "10.0.0.10",
                Port = 8080,
            });

            var specJson = new MobileDeviceSpecGenerator().Generate(PhoneOsType.Android, seed: 42).ToJson();
            var nowIso = SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow);
            var phoneWithProxyId = Guid.NewGuid();
            var phoneDirectId = Guid.NewGuid();

            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var insertCmd = conn.CreateCommand();
                insertCmd.CommandText = """
                    INSERT INTO PhoneProfiles (
                        Id, Name, OsType, ProviderId, ProxyId, DataDirectory, DeviceSpecJson, Status, CreatedAtUtc, UpdatedAtUtc
                    ) VALUES
                    ($p1, 'Legacy Proxy Phone', 'Android', $prov, $proxyId, '/tmp/p1', $spec, 'Stopped', $now, $now),
                    ($p2, 'Legacy Direct Phone', 'Android', $prov, NULL, '/tmp/p2', $spec, 'Stopped', $now, $now);
                    """;
                insertCmd.Parameters.AddWithValue("$p1", phoneWithProxyId.ToString("D"));
                insertCmd.Parameters.AddWithValue("$p2", phoneDirectId.ToString("D"));
                insertCmd.Parameters.AddWithValue("$prov", BuiltInPhoneProviders.SimulatedId.ToString("D"));
                insertCmd.Parameters.AddWithValue("$proxyId", proxy.Id.ToString("D"));
                insertCmd.Parameters.AddWithValue("$spec", specJson);
                insertCmd.Parameters.AddWithValue("$now", nowIso);
                await insertCmd.ExecuteNonQueryAsync();
            }

            // Upgrade V011 -> V012
            var fullMigrator = new DatabaseMigrator(factory);
            await fullMigrator.InitializeAsync();
            Assert.Equal(12, await fullMigrator.GetCurrentSchemaVersionAsync());
            Assert.Equal("12", await new SqliteAppSettingsRepository(factory).GetAsync("app.schema_version"));

            var phoneRepo = new SqlitePhoneProfileRepository(factory);
            var migratedProxyPhone = await phoneRepo.GetByIdAsync(phoneWithProxyId);
            var migratedDirectPhone = await phoneRepo.GetByIdAsync(phoneDirectId);

            Assert.NotNull(migratedProxyPhone);
            Assert.Equal(ProfileNetworkMode.Proxy, migratedProxyPhone!.NetworkMode);
            Assert.Null(migratedProxyPhone.VpnProfileId);
            Assert.False(migratedProxyPhone.UseSimulatedSim);

            Assert.NotNull(migratedDirectPhone);
            Assert.Equal(ProfileNetworkMode.Direct, migratedDirectPhone!.NetworkMode);
            Assert.Null(migratedDirectPhone.VpnProfileId);
            Assert.False(migratedDirectPhone.UseSimulatedSim);

            // Round-trip VPN + UseSimulatedSim = true using encrypted IVpnProfileRepository
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var vpnRepo = new SqliteVpnProfileRepository(factory, protector);
            var vpn = await vpnRepo.CreateAsync(new VpnProfile
            {
                Name = "SG WireGuard",
                Protocol = VpnProtocolType.WireGuard,
                RawConfigOrUri = SampleWgConf,
                ServerAddress = "162.159.192.1",
                ServerPort = 2408,
                CountryCode = "SG",
                Timezone = "Asia/Singapore",
                Locale = "en-SG",
                Status = VpnStatus.Live,
            });

            var vpnPhone = await phoneRepo.CreateAsync(new PhoneProfile
            {
                Name = "VPN Phone",
                OsType = PhoneOsType.Android,
                ProviderId = BuiltInPhoneProviders.SimulatedId,
                NetworkMode = ProfileNetworkMode.Vpn,
                VpnProfileId = vpn.Id,
                UseSimulatedSim = true,
                DataDirectory = "/tmp/p-vpn",
                DeviceSpec = new MobileDeviceSpecGenerator().Generate(PhoneOsType.Android, seed: 99),
            });

            var loadedVpnPhone = await phoneRepo.GetByIdAsync(vpnPhone.Id);
            Assert.NotNull(loadedVpnPhone);
            Assert.Equal(ProfileNetworkMode.Vpn, loadedVpnPhone!.NetworkMode);
            Assert.Equal(vpn.Id, loadedVpnPhone.VpnProfileId);
            Assert.True(loadedVpnPhone.UseSimulatedSim);

            // Verify raw VPN config stays encrypted enc:v1: in SQLite
            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var readCmd = conn.CreateCommand();
                readCmd.CommandText = "SELECT RawConfigOrUri FROM VpnProfiles WHERE Id = $id;";
                readCmd.Parameters.AddWithValue("$id", vpn.Id.ToString("D"));
                var rawDb = (string?)await readCmd.ExecuteScalarAsync();
                Assert.NotNull(rawDb);
                Assert.StartsWith(ISecretProtector.EncryptedPrefix, rawDb!, StringComparison.Ordinal);
            }

            // Usage counts include both Browser Profiles and Cloud Phones
            var profileRepo = new SqliteProfileRepository(factory);
            await profileRepo.CreateAsync(new Profile
            {
                Name = "Browser VPN",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = "/tmp/b-vpn",
                NetworkMode = ProfileNetworkMode.Vpn,
                VpnProfileId = vpn.Id,
            });
            var counts = await vpnRepo.GetUsageCountsAsync();
            Assert.Equal(2, counts[vpn.Id]);

            // Deleting VPN used by a Running Cloud Phone is blocked
            loadedVpnPhone.Status = PhoneStatus.Running;
            await phoneRepo.UpdateAsync(loadedVpnPhone);
            var blockEx = await Assert.ThrowsAsync<InvalidOperationException>(() => vpnRepo.DeleteAsync(vpn.Id));
            Assert.Contains("Cloud Phone đang chạy", blockEx.Message, StringComparison.Ordinal);

            // Stopping Cloud Phone allows VPN delete and cleanly detaches PhoneProfile
            loadedVpnPhone.Status = PhoneStatus.Stopped;
            await phoneRepo.UpdateAsync(loadedVpnPhone);
            Assert.True(await vpnRepo.DeleteAsync(vpn.Id));

            var detachedPhone = await phoneRepo.GetByIdAsync(vpnPhone.Id);
            Assert.NotNull(detachedPhone);
            Assert.Null(detachedPhone!.VpnProfileId);
            Assert.Equal(ProfileNetworkMode.Direct, detachedPhone.NetworkMode);
        }
        finally
        {
            factory.ClearPools();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SingBoxConfigGenerator_AndProbeAddress_SupportDockerListenAddresses_AndValidateIp()
    {
        var generator = new SingBoxConfigGenerator();
        var vpn = new VpnProfile
        {
            Name = "WG Test",
            Protocol = VpnProtocolType.WireGuard,
            RawConfigOrUri = SampleWgConf,
            ServerAddress = "162.159.192.1",
            ServerPort = 2408,
        };

        using (var defaultDoc = JsonDocument.Parse(generator.GenerateJson(vpn, 18900)))
        {
            Assert.Equal("127.0.0.1", defaultDoc.RootElement.GetProperty("inbounds")[0].GetProperty("listen").GetString());
        }

        using (var bridgeDoc = JsonDocument.Parse(generator.GenerateJson(vpn, 18901, "172.17.0.1")))
        {
            Assert.Equal("172.17.0.1", bridgeDoc.RootElement.GetProperty("inbounds")[0].GetProperty("listen").GetString());
        }

        using (var anyDoc = JsonDocument.Parse(generator.GenerateJson(vpn, 18902, "0.0.0.0")))
        {
            Assert.Equal("0.0.0.0", anyDoc.RootElement.GetProperty("inbounds")[0].GetProperty("listen").GetString());
        }

        Assert.Throws<ArgumentException>(() => generator.GenerateJson(vpn, 18903, "not-an-ip"));
        Assert.Equal("127.0.0.1", VpnNetworkLabelFormatter.ResolveProbeAddress("0.0.0.0"));
        Assert.Equal("172.17.0.1", VpnNetworkLabelFormatter.ResolveProbeAddress("172.17.0.1"));

        var session = new VpnTunnelSession(Guid.NewGuid(), vpn.Id, 18902, 1234, "/tmp/sb.json", DateTimeOffset.UtcNow, "0.0.0.0");
        Assert.Equal("http://127.0.0.1:18902", session.LocalProxyUrl);
    }

    [Fact]
    public async Task PhoneManagerService_RedroidVpn_EnforcesKillSwitch_InjectsBridgeProxy_ControlsSimProps_AndCleansTunnel()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"phone-vpn-redroid-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "redroid-vpn.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var vpnRepo = new SqliteVpnProfileRepository(factory, protector);
            var phoneProviders = new SqlitePhoneProviderRepository(factory);
            var phoneRepo = new SqlitePhoneProfileRepository(factory);
            var proxyRepo = new SqliteProxyRepository(factory, protector);
            var groupRepo = new SqliteGroupRepository(factory);
            var tagRepo = new SqliteTagRepository(factory);
            var pathProvider = new ProfileStoragePathProvider(Path.Combine(tempDir, "profiles"));

            var vpn = await vpnRepo.CreateAsync(new VpnProfile
            {
                Name = "US WARP",
                Protocol = VpnProtocolType.WireGuard,
                RawConfigOrUri = SampleWgConf,
                ServerAddress = "162.159.192.1",
                ServerPort = 2408,
                CountryCode = "US",
                Timezone = "America/New_York",
                Locale = "en-US",
                Status = VpnStatus.Unknown,
            });

            var recordedDockerCommands = new List<string>();
            var runner = new FakeCommandRunner((_, args) =>
            {
                recordedDockerCommands.Add(string.Join(' ', args));
                if (args[0] == "exec" && args.Contains("sys.boot_completed"))
                    return OkText("1");
                if (args[0] == "stats")
                    return OkText("12.0%|800MiB / 2GiB");
                if (args[0] == "exec" && args.Contains("battery"))
                    return OkText("level: 95\nstatus: 2");
                return OkText("ok");
            });

            var redroidProvider = new RedroidDockerPhoneProvider(
                pathProvider,
                runner,
                phoneProviders,
                isLinuxPredicate: () => true,
                binderExistsPredicate: () => true,
                isPortAvailablePredicate: _ => true,
                bootPollInterval: TimeSpan.FromMilliseconds(1));

            var fakeTunnel = new RecordingTunnelManager(port: 19455);
            var fakeChecker = new ConfigurableVpnChecker { NextResult = new VpnCheckResult(false, null, null, null, null, null, "tunnel timeout", DateTimeOffset.UtcNow) };

            var manager = new PhoneManagerService(
                phoneProviders,
                phoneRepo,
                proxyRepo,
                groupRepo,
                tagRepo,
                pathProvider,
                new MobileDeviceSpecGenerator(),
                [new SimulatedPhoneProvider(pathProvider), redroidProvider],
                vpnProfileRepository: vpnRepo,
                vpnTunnelManager: fakeTunnel,
                vpnChecker: fakeChecker,
                dockerBridgeAddressResolver: () => "172.17.0.1");

            var phone = await manager.CreateAsync(new CreatePhoneProfileRequest
            {
                Name = "Redroid VPN Clean",
                OsType = PhoneOsType.Android,
                ProviderId = BuiltInPhoneProviders.RedroidDockerId,
                NetworkMode = ProfileNetworkMode.Vpn,
                VpnProfileId = vpn.Id,
                UseSimulatedSim = false,
            });

            // 1. Kill-Switch Fail-Closed: dead VPN stops tunnel and blocks docker run
            var ksEx = await Assert.ThrowsAsync<VpnUnreachableException>(() => manager.StartAsync(phone.Id));
            Assert.Contains("Đã chặn mở Cloud Phone", ksEx.Message, StringComparison.Ordinal);
            Assert.Equal("172.17.0.1", fakeTunnel.LastListenAddress);
            Assert.Equal("172.17.0.1", fakeChecker.LastListenAddress);
            Assert.Equal(1, fakeTunnel.StoppedCount);
            Assert.DoesNotContain(recordedDockerCommands, c => c.StartsWith("run -d", StringComparison.Ordinal));
            Assert.Equal(VpnStatus.Dead, (await vpnRepo.GetByIdAsync(vpn.Id))!.Status);

            // 2. Live VPN starts tunnel -> injects host.docker.internal:19455, omits SIM props, syncs GeoIP, telemetry shows VPN [WG - US]
            fakeChecker.NextResult = new VpnCheckResult(true, 45, "104.28.1.2", "US", "America/New_York", "en-US", null, DateTimeOffset.UtcNow);
            var session = await manager.StartAsync(phone.Id);
            Assert.Equal(PhoneStatus.Running, session.Status);
            Assert.Equal(19455, session.ProxyLocalPort);

            var runCmd = Assert.Single(recordedDockerCommands, c => c.StartsWith("run -d", StringComparison.Ordinal));
            Assert.DoesNotContain("gsm.sim.operator.", runCmd, StringComparison.Ordinal);
            Assert.DoesNotContain("gsm.sim.state=READY", runCmd, StringComparison.Ordinal);
            Assert.Contains(recordedDockerCommands, c => c.Contains("settings put global http_proxy host.docker.internal:19455", StringComparison.Ordinal));
            Assert.Contains(recordedDockerCommands, c => c.Contains("setprop persist.sys.timezone America/New_York", StringComparison.Ordinal));
            Assert.Contains(recordedDockerCommands, c => c.Contains("setprop persist.sys.locale en-US", StringComparison.Ordinal));

            var telemetry = await manager.GetTelemetryAsync(phone.Id);
            Assert.NotNull(telemetry);
            Assert.Equal("VPN [WG - US]", telemetry!.NetworkType);

            // 3. StopAsync tears down sing-box tunnel cleanly
            await manager.StopAsync(phone.Id);
            Assert.Equal(2, fakeTunnel.StoppedCount);

            // 4. Simulated SIM opt-in emits gsm.sim.operator.* props
            recordedDockerCommands.Clear();
            await manager.UpdateAsync(phone.Id, new UpdatePhoneProfileRequest { UseSimulatedSim = true });
            await manager.StartAsync(phone.Id);
            var simRunCmd = Assert.Single(recordedDockerCommands, c => c.StartsWith("run -d", StringComparison.Ordinal));
            Assert.Contains("gsm.sim.state=READY", simRunCmd, StringComparison.Ordinal);
            Assert.Contains("gsm.sim.operator.alpha=", simRunCmd, StringComparison.Ordinal);
            Assert.Contains("gsm.sim.operator.numeric=", simRunCmd, StringComparison.Ordinal);

            // 5. StopAllAsync tears down tunnel cleanly
            await manager.StopAllAsync();
            Assert.Equal(3, fakeTunnel.StoppedCount);

            // 6. SimulatedPhoneProvider reflects VPN [Protocol - CC] in endpoint & telemetry
            var simPhone = await manager.CreateAsync(new CreatePhoneProfileRequest
            {
                Name = "Sim VPN Phone",
                OsType = PhoneOsType.Android,
                ProviderId = BuiltInPhoneProviders.SimulatedId,
                NetworkMode = ProfileNetworkMode.Vpn,
                VpnProfileId = vpn.Id,
            });
            var simSession = await manager.StartAsync(simPhone.Id);
            Assert.Equal("127.0.0.1", fakeTunnel.LastListenAddress);
            Assert.Contains("network=vpn", simSession.ControlEndpoint, StringComparison.Ordinal);
            var simTel = await manager.GetTelemetryAsync(simPhone.Id);
            Assert.Equal("VPN [WG - US]", simTel!.NetworkType);
            await manager.StopAsync(simPhone.Id);
            Assert.Equal(4, fakeTunnel.StoppedCount);
        }
        finally
        {
            factory.ClearPools();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PhoneApi_SupportsNetworkMode_VpnProfileId_UseSimulatedSim_AndKillSwitch502()
    {
        var db = new SqliteTestDatabase();
        await db.InitializeAsync();
        var profilesRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"phone-vpn-api-{Guid.NewGuid():N}");
        Directory.CreateDirectory(profilesRoot);
        var pathProvider = new ProfileStoragePathProvider(profilesRoot);
        var storage = new ProfileStorageService(pathProvider, db.Profiles, db.Extensions);
        var proxyBridge = new LocalProxyBridge();
        var launcher = new ChromiumLauncher(proxyBridge);
        var specGenerator = new MobileDeviceSpecGenerator();
        var tunnel = new RecordingTunnelManager(port: 19666);
        var checker = new ConfigurableVpnChecker();
        var vpnRepo = new SqliteVpnProfileRepository(db.ConnectionFactory);
        var vpn = await vpnRepo.CreateAsync(new VpnProfile
        {
            Name = "API SG VPN",
            Protocol = VpnProtocolType.Vless,
            RawConfigOrUri = "vless://11111111-1111-1111-1111-111111111111@sg.example.com:443?security=tls#SG",
            ServerAddress = "sg.example.com",
            ServerPort = 443,
            CountryCode = "SG",
            Status = VpnStatus.Live,
        });

        var phoneManager = new PhoneManagerService(
            db.PhoneProviders,
            db.PhoneProfiles,
            db.Proxies,
            db.Groups,
            db.Tags,
            pathProvider,
            specGenerator,
            [new SimulatedPhoneProvider(pathProvider)],
            vpnProfileRepository: vpnRepo,
            vpnTunnelManager: tunnel,
            vpnChecker: checker);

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
            VpnProfiles = vpnRepo,
            PhoneProviders = db.PhoneProviders,
            PhoneProfiles = db.PhoneProfiles,
            PhoneManager = phoneManager,
            MobileDeviceSpecGenerator = specGenerator,
        }, new LocalApiOptions { Port = 0 });

        try
        {
            var url = await server.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(url) };

            // Missing vpn_profile_id -> 400
            using var badResp = await client.PostAsync(
                "/api/v1/phones",
                new StringContent(JsonSerializer.Serialize(new { name = "Bad VPN", os_type = "Android", network_mode = "vpn" }), Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);

            // Create VPN phone with use_simulated_sim = false
            using var createResp = await client.PostAsync(
                "/api/v1/phones",
                new StringContent(JsonSerializer.Serialize(new
                {
                    name = "API VPN Phone",
                    os_type = "Android",
                    network_mode = "vpn",
                    vpn_profile_id = vpn.Id,
                    use_simulated_sim = false,
                }), Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
            using var createdDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
            var phoneId = createdDoc.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("vpn", createdDoc.RootElement.GetProperty("network_mode").GetString());
            Assert.Equal(vpn.Id, createdDoc.RootElement.GetProperty("vpn_profile_id").GetGuid());
            Assert.False(createdDoc.RootElement.GetProperty("use_simulated_sim").GetBoolean());

            // PUT updates use_simulated_sim = true
            using var updateResp = await client.PutAsync(
                $"/api/v1/phones/{phoneId}",
                new StringContent(JsonSerializer.Serialize(new { use_simulated_sim = true }), Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
            using var updatedDoc = JsonDocument.Parse(await updateResp.Content.ReadAsStringAsync());
            Assert.True(updatedDoc.RootElement.GetProperty("use_simulated_sim").GetBoolean());

            // Start fails with 502 vpn_unreachable when Kill-Switch fails
            checker.NextResult = new VpnCheckResult(false, null, null, null, null, null, "dead tunnel", DateTimeOffset.UtcNow);
            using var failStart = await client.PostAsync($"/api/v1/phones/{phoneId}/start", null);
            Assert.Equal(HttpStatusCode.BadGateway, failStart.StatusCode);
            using var errDoc = JsonDocument.Parse(await failStart.Content.ReadAsStringAsync());
            Assert.Equal("vpn_unreachable", errDoc.RootElement.GetProperty("error_code").GetString());
        }
        finally
        {
            await server.DisposeAsync();
            await phoneManager.StopAllAsync();
            await launcher.DisposeAsync();
            await proxyBridge.DisposeAsync();
            await db.DisposeAsync();
            if (Directory.Exists(profilesRoot)) Directory.Delete(profilesRoot, recursive: true);
        }
    }

    private static ExternalCommandResult OkText(string text) =>
        new(0, Encoding.UTF8.GetBytes(text), string.Empty);

    private sealed class FakeCommandRunner(Func<string, IReadOnlyList<string>, ExternalCommandResult> handler) : IExternalCommandRunner
    {
        public Task<ExternalCommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(fileName, arguments));
    }

    private sealed class RecordingTunnelManager(int port) : IVpnTunnelManager
    {
        private readonly Dictionary<Guid, VpnTunnelSession> _sessions = [];
        public string? LastListenAddress { get; private set; }
        public int StoppedCount { get; private set; }

        public IReadOnlyList<VpnTunnelSession> ActiveTunnels => _sessions.Values.ToArray();
        public VpnTunnelSession? GetTunnel(Guid tunnelId) => _sessions.GetValueOrDefault(tunnelId);

        public Task<VpnTunnelSession> StartTunnelAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default) =>
            StartTunnelAsync(vpnProfile, "127.0.0.1", cancellationToken);

        public Task<VpnTunnelSession> StartTunnelAsync(
            VpnProfile vpnProfile,
            string listenAddress,
            CancellationToken cancellationToken = default)
        {
            LastListenAddress = listenAddress;
            var session = new VpnTunnelSession(Guid.NewGuid(), vpnProfile.Id, port, 4321, "/tmp/fake-sb.json", DateTimeOffset.UtcNow, listenAddress);
            _sessions[session.TunnelId] = session;
            return Task.FromResult(session);
        }

        public Task<bool> StopTunnelAsync(Guid tunnelId, CancellationToken cancellationToken = default)
        {
            StoppedCount++;
            return Task.FromResult(_sessions.Remove(tunnelId));
        }

        public Task StopAllAsync(CancellationToken cancellationToken = default)
        {
            StoppedCount += _sessions.Count;
            _sessions.Clear();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ConfigurableVpnChecker : IVpnCheckerService
    {
        public string? LastListenAddress { get; private set; }
        public VpnCheckResult NextResult { get; set; } = new(true, 40, "1.1.1.1", "US", "America/New_York", "en-US", null, DateTimeOffset.UtcNow);

        public Task<VpnCheckResult> CheckTunnelPortAsync(int localPort, CancellationToken cancellationToken = default) =>
            CheckTunnelPortAsync(localPort, "127.0.0.1", cancellationToken);

        public Task<VpnCheckResult> CheckTunnelPortAsync(int localPort, string listenAddress, CancellationToken cancellationToken = default)
        {
            LastListenAddress = listenAddress;
            return Task.FromResult(NextResult);
        }

        public Task<VpnCheckResult> CheckVpnProfileAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default) =>
            Task.FromResult(NextResult);

        public Task<VpnCheckResult> CheckVpnAsync(Guid vpnProfileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(NextResult);
    }
}
