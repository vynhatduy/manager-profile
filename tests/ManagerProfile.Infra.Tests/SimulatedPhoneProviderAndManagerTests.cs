using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;
using ManagerProfile.Infrastructure.Phones;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Infra.Tests;

public sealed class SimulatedPhoneProviderAndManagerTests : IAsyncLifetime
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly SqliteTestDatabase _db = new();
    private readonly string _profilesRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"phones-{Guid.NewGuid():N}");
    private ProfileStoragePathProvider _pathProvider = null!;
    private SimulatedPhoneProvider _simulator = null!;
    private PhoneManagerService _manager = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        Directory.CreateDirectory(_profilesRoot);
        _pathProvider = new ProfileStoragePathProvider(_profilesRoot);
        _simulator = new SimulatedPhoneProvider(_pathProvider);
        IPhoneProvider[] providers = [_simulator, .. Stage2StubPhoneProvider.CreateAll()];
        _manager = new PhoneManagerService(
            _db.PhoneProviders,
            _db.PhoneProfiles,
            _db.Proxies,
            _db.Groups,
            _db.Tags,
            _pathProvider,
            new MobileDeviceSpecGenerator(),
            providers);
    }

    public async Task DisposeAsync()
    {
        await _manager.StopAllAsync();
        await _db.DisposeAsync();
        if (Directory.Exists(_profilesRoot))
        {
            Directory.Delete(_profilesRoot, recursive: true);
        }
    }

    [Fact]
    public async Task FullLifecycle_Start_Telemetry_Apps_Input_Rotate_Png_Reboot_Stop_Clone_Delete()
    {
        var proxy = await _db.Proxies.CreateAsync(new ProxyServer
        {
            Name = "US Proxy",
            ProxyType = ProxyType.Socks5,
            Host = "127.0.0.1",
            Port = 1080,
            CountryCode = "US",
            Timezone = "America/New_York",
            Locale = "en-US",
        });

        // Create with blank name -> auto UUID v4 + proxy GeoIP sync.
        var phone = await _manager.CreateAsync(new CreatePhoneProfileRequest
        {
            Name = "",
            OsType = PhoneOsType.Android,
            ProxyId = proxy.Id,
            Seed = 2026,
        });

        Assert.True(Guid.TryParse(phone.Name, out _));
        Assert.Equal("America/New_York", phone.DeviceSpec.Timezone);
        Assert.Equal("en-US", phone.DeviceSpec.Locale);
        Assert.True(Directory.Exists(phone.DataDirectory));

        // Start.
        var session = await _manager.StartAsync(phone.Id);
        Assert.Equal(PhoneStatus.Running, session.Status);
        Assert.Equal($"sim://127.0.0.1/{phone.Id:D}", session.ControlEndpoint);
        Assert.Equal(1080, session.ProxyLocalPort);

        // Telemetry.
        var telemetry = await _manager.GetTelemetryAsync(phone.Id);
        Assert.NotNull(telemetry);
        Assert.Equal(phone.DeviceSpec.RamGb * 1024, telemetry!.RamTotalMb);
        Assert.InRange(telemetry.RamUsedMb, 1, telemetry.RamTotalMb);
        Assert.InRange(telemetry.BatteryPercent, 1, 100);

        // System apps seeded & install/uninstall persistence.
        var initialApps = await _manager.ListAppsAsync(phone.Id);
        Assert.Contains(initialApps, a => a.PackageId == "com.android.settings" && a.IsSystemApp);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _manager.UninstallAppAsync(phone.Id, "com.android.settings"));

        var installed = await _manager.InstallAppAsync(phone.Id, new PhoneInstallAppRequest("com.example.demo", "Demo App", "2.1.0"));
        Assert.Equal("com.example.demo", installed.PackageId);
        Assert.False(installed.IsSystemApp);

        // Input + rotate changes screenshot orientation & dimensions.
        var portraitShot = await _manager.CaptureScreenAsync(phone.Id);
        Assert.True(portraitShot.PngBytes.AsSpan(0, 8).SequenceEqual(PngSignature));
        Assert.True(portraitShot.Height > portraitShot.Width);

        await _manager.SendInputAsync(phone.Id, PhoneInputCommand.Tap(540, 1200));
        await _manager.SendInputAsync(phone.Id, PhoneInputCommand.Swipe(500, 1800, 500, 400, 250));
        await _manager.SendInputAsync(phone.Id, PhoneInputCommand.InputText("hello box"));
        await _manager.SendInputAsync(phone.Id, PhoneInputCommand.Key(PhoneKeyEvent.Rotate));

        var landscapeShot = await _manager.CaptureScreenAsync(phone.Id);
        Assert.True(landscapeShot.PngBytes.AsSpan(0, 8).SequenceEqual(PngSignature));
        Assert.Equal(PhoneScreenOrientation.Landscape, landscapeShot.Orientation);
        Assert.True(landscapeShot.Width > landscapeShot.Height);

        var logs = await _manager.GetEventLogAsync(phone.Id);
        Assert.Contains(logs, l => l.Message.Contains("hello box", StringComparison.Ordinal));
        Assert.Contains(logs, l => l.Message.Contains("Landscape", StringComparison.Ordinal));

        // Reboot keeps running.
        var rebooted = await _manager.RebootAsync(phone.Id);
        Assert.Equal(PhoneStatus.Running, rebooted.Status);

        // Stop & restart verifies persisted installed app.
        Assert.True(await _manager.StopAsync(phone.Id));
        _simulator.ForgetRuntime(phone.Id);
        await _manager.StartAsync(phone.Id);
        var appsAfterRestart = await _manager.ListAppsAsync(phone.Id);
        Assert.Contains(appsAfterRestart, a => a.PackageId == "com.example.demo");

        // Uninstall user app.
        Assert.True(await _manager.UninstallAppAsync(phone.Id, "com.example.demo"));
        Assert.DoesNotContain(await _manager.ListAppsAsync(phone.Id), a => a.PackageId == "com.example.demo");

        // Clone creates distinct profile & spec.
        var clone = await _manager.CloneAsync(phone.Id, "Cloned Android");
        Assert.NotEqual(phone.Id, clone.Id);
        Assert.Equal("Cloned Android", clone.Name);
        Assert.NotEqual(phone.DeviceSpec.Imei, clone.DeviceSpec.Imei);

        // Delete running phone without force throws; force=true stops and cleans directory.
        await Assert.ThrowsAsync<InvalidOperationException>(() => _manager.DeleteAsync(phone.Id, force: false));
        Assert.True(await _manager.DeleteAsync(phone.Id, force: true));
        Assert.False(Directory.Exists(phone.DataDirectory));
        Assert.Null(await _manager.GetByIdAsync(phone.Id));
    }

    [Fact]
    public async Task Stage2StubProviders_ReturnClearVietnameseMessageWithoutCrashing()
    {
        var providers = await _manager.GetProvidersAsync();
        var stubProviders = providers
            .Where(p => p.Config.ProviderType is not PhoneProviderType.Simulated and not PhoneProviderType.RedroidDocker)
            .ToArray();
        Assert.Equal(4, stubProviders.Length);

        foreach (var (config, _) in stubProviders)
        {
            var result = await _manager.TestProviderConnectionAsync(config.Id);
            Assert.False(result.Success);
            Assert.Equal(BuiltInPhoneProviders.Stage2NotEnabledMessage, result.Message);
        }

        // Creating an iOS phone on an Android-only provider must be rejected cleanly.
        await Assert.ThrowsAsync<ArgumentException>(() => _manager.CreateAsync(new CreatePhoneProfileRequest
        {
            Name = "Invalid OS Pair",
            OsType = PhoneOsType.iOS,
            ProviderId = BuiltInPhoneProviders.LocalAdbBoxId,
        }));

        // Starting a phone attached to a Stage 2 stub throws NotSupportedException with Vietnamese message.
        var adbPhone = await _manager.CreateAsync(new CreatePhoneProfileRequest
        {
            Name = "Future ADB Box Phone",
            OsType = PhoneOsType.Android,
            ProviderId = BuiltInPhoneProviders.LocalAdbBoxId,
        });

        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => _manager.StartAsync(adbPhone.Id));
        Assert.Equal(BuiltInPhoneProviders.Stage2NotEnabledMessage, ex.Message);
    }

    [Fact]
    public async Task CaptureScreen_IosDevice_RendersValidPngWithIosSystemApps()
    {
        var ios = await _manager.CreateAsync(new CreatePhoneProfileRequest
        {
            Name = "iOS 18 Sim",
            OsType = PhoneOsType.iOS,
            Seed = 99,
        });

        await _manager.StartAsync(ios.Id);
        var apps = await _manager.ListAppsAsync(ios.Id);
        Assert.Contains(apps, a => a.PackageId == "com.apple.mobilesafari");
        Assert.Contains(apps, a => a.PackageId == "com.apple.AppStore");

        var shot = await _manager.CaptureScreenAsync(ios.Id);
        Assert.True(shot.PngBytes.Length > 200);
        Assert.True(shot.PngBytes.AsSpan(0, 8).SequenceEqual(PngSignature));
    }
}
