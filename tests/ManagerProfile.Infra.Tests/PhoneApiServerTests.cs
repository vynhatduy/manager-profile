using System.Net;
using System.Text;
using System.Text.Json;
using ManagerProfile.Api;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Phones;
using ManagerProfile.Infrastructure.Launching;
using ManagerProfile.Infrastructure.Phones;
using ManagerProfile.Infrastructure.Proxies;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Infra.Tests;

public sealed class PhoneApiServerTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [Fact]
    public async Task PhoneApi_EndToEnd_AllEndpoints_AndErrorCodes()
    {
        await using var fixture = await PhoneApiFixture.CreateAsync();

        // 1. GET /api/v1/phones/app-catalog
        using var catalogDoc = await fixture.GetJsonAsync("/api/v1/phones/app-catalog");
        Assert.True(catalogDoc.RootElement.GetArrayLength() >= 9);

        // 1b. GET /api/v1/phones/providers (includes Simulated + RedroidDocker + 4 Stage-2 stubs)
        using var providersResp = await fixture.Client.GetAsync("/api/v1/phones/providers");
        Assert.Equal(HttpStatusCode.OK, providersResp.StatusCode);
        using var providersDoc = JsonDocument.Parse(await providersResp.Content.ReadAsStringAsync());
        Assert.Equal(6, providersDoc.RootElement.GetArrayLength());
        var simProvider = providersDoc.RootElement.EnumerateArray()
            .Single(p => p.GetProperty("provider_type").GetString() == "Simulated");
        Assert.True(simProvider.GetProperty("capabilities").GetProperty("supports_screen_stream").GetBoolean());
        var redroidProvider = providersDoc.RootElement.EnumerateArray()
            .Single(p => p.GetProperty("provider_type").GetString() == "RedroidDocker");
        Assert.True(redroidProvider.GetProperty("capabilities").GetProperty("supports_android").GetBoolean());
        Assert.False(redroidProvider.GetProperty("capabilities").GetProperty("supports_ios").GetBoolean());

        // 2. POST /api/v1/phones (blank name -> UUID v4 auto-filled)
        var group = await fixture.Db.Groups.CreateAsync(new ProfileGroup { Name = "API Phone Group" });
        using var createResp = await fixture.PostJsonAsync("/api/v1/phones", new
        {
            os_type = "Android",
            group_id = group.Id,
            seed = 1234,
            notes = "api e2e phone",
            ram_mode = "UltraLowRam",
            bootstrap_apps = new[]
            {
                new { app_id = "chrome", package_id = "com.android.chrome", display_name = "Google Chrome", version_name = "131.0.6778.200", version_code = 677820004, download_url = "https://example.com/chrome.apk" },
            },
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        using var createdDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
        var phoneId = createdDoc.RootElement.GetProperty("id").GetGuid();
        Assert.Equal("UltraLowRam", createdDoc.RootElement.GetProperty("ram_mode").GetString());
        Assert.Equal(1, createdDoc.RootElement.GetProperty("bootstrap_apps").GetArrayLength());
        Assert.True(Guid.TryParse(createdDoc.RootElement.GetProperty("name").GetString(), out _));
        Assert.True(LuhnHelper.IsValidImei(createdDoc.RootElement.GetProperty("device_spec").GetProperty("imei").GetString()));

        // Create second iOS phone for filtering.
        using var createIosResp = await fixture.PostJsonAsync("/api/v1/phones", new
        {
            name = "API iPhone",
            os_type = "iOS",
            seed = 5678,
        });
        Assert.Equal(HttpStatusCode.Created, createIosResp.StatusCode);

        // 3. GET /api/v1/phones filters
        AssertCount(await fixture.GetJsonAsync($"/api/v1/phones?os=Android&groupId={group.Id}&search=api%20e2e"), 1);
        AssertCount(await fixture.GetJsonAsync("/api/v1/phones?os=iOS"), 1);
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.GetAsync("/api/v1/phones?os=BlackBerry")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.GetAsync("/api/v1/phones/not-a-guid")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync($"/api/v1/phones/{Guid.NewGuid()}")).StatusCode);

        // 4. PUT /api/v1/phones/{id}
        using var updateResp = await fixture.PutJsonAsync($"/api/v1/phones/{phoneId}", new
        {
            name = "API Android Updated",
            notes = "updated via put",
        });
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        using var updatedDoc = JsonDocument.Parse(await updateResp.Content.ReadAsStringAsync());
        Assert.Equal("API Android Updated", updatedDoc.RootElement.GetProperty("name").GetString());

        // 5. Start & duplicate start -> 409 Conflict
        using var startResp = await fixture.Client.PostAsync($"/api/v1/phones/{phoneId}/start", null);
        Assert.Equal(HttpStatusCode.OK, startResp.StatusCode);
        using var startDoc = JsonDocument.Parse(await startResp.Content.ReadAsStringAsync());
        Assert.Equal($"sim://127.0.0.1/{phoneId:D}", startDoc.RootElement.GetProperty("control_endpoint").GetString());

        using var duplicateStart = await fixture.Client.PostAsync($"/api/v1/phones/{phoneId}/start", null);
        Assert.Equal(HttpStatusCode.Conflict, duplicateStart.StatusCode);

        // 6. GET /status
        using var statusResp = await fixture.Client.GetAsync($"/api/v1/phones/{phoneId}/status");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        using var statusDoc = JsonDocument.Parse(await statusResp.Content.ReadAsStringAsync());
        Assert.Equal("Running", statusDoc.RootElement.GetProperty("status").GetString());
        Assert.True(statusDoc.RootElement.GetProperty("telemetry").GetProperty("ram_total_mb").GetInt32() > 0);

        // 7. GET /apps & POST /apps/install
        using var installResp = await fixture.PostJsonAsync($"/api/v1/phones/{phoneId}/apps/install", new
        {
            package_id = "com.test.wallet",
            display_name = "Wallet",
            version = "3.0.1",
        });
        Assert.Equal(HttpStatusCode.Created, installResp.StatusCode);

        using var appsDoc = await fixture.GetJsonAsync($"/api/v1/phones/{phoneId}/apps");
        Assert.Contains(appsDoc.RootElement.EnumerateArray(), a => a.GetProperty("package_id").GetString() == "com.test.wallet");

        // 8. POST /input
        using var inputResp = await fixture.PostJsonAsync($"/api/v1/phones/{phoneId}/input", new
        {
            command_type = "Tap",
            x = 200,
            y = 400,
        });
        Assert.Equal(HttpStatusCode.OK, inputResp.StatusCode);

        using var invalidInput = await fixture.PostJsonAsync($"/api/v1/phones/{phoneId}/input", new
        {
            command_type = "Tap",
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidInput.StatusCode);

        // 9. GET /screenshot -> image/png with valid PNG signature
        using var shotResp = await fixture.Client.GetAsync($"/api/v1/phones/{phoneId}/screenshot");
        Assert.Equal(HttpStatusCode.OK, shotResp.StatusCode);
        Assert.Equal("image/png", shotResp.Content.Headers.ContentType?.MediaType);
        var pngBytes = await shotResp.Content.ReadAsByteArrayAsync();
        Assert.True(pngBytes.Length > 200);
        Assert.True(pngBytes.AsSpan(0, 8).SequenceEqual(PngSignature));

        // 10. POST /reboot
        using var rebootResp = await fixture.Client.PostAsync($"/api/v1/phones/{phoneId}/reboot", null);
        Assert.Equal(HttpStatusCode.OK, rebootResp.StatusCode);

        // 11. DELETE running phone without force -> 409; with ?force=true -> 204
        using var deleteBlocked = await fixture.Client.DeleteAsync($"/api/v1/phones/{phoneId}");
        Assert.Equal(HttpStatusCode.Conflict, deleteBlocked.StatusCode);

        using var deleteForced = await fixture.Client.DeleteAsync($"/api/v1/phones/{phoneId}?force=true");
        Assert.Equal(HttpStatusCode.NoContent, deleteForced.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync($"/api/v1/phones/{phoneId}")).StatusCode);

        // 12. Stage 2 stub provider -> 501 Not Implemented with Vietnamese message
        using var stubCreate = await fixture.PostJsonAsync("/api/v1/phones", new
        {
            name = "Stub ADB Phone",
            os_type = "Android",
            provider_id = BuiltInPhoneProviders.LocalAdbBoxId,
        });
        Assert.Equal(HttpStatusCode.Created, stubCreate.StatusCode);
        using var stubDoc = JsonDocument.Parse(await stubCreate.Content.ReadAsStringAsync());
        var stubId = stubDoc.RootElement.GetProperty("id").GetGuid();

        using var stubStart = await fixture.Client.PostAsync($"/api/v1/phones/{stubId}/start", null);
        Assert.Equal(HttpStatusCode.NotImplemented, stubStart.StatusCode);
        using var stubError = JsonDocument.Parse(await stubStart.Content.ReadAsStringAsync());
        Assert.Equal(BuiltInPhoneProviders.Stage2NotEnabledMessage, stubError.RootElement.GetProperty("message").GetString());
    }

    private static void AssertCount(JsonDocument doc, int expected)
    {
        using (doc)
        {
            Assert.Equal(expected, doc.RootElement.GetArrayLength());
        }
    }

    private sealed class PhoneApiFixture : IAsyncDisposable
    {
        private readonly string _profilesRoot;
        private readonly LocalProxyBridge _proxyBridge;
        private readonly ChromiumLauncher _launcher;

        public SqliteTestDatabase Db { get; }
        public PhoneManagerService PhoneManager { get; }
        public LocalApiServer Server { get; }
        public HttpClient Client { get; }

        private PhoneApiFixture(
            SqliteTestDatabase db,
            string profilesRoot,
            LocalProxyBridge proxyBridge,
            ChromiumLauncher launcher,
            PhoneManagerService phoneManager,
            LocalApiServer server,
            HttpClient client)
        {
            Db = db;
            _profilesRoot = profilesRoot;
            _proxyBridge = proxyBridge;
            _launcher = launcher;
            PhoneManager = phoneManager;
            Server = server;
            Client = client;
        }

        public static async Task<PhoneApiFixture> CreateAsync()
        {
            var db = new SqliteTestDatabase();
            await db.InitializeAsync();

            var profilesRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"phone-api-{Guid.NewGuid():N}");
            Directory.CreateDirectory(profilesRoot);
            var pathProvider = new ProfileStoragePathProvider(profilesRoot);
            var storage = new ProfileStorageService(pathProvider, db.Profiles, db.Extensions);
            var proxyBridge = new LocalProxyBridge();
            var launcher = new ChromiumLauncher(proxyBridge);
            var specGenerator = new MobileDeviceSpecGenerator();
            IPhoneProvider[] providers = [new SimulatedPhoneProvider(pathProvider), .. Stage2StubPhoneProvider.CreateAll()];
            var phoneManager = new PhoneManagerService(
                db.PhoneProviders,
                db.PhoneProfiles,
                db.Proxies,
                db.Groups,
                db.Tags,
                pathProvider,
                specGenerator,
                providers);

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
                PhoneProviders = db.PhoneProviders,
                PhoneProfiles = db.PhoneProfiles,
                PhoneManager = phoneManager,
                MobileDeviceSpecGenerator = specGenerator,
                PhoneAppCatalog = new PhoneAppCatalogService(db.Settings),
            }, new LocalApiOptions { Port = 0 });

            var url = await server.StartAsync();
            var client = new HttpClient { BaseAddress = new Uri(url) };
            return new PhoneApiFixture(db, profilesRoot, proxyBridge, launcher, phoneManager, server, client);
        }

        public async Task<JsonDocument> GetJsonAsync(string url)
        {
            using var resp = await Client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            return JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        }

        public Task<HttpResponseMessage> PostJsonAsync(string url, object payload) =>
            Client.PostAsync(url, new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"));

        public Task<HttpResponseMessage> PutJsonAsync(string url, object payload) =>
            Client.PutAsync(url, new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"));

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Server.DisposeAsync();
            await PhoneManager.StopAllAsync();
            await _launcher.DisposeAsync();
            await _proxyBridge.DisposeAsync();
            await Db.DisposeAsync();
            if (Directory.Exists(_profilesRoot))
            {
                Directory.Delete(_profilesRoot, recursive: true);
            }
        }
    }
}
