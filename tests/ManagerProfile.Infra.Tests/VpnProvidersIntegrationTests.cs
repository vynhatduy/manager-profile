using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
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
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Launching;
using ManagerProfile.Infrastructure.Proxies;
using ManagerProfile.Infrastructure.Storage;
using ManagerProfile.Infrastructure.Vpn;

namespace ManagerProfile.Infra.Tests;

public sealed class VpnProvidersIntegrationTests
{
    private static readonly string SamplePrivKey = Convert.ToBase64String(Enumerable.Range(11, 32).Select(i => (byte)i).ToArray());
    private static readonly string SamplePubKey = Convert.ToBase64String(Enumerable.Range(43, 32).Select(i => (byte)i).ToArray());

    private static string BuildSampleWarpJson(string deviceId = "warp-dev-01", string clientIdB64 = "AQID") => $$"""
        {
          "id": "{{deviceId}}",
          "token": "warp-secret-token-xyz",
          "config": {
            "client_id": "{{clientIdB64}}",
            "peers": [
              {
                "public_key": "{{SamplePubKey}}",
                "endpoint": {
                  "v4": "162.159.192.6:0",
                  "host": "engage.cloudflareclient.com:2408"
                }
              }
            ],
            "interface": {
              "addresses": {
                "v4": "172.16.0.2",
                "v6": "2606:4700:110:8bd5::2"
              }
            }
          }
        }
        """;

    [Fact]
    public async Task V010ToV011Migration_PreservesVpnProfiles_AndCreatesVpnProvidersTable()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "mig-v11.db")));
        try
        {
            var v10 = DatabaseMigrator.DefaultMigrations().Where(m => m.Version <= 10).ToArray();
            await new DatabaseMigrator(factory, v10).InitializeAsync();
            Assert.Equal(10, await new DatabaseMigrator(factory, v10).GetCurrentSchemaVersionAsync());

            var legacyVpnId = Guid.NewGuid();
            var now = SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow);
            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO VpnProfiles (Id, Name, Protocol, RawConfigOrUri, ServerAddress, ServerPort, Status, CreatedAtUtc, UpdatedAtUtc)
                    VALUES ($id, 'Legacy V10 VPN', 'Trojan', 'trojan://p@h:443#n', 'h', 443, 'Unknown', $now, $now);
                    """;
                cmd.Parameters.AddWithValue("$id", legacyVpnId.ToString("D"));
                cmd.Parameters.AddWithValue("$now", now);
                await cmd.ExecuteNonQueryAsync();
            }

            var full = new DatabaseMigrator(factory);
            await full.InitializeAsync();
            Assert.Equal(11, await full.GetCurrentSchemaVersionAsync());

            var settings = new SqliteAppSettingsRepository(factory);
            Assert.Equal("11", await settings.GetAsync("app.schema_version"));

            var loaded = await new SqliteVpnProfileRepository(factory).GetByIdAsync(legacyVpnId);
            Assert.NotNull(loaded);
            Assert.Equal("Legacy V10 VPN", loaded!.Name);
            Assert.Null(loaded.ProviderId);
            Assert.Null(loaded.ExternalId);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task SqliteVpnProviderRepository_EncryptsSubscriptionUrlAndToken()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "prov-repo.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var repo = new SqliteVpnProviderRepository(factory, protector);

            var secretUrl = "https://panel.example.com/sub/secret-token-999";
            var secretToken = "bearer-super-secret-888";
            var created = await repo.CreateAsync(new VpnProvider
            {
                Name = "My 3X-UI",
                ProviderType = VpnProviderType.SubscriptionUrl,
                SubscriptionUrl = secretUrl,
                ApiKeyOrToken = secretToken,
                AutoSyncEnabled = true,
            });

            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT SubscriptionUrl, ApiKeyOrToken FROM VpnProviders WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", created.Id.ToString("D"));
                await using var reader = await cmd.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                var dbSub = reader.GetString(0);
                var dbTok = reader.GetString(1);
                Assert.StartsWith(ISecretProtector.EncryptedPrefix, dbSub, StringComparison.Ordinal);
                Assert.StartsWith(ISecretProtector.EncryptedPrefix, dbTok, StringComparison.Ordinal);
                Assert.DoesNotContain("secret-token-999", dbSub, StringComparison.Ordinal);
                Assert.DoesNotContain("super-secret-888", dbTok, StringComparison.Ordinal);
            }

            var loaded = await repo.GetByIdAsync(created.Id);
            Assert.NotNull(loaded);
            Assert.Equal(secretUrl, loaded!.SubscriptionUrl);
            Assert.Equal(secretToken, loaded.ApiKeyOrToken);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task CloudflareWarpProvisioner_RegistersDevice_AppliesLicense_AndStoresEncryptedWireGuardConf()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "warp.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var settings = new SqliteAppSettingsRepository(factory, protector);
            var vpnRepo = new SqliteVpnProfileRepository(factory, protector);

            await settings.SetAsync(VpnSafetySettings.WarpApiUrlSettingKey, "https://warp.mock/v0a2158/reg");

            var licenseCalled = false;
            var authHeaderReceived = string.Empty;
            using var http = new HttpClient(new RoutingHandler(req =>
            {
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/v0a2158/reg")
                {
                    return JsonResponse(HttpStatusCode.OK, BuildSampleWarpJson("dev-abc", Convert.ToBase64String([7, 8, 9])));
                }

                if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath == "/v0a2158/reg/dev-abc/account")
                {
                    licenseCalled = true;
                    authHeaderReceived = req.Headers.Authorization?.ToString() ?? string.Empty;
                    return JsonResponse(HttpStatusCode.OK, """{"account_type":"plus"}""");
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));

            var provisioner = new CloudflareWarpProvisioner(http, settings, vpnRepo);
            var result = await provisioner.ProvisionAsync(licenseKey: "KEY-PLUS-123");

            Assert.True(result.Success, result.ErrorMessage);
            Assert.True(licenseCalled);
            Assert.Equal("Bearer warp-secret-token-xyz", authHeaderReceived);
            Assert.NotNull(result.VpnProfile);
            Assert.Equal(VpnProtocolType.WireGuard, result.VpnProfile!.Protocol);
            Assert.Equal("162.159.192.6", result.VpnProfile.ServerAddress);
            Assert.Equal(2408, result.VpnProfile.ServerPort);

            var parsed = VpnConfigParser.Instance.ParseSingle(result.VpnProfile.RawConfigOrUri);
            Assert.True(parsed.Success, parsed.ErrorMessage);
            Assert.Equal([7, 8, 9], parsed.Config!.WireGuard!.Reserved);
            Assert.Equal(SamplePubKey, parsed.Config.WireGuard.PeerPublicKey);

            // Confirm persisted raw config is encrypted in SQLite.
            await using var conn = await factory.OpenConnectionAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT RawConfigOrUri FROM VpnProfiles WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", result.VpnProfile.Id.ToString("D"));
            var rawDb = (string)(await cmd.ExecuteScalarAsync())!;
            Assert.StartsWith(ISecretProtector.EncryptedPrefix, rawDb, StringComparison.Ordinal);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task CloudflareWarpProvisioner_EndpointPriority_PrefersV4_FallsBackToHost_ThenDefaultIp()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "warp-ep.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var settings = new SqliteAppSettingsRepository(factory);
            var vpnRepo = new SqliteVpnProfileRepository(factory);
            await settings.SetAsync(VpnSafetySettings.WarpApiUrlSettingKey, "https://warp.mock/v0a2158/reg");

            var step = 0;
            using var http = new HttpClient(new RoutingHandler(_ =>
            {
                step++;
                var endpointJson = step switch
                {
                    1 => """{"v4":"162.159.192.7:0","host":"engage.cloudflareclient.com:2408"}""",
                    2 => """{"v4":"","host":"engage.cloudflareclient.com:2408"}""",
                    _ => """{"v4":"","host":""}""",
                };
                var body = $$"""
                    {
                      "id": "dev-{{step}}",
                      "token": "tok-{{step}}",
                      "config": {
                        "peers": [
                          {
                            "public_key": "{{SamplePubKey}}",
                            "endpoint": {{endpointJson}}
                          }
                        ],
                        "interface": {
                          "addresses": { "v4": "172.16.0.2" }
                        }
                      }
                    }
                    """;
                return JsonResponse(HttpStatusCode.OK, body);
            }));

            var provisioner = new CloudflareWarpProvisioner(http, settings, vpnRepo);

            var r1 = await provisioner.ProvisionAsync("WARP-V4");
            Assert.True(r1.Success, r1.ErrorMessage);
            Assert.Equal("162.159.192.7", r1.VpnProfile!.ServerAddress);
            Assert.Equal(2408, r1.VpnProfile.ServerPort);

            var r2 = await provisioner.ProvisionAsync("WARP-Host");
            Assert.True(r2.Success, r2.ErrorMessage);
            Assert.Equal("engage.cloudflareclient.com", r2.VpnProfile!.ServerAddress);
            Assert.Equal(2408, r2.VpnProfile.ServerPort);

            var r3 = await provisioner.ProvisionAsync("WARP-Default");
            Assert.True(r3.Success, r3.ErrorMessage);
            Assert.Equal("162.159.192.1", r3.VpnProfile!.ServerAddress);
            Assert.Equal(2408, r3.VpnProfile.ServerPort);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task VpnProviderSyncService_SyncsSubscriptionWithoutDuplicates_Mullvad_AndProtonZipWithZipSlipGuard()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "sync.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var settings = new SqliteAppSettingsRepository(factory, protector);
            var providerRepo = new SqliteVpnProviderRepository(factory, protector);
            var vpnRepo = new SqliteVpnProfileRepository(factory, protector);

            var subText = "trojan://pw1@sg.example.com:443#SG-Node\nvless://11111111-2222-3333-4444-555555555555@us.example.com:443?security=tls#US-Node";
            var subBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(subText));
            var useBase64 = true;

            await settings.SetAsync(VpnSafetySettings.MullvadWgApiUrlSettingKey, "https://mullvad.mock/wg/");
            await settings.SetAsync(VpnSafetySettings.MullvadRelaysUrlSettingKey, "https://mullvad.mock/relays/");

            using var http = new HttpClient(new RoutingHandler(req =>
            {
                if (req.RequestUri!.Host == "sub.mock")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(useBase64 ? subBase64 : subText, Encoding.UTF8, "text/plain"),
                    };
                }

                if (req.RequestUri.Host == "mullvad.mock" && req.RequestUri.AbsolutePath == "/wg/")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("10.64.0.5/32,fc00:bbbb::5/128"),
                    };
                }

                if (req.RequestUri.Host == "mullvad.mock" && req.RequestUri.AbsolutePath == "/relays/")
                {
                    return JsonResponse(HttpStatusCode.OK, $$"""
                        {
                          "countries": [
                            {
                              "code": "se",
                              "cities": [
                                {
                                  "relays": [
                                    {
                                      "hostname": "se-sto-wg-001",
                                      "public_key": "{{SamplePubKey}}",
                                      "ipv4_addr_in": "193.138.218.74"
                                    }
                                  ]
                                }
                              ]
                            }
                          ]
                        }
                        """);
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));

            var warp = new CloudflareWarpProvisioner(http, settings, vpnRepo);
            var syncService = new VpnProviderSyncService(http, settings, providerRepo, vpnRepo, warp);

            // 1. Base64 Subscription sync
            var subProvider = await providerRepo.CreateAsync(new VpnProvider
            {
                Name = "Test Sub",
                ProviderType = VpnProviderType.SubscriptionUrl,
                SubscriptionUrl = "https://sub.mock/list",
            });
            var firstSync = await syncService.SyncProviderAsync(subProvider.Id);
            Assert.True(firstSync.Success, firstSync.Summary);
            Assert.Equal(2, firstSync.AddedCount);
            Assert.Equal(0, firstSync.UpdatedCount);

            // 2. Re-sync as plaintext -> updates in place, zero duplicates!
            useBase64 = false;
            var secondSync = await syncService.SyncProviderAsync(subProvider.Id);
            Assert.True(secondSync.Success, secondSync.Summary);
            Assert.Equal(0, secondSync.AddedCount);
            Assert.Equal(2, secondSync.UpdatedCount);
            Assert.Equal(2, (await vpnRepo.GetAllAsync()).Count);

            // 3. Mullvad sync
            var mullvad = await providerRepo.CreateAsync(new VpnProvider
            {
                Name = "My Mullvad",
                ProviderType = VpnProviderType.Mullvad,
                ApiKeyOrToken = "1234 5678 9012 3456",
            });
            var mullvadSync = await syncService.SyncProviderAsync(mullvad.Id);
            Assert.True(mullvadSync.Success, mullvadSync.Summary);
            Assert.Equal(1, mullvadSync.AddedCount);
            var mvVpn = (await vpnRepo.GetAllAsync()).Single(v => v.ExternalId == "se-sto-wg-001");
            Assert.Equal("SE", mvVpn.CountryCode);

            // 4. ProtonVPN valid .zip import
            var validConf = $"""
                [Interface]
                PrivateKey = {SamplePrivKey}
                Address = 10.2.0.2/32
                [Peer]
                PublicKey = {SamplePubKey}
                Endpoint = 185.159.156.1:51820
                """;
            var zipPath = Path.Combine(tempDir, "proton-bundle.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                using (var s1 = zip.CreateEntry("nl-free-01.conf").Open())
                {
                    s1.Write(Encoding.UTF8.GetBytes(validConf));
                }

                using (var s2 = zip.CreateEntry("jp-free-02.conf").Open())
                {
                    s2.Write(Encoding.UTF8.GetBytes(validConf));
                }
            }

            var protonRes = await syncService.ImportProtonVpnFileAsync(zipPath);
            Assert.True(protonRes.Success, protonRes.Summary);
            Assert.Equal(2, protonRes.AddedCount);

            // 5. Zip-Slip attack blocked cleanly!
            var evilZipPath = Path.Combine(tempDir, "evil.zip");
            using (var zip = ZipFile.Open(evilZipPath, ZipArchiveMode.Create))
            {
                using var s = zip.CreateEntry("../../escape.conf").Open();
                s.Write(Encoding.UTF8.GetBytes(validConf));
            }

            var evilRes = await syncService.ImportProtonVpnFileAsync(evilZipPath);
            Assert.False(evilRes.Success);
            Assert.Contains("Zip-Slip", evilRes.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task VpnAutoConfigurator_PrefersLeastUsedLiveVpn_AndFallsBackToCloudflareWarpWhenEmpty()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "autoconf.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var settings = new SqliteAppSettingsRepository(factory);
            var profiles = new SqliteProfileRepository(factory);
            var vpnRepo = new SqliteVpnProfileRepository(factory);

            var warpCalls = 0;
            await settings.SetAsync(VpnSafetySettings.WarpApiUrlSettingKey, "https://warp.mock/v0a2158/reg");
            using var http = new HttpClient(new RoutingHandler(_ =>
            {
                warpCalls++;
                return JsonResponse(HttpStatusCode.OK, BuildSampleWarpJson($"warp-{warpCalls}"));
            }));

            var warp = new CloudflareWarpProvisioner(http, settings, vpnRepo);
            var auto = new VpnAutoConfigurator(vpnRepo, warp);

            // 1. Empty vault -> auto-provisions Cloudflare WARP!
            var first = await auto.AutoConfigureForProfileAsync(preferExistingLive: true, runLiveCheck: false);
            Assert.True(first.Success, first.ErrorMessage);
            Assert.True(first.CreatedNew);
            Assert.Equal(1, warpCalls);
            Assert.Contains("Cloudflare WARP", first.SourceSummary, StringComparison.Ordinal);

            // 2. Two Live VPNs -> picks least-used WITHOUT calling WARP again!
            var vpnA = await vpnRepo.CreateAsync(new VpnProfile
            {
                Name = "Live-A-Busy",
                Protocol = VpnProtocolType.Trojan,
                RawConfigOrUri = "trojan://a@a.example.com:443#A",
                ServerAddress = "a.example.com",
                ServerPort = 443,
                Status = VpnStatus.Live,
                LatencyMs = 20,
            });
            var vpnB = await vpnRepo.CreateAsync(new VpnProfile
            {
                Name = "Live-B-Free",
                Protocol = VpnProtocolType.Trojan,
                RawConfigOrUri = "trojan://b@b.example.com:443#B",
                ServerAddress = "b.example.com",
                ServerPort = 443,
                Status = VpnStatus.Live,
                LatencyMs = 50,
            });

            await profiles.CreateAsync(new Profile
            {
                Name = "P1",
                BrowserEngine = BrowserEngineType.Chrome,
                UserDataDir = "/tmp/p1",
                NetworkMode = ProfileNetworkMode.Vpn,
                VpnProfileId = vpnA.Id,
            });

            var second = await auto.AutoConfigureForProfileAsync(preferExistingLive: true, runLiveCheck: false);
            Assert.True(second.Success);
            Assert.False(second.CreatedNew);
            Assert.Equal(vpnB.Id, second.VpnProfile!.Id);
            Assert.Equal(1, warpCalls); // WARP not invoked!
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task LocalApiServer_VpnTemplates_AutoProvision_AutoConfigure_AndProviders_NeverLeakSecrets()
    {
        var tempDir = CreateTempDir();
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "api-v11.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));
            var profiles = new SqliteProfileRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var tags = new SqliteTagRepository(factory);
            var proxies = new SqliteProxyRepository(factory, protector);
            var vpns = new SqliteVpnProfileRepository(factory, protector);
            var providers = new SqliteVpnProviderRepository(factory, protector);
            var cores = new SqliteBrowserCoreRepository(factory);
            var extensions = new SqliteExtensionRepository(factory);
            var settings = new SqliteAppSettingsRepository(factory, protector);
            var storage = new ProfileStorageService(new ProfileStorageOptions(Path.Combine(tempDir, "profiles")), profiles, extensions);

            await settings.SetAsync(VpnSafetySettings.WarpApiUrlSettingKey, "https://warp.mock/v0a2158/reg");
            using var http = new HttpClient(new RoutingHandler(req =>
            {
                if (req.RequestUri!.Host == "warp.mock")
                {
                    return JsonResponse(HttpStatusCode.OK, BuildSampleWarpJson("api-warp-1"));
                }

                if (req.RequestUri.Host == "sub.mock")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("trojan://secret@sub.example.com:443#Sub-Node"),
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));

            var warp = new CloudflareWarpProvisioner(http, settings, vpns);
            var sync = new VpnProviderSyncService(http, settings, providers, vpns, warp);
            var auto = new VpnAutoConfigurator(vpns, warp);
            await using var bridge = new LocalProxyBridge();
            await using var launcher = new ChromiumLauncher(bridge);

            await using var server = new LocalApiServer(new LocalApiDependencies
            {
                Profiles = profiles,
                Groups = groups,
                Tags = tags,
                Proxies = proxies,
                VpnProfiles = vpns,
                VpnProviders = providers,
                VpnConfigParser = new VpnConfigParser(),
                CloudflareWarpProvisioner = warp,
                VpnProviderSyncService = sync,
                VpnAutoConfigurator = auto,
                BrowserCores = cores,
                Extensions = extensions,
                AppSettings = settings,
                ProfileStorage = storage,
                FingerprintGenerator = new FingerprintGenerator(),
                BrowserLauncher = launcher,
            }, new LocalApiOptions { Port = 0 });

            var baseUrl = await server.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(baseUrl) };

            // 1. GET /api/v1/vpns/templates
            var templatesJson = await client.GetStringAsync("/api/v1/vpns/templates");
            using var tDoc = JsonDocument.Parse(templatesJson);
            Assert.True(tDoc.RootElement.GetArrayLength() >= 6);

            // 2. POST /api/v1/vpns/auto-provision (Cloudflare WARP)
            var provRes = await client.PostAsJsonAsync("/api/v1/vpns/auto-provision", new { provider = "cloudflare_warp" });
            Assert.Equal(HttpStatusCode.Created, provRes.StatusCode);
            var provJson = await provRes.Content.ReadAsStringAsync();
            Assert.DoesNotContain("PrivateKey", provJson, StringComparison.OrdinalIgnoreCase);

            // 3. POST /api/v1/vpns/auto-configure
            var autoRes = await client.PostAsJsonAsync("/api/v1/vpns/auto-configure", new { prefer_existing_live = true, run_live_check = false });
            Assert.Equal(HttpStatusCode.OK, autoRes.StatusCode);

            // 4. Providers CRUD + Sync (never leak SubscriptionUrl or ApiKeyOrToken!)
            var createProvRes = await client.PostAsJsonAsync("/api/v1/vpns/providers", new
            {
                name = "API Sub",
                provider_type = "SubscriptionUrl",
                subscription_url = "https://sub.mock/secret-sub-xyz",
                api_key_or_token = "api-token-secret-777",
            });
            Assert.Equal(HttpStatusCode.Created, createProvRes.StatusCode);
            var createdProvJson = await createProvRes.Content.ReadAsStringAsync();
            Assert.DoesNotContain("secret-sub-xyz", createdProvJson, StringComparison.Ordinal);
            Assert.DoesNotContain("api-token-secret-777", createdProvJson, StringComparison.Ordinal);
            var providerId = JsonDocument.Parse(createdProvJson).RootElement.GetProperty("id").GetGuid();

            var listProvJson = await client.GetStringAsync("/api/v1/vpns/providers");
            Assert.DoesNotContain("secret-sub-xyz", listProvJson, StringComparison.Ordinal);
            Assert.DoesNotContain("api-token-secret-777", listProvJson, StringComparison.Ordinal);
            Assert.Contains("\"has_subscription_url\":true", listProvJson, StringComparison.Ordinal);

            var syncRes = await client.PostAsync($"/api/v1/vpns/providers/{providerId}/sync", null);
            Assert.Equal(HttpStatusCode.OK, syncRes.StatusCode);
            using var syncDoc = JsonDocument.Parse(await syncRes.Content.ReadAsStringAsync());
            Assert.True(syncDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal(1, syncDoc.RootElement.GetProperty("added_count").GetInt32());

            var delRes = await client.DeleteAsync($"/api/v1/vpns/providers/{providerId}");
            Assert.Equal(HttpStatusCode.NoContent, delRes.StatusCode);
        }
        finally
        {
            factory.ClearPools();
            CleanupTempDir(tempDir);
        }
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ManagerProfileVpnProvTests", Guid.NewGuid().ToString("N"));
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

    private sealed class RoutingHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
