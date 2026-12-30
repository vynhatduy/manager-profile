using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;
using ManagerProfile.Core.Security;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Phones;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Infra.Tests;

public sealed class RedroidDockerPhoneProviderTests
{
    private static readonly byte[] MinimalValidPng = BuildMinimalPng(1080, 2340);

    [Fact]
    public async Task V005ToV006Migration_PreservesExistingData_AndSeedsRedroidProvider()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"v6-{Guid.NewGuid():N}");
        var dbPath = Path.Combine(tempDir, "upgrade-v6.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            var v5Migrator = new DatabaseMigrator(factory, [
                new V001InitialSchema(),
                new V002AddResourceLimits(),
                new V003AddAutomationScheduler(),
                new V004AddStartupUrls(),
                new V005AddCloudPhones(),
            ]);
            await v5Migrator.InitializeAsync();
            Assert.Equal(5, await v5Migrator.GetCurrentSchemaVersionAsync());

            var existingPhoneId = Guid.NewGuid();
            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var insertCmd = conn.CreateCommand();
                insertCmd.CommandText = """
                    INSERT INTO PhoneProfiles (
                        Id, Name, OsType, ProviderId, DataDirectory, DeviceSpecJson, Status, CreatedAtUtc, UpdatedAtUtc
                    ) VALUES (
                        $id, 'Existing V5 Phone', 'Android', $prov, '/tmp/v5-phone', $spec, 'Stopped', $now, $now
                    );
                    """;
                insertCmd.Parameters.AddWithValue("$id", existingPhoneId.ToString("D"));
                insertCmd.Parameters.AddWithValue("$prov", BuiltInPhoneProviders.SimulatedId.ToString("D"));
                insertCmd.Parameters.AddWithValue("$spec", new MobileDeviceSpecGenerator().Generate(PhoneOsType.Android, seed: 42).ToJson());
                insertCmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
                await insertCmd.ExecuteNonQueryAsync();
            }

            var phoneRepo = new SqlitePhoneProfileRepository(factory);

            var fullMigrator = new DatabaseMigrator(factory);
            await fullMigrator.InitializeAsync();
            Assert.Equal(12, await fullMigrator.GetCurrentSchemaVersionAsync());

            Assert.NotNull(await phoneRepo.GetByIdAsync(existingPhoneId));

            var providerRepo = new SqlitePhoneProviderRepository(factory);
            var redroid = await providerRepo.GetByIdAsync(BuiltInPhoneProviders.RedroidDockerId);
            Assert.NotNull(redroid);
            Assert.Equal(PhoneProviderType.RedroidDocker, redroid!.ProviderType);
            Assert.Equal(PhoneOsSupport.Android, redroid.SupportedOs);
            Assert.True(redroid.IsBuiltIn);
            Assert.True(redroid.IsEnabled);

            var settings = RedroidProviderSettings.FromJson(redroid.CredentialsJson);
            Assert.Equal(RedroidProviderSettings.DefaultImageName, settings.ImageName);
            Assert.Equal("auto", settings.GpuMode);
            Assert.Equal(60, settings.ScrcpyMaxFps);
            Assert.Equal("4M", settings.ScrcpyBitrate);
            Assert.True(settings.UseScrcpyByDefault);
            Assert.Equal(15555, settings.AdbPortRangeStart);
            Assert.Equal(15655, settings.AdbPortRangeEnd);
            Assert.Equal(90, settings.BootTimeoutSeconds);
            Assert.True(settings.AutoPullImage);
        }
        finally
        {
            factory.ClearPools();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task TestConnectionAsync_HandlesOk_MissingDocker_MissingBinder_AndMissingImage()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"redroid-tc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var pathProvider = new ProfileStoragePathProvider(tempRoot);
            var config = BuiltInPhoneProviders.CreateDefaults(DateTimeOffset.UtcNow)
                .Single(p => p.ProviderType == PhoneProviderType.RedroidDocker);

            // 1. OK (Docker + Binder + Image)
            var okRunner = new FakeCommandRunner((file, args) =>
                args[0] == "info"
                    ? OkText("27.1.1")
                    : OkText("sha256:abc123"));
            var okProvider = new RedroidDockerPhoneProvider(pathProvider, okRunner, isLinuxPredicate: () => true, binderExistsPredicate: () => true);
            var okResult = await okProvider.TestConnectionAsync(config);
            Assert.True(okResult.Success);
            Assert.Contains("27.1.1", okResult.Message, StringComparison.Ordinal);

            // 2. Missing Docker daemon
            var noDockerRunner = new FakeCommandRunner((_, _) => new ExternalCommandResult(1, [], "permission denied"));
            var noDockerProvider = new RedroidDockerPhoneProvider(pathProvider, noDockerRunner);
            var noDockerResult = await noDockerProvider.TestConnectionAsync(config);
            Assert.False(noDockerResult.Success);
            Assert.Contains("docker", noDockerResult.Message, StringComparison.OrdinalIgnoreCase);

            // 3. Linux missing /dev/binder
            var noBinderProvider = new RedroidDockerPhoneProvider(pathProvider, okRunner, isLinuxPredicate: () => true, binderExistsPredicate: () => false);
            var noBinderResult = await noBinderProvider.TestConnectionAsync(config);
            Assert.False(noBinderResult.Success);
            Assert.Contains("sudo modprobe binder_linux", noBinderResult.Message, StringComparison.Ordinal);

            // 4. Image missing locally (still Success with clear Vietnamese note)
            var noImageRunner = new FakeCommandRunner((_, args) =>
                args[0] == "info" ? OkText("27.1.1") : new ExternalCommandResult(1, [], "No such image"));
            var noImageProvider = new RedroidDockerPhoneProvider(pathProvider, noImageRunner, isLinuxPredicate: () => true, binderExistsPredicate: () => true);
            var noImageResult = await noImageProvider.TestConnectionAsync(config);
            Assert.True(noImageResult.Success);
            Assert.Contains("AutoPullImage", noImageResult.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task FullLifecycle_Start_Screen_Input_Apps_InstallApk_Telemetry_Reboot_Stop()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"redroid-life-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var fakeApk = Path.Combine(tempRoot, "demo.apk");
        await File.WriteAllBytesAsync(fakeApk, [0x50, 0x4B, 0x03, 0x04]);

        try
        {
            var pathProvider = new ProfileStoragePathProvider(tempRoot);
            var bootCalls = 0;
            var commands = new List<string>();
            var runner = new FakeCommandRunner((_, args) =>
            {
                var line = string.Join(' ', args);
                commands.Add(line);

                if (args[0] == "image" && args[1] == "inspect")
                    return new ExternalCommandResult(1, [], "No such image");
                if (args[0] == "pull")
                    return OkText("Downloaded newer image");
                if (args[0] == "exec" && line.Contains("getprop sys.boot_completed", StringComparison.Ordinal))
                    return OkText(++bootCalls >= 2 ? "1" : "0");
                if (args[0] == "exec" && line.Contains("screencap -p", StringComparison.Ordinal))
                    return new ExternalCommandResult(0, MinimalValidPng, string.Empty);
                if (args[0] == "exec" && line.Contains("pm list packages -3", StringComparison.Ordinal))
                    return OkText("package:com.example.userapp\n");
                if (args[0] == "exec" && line.Contains("pm list packages -s", StringComparison.Ordinal))
                    return OkText("package:com.android.settings\n");
                if (args[0] == "exec" && line.Contains("pm install -r", StringComparison.Ordinal))
                    return OkText("Success");
                if (args[0] == "exec" && line.Contains("pm uninstall", StringComparison.Ordinal))
                    return OkText("Success");
                if (args[0] == "stats")
                    return OkText("24.50%|1.5GiB / 4GiB");
                if (args[0] == "exec" && line.Contains("dumpsys battery", StringComparison.Ordinal))
                    return OkText("AC powered: true\nlevel: 87\nstatus: 2\n");

                return OkText("ok");
            });

            var provider = new RedroidDockerPhoneProvider(
                pathProvider,
                runner,
                isLinuxPredicate: () => true,
                binderExistsPredicate: () => true,
                isPortAvailablePredicate: _ => true,
                bootPollInterval: TimeSpan.FromMilliseconds(1));

            // Rejects iOS cleanly.
            var iosPhone = new PhoneProfile { Name = "iPhone", OsType = PhoneOsType.iOS, ProviderId = BuiltInPhoneProviders.RedroidDockerId };
            await Assert.ThrowsAsync<NotSupportedException>(() => provider.StartAsync(iosPhone));

            var spec = new MobileDeviceSpecGenerator().Generate(PhoneOsType.Android, seed: 101);
            var androidPhone = new PhoneProfile
            {
                Name = "Real Redroid",
                OsType = PhoneOsType.Android,
                ProviderId = BuiltInPhoneProviders.RedroidDockerId,
                DataDirectory = Path.Combine(tempRoot, "phones", "p1"),
                DeviceSpec = spec,
                RamMode = PhoneRamOptimizationMode.Standard,
            };

            var proxy = new ProxyServer { ProxyType = ProxyType.Http, Host = "10.0.0.50", Port = 8080 };
            var session = await provider.StartAsync(androidPhone, new PhoneStartRequest(Proxy: proxy));
            Assert.Equal(PhoneStatus.Running, session.Status);
            Assert.Equal("adb://127.0.0.1:15555", session.ControlEndpoint);

            // Verify pull + docker run flags + boot polling + proxy setting.
            Assert.Contains(commands, c => c.StartsWith("pull redroid/redroid:", StringComparison.Ordinal));
            var runCmd = Assert.Single(commands, c => c.StartsWith("run -d", StringComparison.Ordinal));
            Assert.Contains("--privileged", runCmd, StringComparison.Ordinal);
            Assert.Contains("--add-host=host.docker.internal:host-gateway", runCmd, StringComparison.Ordinal);
            Assert.Contains(":/data", runCmd, StringComparison.Ordinal);
            Assert.Contains("-p 127.0.0.1:15555:5555", runCmd, StringComparison.Ordinal);
            Assert.Contains($"androidboot.redroid_width={spec.ScreenWidth}", runCmd, StringComparison.Ordinal);
            Assert.Contains($"androidboot.redroid_height={spec.ScreenHeight}", runCmd, StringComparison.Ordinal);
            Assert.Contains($"androidboot.redroid_dpi={spec.DensityDpi}", runCmd, StringComparison.Ordinal);
            Assert.Contains("androidboot.redroid_gpu_mode=", runCmd, StringComparison.Ordinal);
            Assert.Contains(commands, c => c.Contains("settings put global http_proxy 10.0.0.50:8080", StringComparison.Ordinal));

            // Capture screen returns exact valid PNG.
            var capture = await provider.CaptureScreenAsync(androidPhone.Id);
            Assert.Equal(1080, capture.Width);
            Assert.Equal(2340, capture.Height);
            Assert.Equal(PhoneScreenOrientation.Portrait, capture.Orientation);

            // Inputs & Rotate.
            await provider.SendInputAsync(androidPhone.Id, PhoneInputCommand.Tap(120, 340));
            await provider.SendInputAsync(androidPhone.Id, PhoneInputCommand.Swipe(100, 800, 100, 200, 250));
            await provider.SendInputAsync(androidPhone.Id, PhoneInputCommand.InputText("hello world & test"));
            await provider.SendInputAsync(androidPhone.Id, PhoneInputCommand.Key(PhoneKeyEvent.Back));
            await provider.SendInputAsync(androidPhone.Id, PhoneInputCommand.Key(PhoneKeyEvent.Home));
            await provider.SendInputAsync(androidPhone.Id, PhoneInputCommand.Key(PhoneKeyEvent.Recents));
            await provider.SendInputAsync(androidPhone.Id, PhoneInputCommand.Key(PhoneKeyEvent.Rotate));

            Assert.Contains(commands, c => c.Contains("input tap 120 340", StringComparison.Ordinal));
            Assert.Contains(commands, c => c.Contains("input swipe 100 800 100 200 250", StringComparison.Ordinal));
            Assert.Contains(commands, c => c.Contains("input text hello%sworld%s\\&%stest", StringComparison.Ordinal));
            Assert.Contains(commands, c => c.Contains("input keyevent 4", StringComparison.Ordinal));
            Assert.Contains(commands, c => c.Contains("input keyevent 3", StringComparison.Ordinal));
            Assert.Contains(commands, c => c.Contains("input keyevent 187", StringComparison.Ordinal));
            Assert.Contains(commands, c => c.Contains("user_rotation 1", StringComparison.Ordinal));

            // List / Install APK (+ temp cleanup) / Uninstall.
            var apps = await provider.ListAppsAsync(androidPhone.Id);
            Assert.Contains(apps, a => a.PackageId == "com.example.userapp" && !a.IsSystemApp);
            Assert.Contains(apps, a => a.PackageId == "com.android.settings" && a.IsSystemApp);

            await provider.InstallAppAsync(androidPhone.Id, new PhoneInstallAppRequest("com.example.demo", "Demo", "APK", fakeApk));
            Assert.Contains(commands, c => c.StartsWith($"cp {fakeApk} ", StringComparison.Ordinal));
            Assert.Contains(commands, c => c.Contains("pm install -r /data/local/tmp/install.apk", StringComparison.Ordinal));
            Assert.Contains(commands, c => c.Contains("rm -f /data/local/tmp/install.apk", StringComparison.Ordinal));
            Assert.True(await provider.UninstallAppAsync(androidPhone.Id, "com.example.userapp"));

            // Telemetry parsing.
            var tel = await provider.GetTelemetryAsync(androidPhone.Id);
            Assert.Equal(24.5, tel.CpuPercent);
            Assert.Equal(1536, tel.RamUsedMb);
            Assert.Equal(4096, tel.RamTotalMb);
            Assert.Equal(87, tel.BatteryPercent);
            Assert.True(tel.IsCharging);

            // Event log populated.
            var events = await provider.GetEventLogAsync(androidPhone.Id);
            Assert.True(events.Count >= 6);

            // Reboot & Stop.
            bootCalls = 2;
            var rebooted = await provider.RebootAsync(androidPhone.Id);
            Assert.Equal(PhoneStatus.Running, rebooted.Status);
            Assert.Contains(commands, c => c.StartsWith("restart mp-redroid-", StringComparison.Ordinal));

            Assert.True(await provider.StopAsync(androidPhone.Id));
            Assert.Contains(commands, c => c.StartsWith("stop -t 5 mp-redroid-", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void IsBinderSupportedInKernel_AcceptsProcFilesystemsBinder_WithoutBinderfsDevice()
    {
        Assert.True(RedroidDockerPhoneProvider.IsBinderSupportedInKernel(
            fileExists: path => path == "/proc/filesystems",
            dirExists: _ => false,
            readAllText: _ => "nodev\ttmpfs\nnodev\tbinder\n"));

        Assert.True(RedroidDockerPhoneProvider.IsBinderSupportedInKernel(
            fileExists: path => path == "/dev/binder",
            dirExists: _ => false,
            readAllText: _ => string.Empty));

        Assert.False(RedroidDockerPhoneProvider.IsBinderSupportedInKernel(
            fileExists: path => path == "/proc/filesystems",
            dirExists: _ => false,
            readAllText: _ => "nodev\ttmpfs\nnodev\toverlay\n"));
    }

    [Fact]
    public async Task StartAsync_RetriesTransientGetpropFailure_AndFailsFastWhenContainerExits()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"redroid-boot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var pathProvider = new ProfileStoragePathProvider(tempRoot);
            var attempts = 0;

            // Case 1: Transient getprop error while /system mounts -> succeeds once stdout is "1".
            var retryRunner = new FakeCommandRunner((_, args) =>
            {
                var line = string.Join(' ', args);
                if (args[0] == "exec" && line.Contains("getprop sys.boot_completed", StringComparison.Ordinal))
                {
                    attempts++;
                    return attempts < 3
                        ? new ExternalCommandResult(127, [], "exec /bin/getprop: no such file or directory")
                        : OkText("1");
                }
                if (args[0] == "inspect" && line.Contains("State.Running", StringComparison.Ordinal))
                {
                    return OkText("true");
                }
                return OkText("ok");
            });

            var retryProvider = new RedroidDockerPhoneProvider(
                pathProvider,
                retryRunner,
                isLinuxPredicate: () => true,
                binderExistsPredicate: () => true,
                isPortAvailablePredicate: _ => true,
                bootPollInterval: TimeSpan.FromMilliseconds(1));

            var phone = new PhoneProfile
            {
                Name = "Retry Boot",
                OsType = PhoneOsType.Android,
                ProviderId = BuiltInPhoneProviders.RedroidDockerId,
                DataDirectory = Path.Combine(tempRoot, "phones", "retry"),
                DeviceSpec = new MobileDeviceSpecGenerator().Generate(PhoneOsType.Android, seed: 11),
            };
            var session = await retryProvider.StartAsync(phone);
            Assert.Equal(PhoneStatus.Running, session.Status);
            Assert.Equal(3, attempts);

            // Case 2: Container exits immediately -> aborts fast without waiting full timeout.
            var exitedRunner = new FakeCommandRunner((_, args) =>
            {
                var line = string.Join(' ', args);
                if (args[0] == "exec" && line.Contains("getprop sys.boot_completed", StringComparison.Ordinal))
                    return new ExternalCommandResult(1, [], "container is not running");
                if (args[0] == "inspect" && line.Contains("State.Running", StringComparison.Ordinal))
                    return OkText("false");
                return OkText("ok");
            });

            var exitedProvider = new RedroidDockerPhoneProvider(
                pathProvider,
                exitedRunner,
                isLinuxPredicate: () => true,
                binderExistsPredicate: () => true,
                isPortAvailablePredicate: _ => true,
                bootPollInterval: TimeSpan.FromMilliseconds(1));

            var exitedPhone = new PhoneProfile
            {
                Name = "Exited Boot",
                OsType = PhoneOsType.Android,
                ProviderId = BuiltInPhoneProviders.RedroidDockerId,
                DataDirectory = Path.Combine(tempRoot, "phones", "exited"),
                DeviceSpec = new MobileDeviceSpecGenerator().Generate(PhoneOsType.Android, seed: 12),
            };
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => exitedProvider.StartAsync(exitedPhone));
            Assert.Contains("dừng đột ngột", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void BuildDockerRunArguments_AppliesDriGpuAcceleration_FallbackGuest_AndDisplayOverride()
    {
        var spec = new MobileDeviceSpecGenerator().Generate(PhoneOsType.Android, seed: 33);

        // Auto + Linux + /dev/dri present -> --device /dev/dri + host GPU
        var autoSettings = new RedroidProviderSettings { GpuMode = "auto" };
        var hostArgs = RedroidDockerPhoneProvider.BuildDockerRunArguments(
            "mp-redroid-host", "/data/p", 15555, spec, autoSettings, isLinux: true, driExists: true);
        var hostJoined = string.Join(' ', hostArgs);
        Assert.Contains("--device /dev/dri", hostJoined, StringComparison.Ordinal);
        Assert.Contains("androidboot.redroid_gpu_mode=host", hostJoined, StringComparison.Ordinal);

        // Auto + no /dev/dri -> fallback guest without --device /dev/dri
        var fallbackArgs = RedroidDockerPhoneProvider.BuildDockerRunArguments(
            "mp-redroid-guest", "/data/p", 15555, spec, autoSettings, isLinux: true, driExists: false);
        var fallbackJoined = string.Join(' ', fallbackArgs);
        Assert.DoesNotContain("--device /dev/dri", fallbackJoined, StringComparison.Ordinal);
        Assert.Contains("androidboot.redroid_gpu_mode=guest", fallbackJoined, StringComparison.Ordinal);

        // Explicit host + /dev/dri + lightweight display override (720x1280 @ 320dpi)
        var overrideSettings = new RedroidProviderSettings { GpuMode = "host" };
        overrideSettings.ApplyLightweightPreset();
        var overrideArgs = RedroidDockerPhoneProvider.BuildDockerRunArguments(
            "mp-redroid-lite", "/data/p", 15555, spec, overrideSettings, isLinux: true, driExists: true);
        var overrideJoined = string.Join(' ', overrideArgs);
        Assert.Contains("--device /dev/dri", overrideJoined, StringComparison.Ordinal);
        Assert.Contains("androidboot.redroid_width=720", overrideJoined, StringComparison.Ordinal);
        Assert.Contains("androidboot.redroid_height=1280", overrideJoined, StringComparison.Ordinal);
        Assert.Contains("androidboot.redroid_dpi=320", overrideJoined, StringComparison.Ordinal);
    }

    [Fact]
    public void TranslateAdbInstallError_TranslatesCommonErrorsToVietnamese()
    {
        Assert.Contains("libndk_translation", RedroidDockerPhoneProvider.TranslateAdbInstallError("Failure [INSTALL_FAILED_NO_MATCHING_ABIS: Failed to extract native libraries]"), StringComparison.Ordinal);
        Assert.Contains("INSTALL_PARSE_FAILED_NOT_APK", RedroidDockerPhoneProvider.TranslateAdbInstallError("Failure [INSTALL_PARSE_FAILED_NOT_APK]"), StringComparison.Ordinal);
        Assert.Contains("dung lượng trống", RedroidDockerPhoneProvider.TranslateAdbInstallError("INSTALL_FAILED_INSUFFICIENT_STORAGE"), StringComparison.Ordinal);
        Assert.Contains("phiên bản mới hơn", RedroidDockerPhoneProvider.TranslateAdbInstallError("INSTALL_FAILED_VERSION_DOWNGRADE"), StringComparison.Ordinal);
        Assert.Contains(".xapk", RedroidDockerPhoneProvider.TranslateAdbInstallError("INSTALL_FAILED_MISSING_SPLIT"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstallAppAsync_SupportsXapkSplitApks_UsingInstallSessionAndCleansTemp()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"redroid-xapk-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var xapkPath = Path.Combine(tempRoot, "bundle.xapk");
            using (var zip = ZipFile.Open(xapkPath, ZipArchiveMode.Create))
            {
                foreach (var entryName in new[] { "base.apk", "split_config.x86_64.apk" })
                {
                    var entry = zip.CreateEntry(entryName);
                    await using var s = entry.Open();
                    await s.WriteAsync(new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x10, 0x20 });
                }
            }

            var recorded = new List<string>();
            var runner = new FakeCommandRunner((_, args) =>
            {
                var line = string.Join(' ', args);
                recorded.Add(line);
                if (line.Contains("getprop sys.boot_completed", StringComparison.Ordinal)) return OkText("1");
                if (line.Contains("pm install-create", StringComparison.Ordinal)) return OkText("Success: created install session [98765]");
                if (line.Contains("pm install-write", StringComparison.Ordinal)) return OkText("Success: streamed 6 bytes");
                if (line.Contains("pm install-commit", StringComparison.Ordinal)) return OkText("Success");
                return OkText("ok");
            });

            var provider = new RedroidDockerPhoneProvider(
                new ProfileStoragePathProvider(tempRoot),
                runner,
                isLinuxPredicate: () => true,
                binderExistsPredicate: () => true,
                isPortAvailablePredicate: _ => true,
                bootPollInterval: TimeSpan.FromMilliseconds(1));

            var phone = new PhoneProfile
            {
                Name = "XAPK Phone",
                OsType = PhoneOsType.Android,
                ProviderId = BuiltInPhoneProviders.RedroidDockerId,
                DataDirectory = Path.Combine(tempRoot, "phones", "xapk"),
                DeviceSpec = new MobileDeviceSpecGenerator().Generate(PhoneOsType.Android, seed: 44),
            };
            await provider.StartAsync(phone);

            recorded.Clear();
            var installed = await provider.InstallAppAsync(
                phone.Id,
                new PhoneInstallAppRequest("com.example.split", "Split App", "1.0", xapkPath));
            Assert.Equal("com.example.split", installed.PackageId);
            Assert.Contains(recorded, c => c.Contains("pm install-create -r", StringComparison.Ordinal));
            Assert.Contains(recorded, c => c.Contains("pm install-write -S 6 98765 0.apk /data/local/tmp/split_install/0.apk", StringComparison.Ordinal));
            Assert.Contains(recorded, c => c.Contains("pm install-write -S 6 98765 1.apk /data/local/tmp/split_install/1.apk", StringComparison.Ordinal));
            Assert.Contains(recorded, c => c.Contains("pm install-commit 98765", StringComparison.Ordinal));
            Assert.Contains(recorded, c => c.Contains("rm -rf /data/local/tmp/split_install", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task StopAndReopen_CleansContainerAdbVpn_PreservesData_AndRecoversFromStopFailureAndStaleRuntime()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"redroid-reopen-{Guid.NewGuid():N}");
        var dbPath = Path.Combine(tempRoot, "reopen.db");
        Directory.CreateDirectory(tempRoot);
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var protector = new AesGcmSecretProtector(Path.Combine(tempRoot, ".key"));
            var vpnRepo = new SqliteVpnProfileRepository(factory, protector);
            var proxyRepo = new SqliteProxyRepository(factory, protector);
            var groupRepo = new SqliteGroupRepository(factory);
            var tagRepo = new SqliteTagRepository(factory);
            var providerRepo = new SqlitePhoneProviderRepository(factory);
            var phoneRepo = new SqlitePhoneProfileRepository(factory);
            var pathProvider = new ProfileStoragePathProvider(Path.Combine(tempRoot, "profiles"));

            var vpn = await vpnRepo.CreateAsync(new VpnProfile
            {
                Name = "Test VPN",
                Protocol = VpnProtocolType.WireGuard,
                RawConfigOrUri = "[Interface]\nPrivateKey=AAAA\nAddress=10.0.0.2/32\n[Peer]\nPublicKey=BBBB\nEndpoint=1.2.3.4:51820",
                ServerAddress = "1.2.3.4",
                ServerPort = 51820,
                CountryCode = "US",
                Status = VpnStatus.Live,
            });

            var commands = new List<string>();
            var throwOnStop = false;
            var inspectAlive = "true";
            var runner = new FakeCommandRunner((file, args) =>
            {
                commands.Add($"{file} {string.Join(' ', args)}");
                if (file == "docker" && args[0] == "stop" && throwOnStop)
                    throw new InvalidOperationException("docker daemon stopped unexpectedly");
                if (file == "docker" && args[0] == "inspect" && args.Contains("{{.State.Running}}"))
                    return OkText(inspectAlive);
                if (file == "docker" && args[0] == "exec" && args.Contains("sys.boot_completed"))
                    return OkText("1");
                return OkText("ok");
            });

            var tunnelStops = 0;
            var tunnelStarts = 0;
            var tunnel = new SimpleTunnelManager(
                onStart: () => ++tunnelStarts,
                onStop: () => ++tunnelStops);

            var provider = new RedroidDockerPhoneProvider(
                pathProvider,
                runner,
                providerRepo,
                isLinuxPredicate: () => true,
                binderExistsPredicate: () => true,
                isPortAvailablePredicate: _ => true,
                bootPollInterval: TimeSpan.FromMilliseconds(1));

            var manager = new PhoneManagerService(
                providerRepo,
                phoneRepo,
                proxyRepo,
                groupRepo,
                tagRepo,
                pathProvider,
                new MobileDeviceSpecGenerator(),
                [provider],
                vpnProfileRepository: vpnRepo,
                vpnTunnelManager: tunnel,
                dockerBridgeAddressResolver: () => "172.17.0.1");

            var phone = await manager.CreateAsync(new CreatePhoneProfileRequest
            {
                Name = "Reopen Test",
                OsType = PhoneOsType.Android,
                ProviderId = BuiltInPhoneProviders.RedroidDockerId,
                NetworkMode = ProfileNetworkMode.Vpn,
                VpnProfileId = vpn.Id,
            });

            // Marker file in /data must survive Stop -> Start.
            var androidDataDir = Path.Combine(phone.DataDirectory, "data");
            Directory.CreateDirectory(androidDataDir);
            var markerFile = Path.Combine(androidDataDir, "persist.txt");
            await File.WriteAllTextAsync(markerFile, "keep-me");

            // 1st Start
            var s1 = await manager.StartAsync(phone.Id);
            Assert.Equal(PhoneStatus.Running, s1.Status);
            Assert.Equal(1, tunnelStarts);
            Assert.Equal(0, tunnelStops);

            // 1st Stop (even with docker stop throwing!) must still clean up rm -f, adb disconnect, VPN tunnel, port, and DB status.
            throwOnStop = true;
            commands.Clear();
            var stopped = await manager.StopAsync(phone.Id);
            Assert.True(stopped);
            Assert.Contains(commands, c => c.StartsWith("docker stop -t 5 mp-redroid-", StringComparison.Ordinal));
            Assert.Contains(commands, c => c.StartsWith("docker rm -f mp-redroid-", StringComparison.Ordinal));
            Assert.Contains(commands, c => c == "adb disconnect 127.0.0.1:15555");
            Assert.Equal(1, tunnelStops);
            Assert.Null(manager.GetSession(phone.Id));
            Assert.Equal(PhoneStatus.Stopped, (await phoneRepo.GetByIdAsync(phone.Id))!.Status);
            Assert.True(File.Exists(markerFile));

            // 2nd Start re-cleans orphan, reuses freed port 15555, restarts VPN tunnel, and succeeds!
            throwOnStop = false;
            commands.Clear();
            var s2 = await manager.StartAsync(phone.Id);
            Assert.Equal(PhoneStatus.Running, s2.Status);
            Assert.Equal("adb://127.0.0.1:15555", s2.ControlEndpoint);
            Assert.Equal(2, tunnelStarts);
            Assert.Contains(commands, c => c.StartsWith("docker rm -f mp-redroid-", StringComparison.Ordinal));
            Assert.Contains(commands, c => c.StartsWith("docker run -d", StringComparison.Ordinal));

            // Simulate container dying externally (stale cached runtime): provider StartAsync detects State.Running == false and re-boots cleanly.
            inspectAlive = "false";
            commands.Clear();
            var s3 = await provider.StartAsync(phone, new PhoneStartRequest());
            Assert.Equal(PhoneStatus.Running, s3.Status);
            Assert.Contains(commands, c => c.Contains("inspect -f {{.State.Running}}", StringComparison.Ordinal));
            Assert.Contains(commands, c => c.StartsWith("docker run -d", StringComparison.Ordinal));
        }
        finally
        {
            factory.ClearPools();
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    private sealed class SimpleTunnelManager(Func<int> onStart, Func<int> onStop) : IVpnTunnelManager
    {
        private readonly Dictionary<Guid, VpnTunnelSession> _sessions = [];

        public IReadOnlyList<VpnTunnelSession> ActiveTunnels => _sessions.Values.ToArray();

        public VpnTunnelSession? GetTunnel(Guid tunnelId) =>
            _sessions.TryGetValue(tunnelId, out var session) ? session : null;

        public Task<VpnTunnelSession> StartTunnelAsync(VpnProfile profile, string listenAddress, CancellationToken cancellationToken = default)
        {
            onStart();
            var session = new VpnTunnelSession(Guid.NewGuid(), profile.Id, 19555, 4321, "/tmp/fake-reopen-sb.json", DateTimeOffset.UtcNow, listenAddress);
            _sessions[session.TunnelId] = session;
            return Task.FromResult(session);
        }

        public Task<VpnTunnelSession> StartTunnelAsync(VpnProfile profile, CancellationToken cancellationToken = default) =>
            StartTunnelAsync(profile, "127.0.0.1", cancellationToken);

        public Task<bool> StopTunnelAsync(Guid tunnelId, CancellationToken cancellationToken = default)
        {
            onStop();
            return Task.FromResult(_sessions.Remove(tunnelId));
        }

        public Task StopAllAsync(CancellationToken cancellationToken = default)
        {
            _sessions.Clear();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static ExternalCommandResult OkText(string text) =>
        new(0, Encoding.UTF8.GetBytes(text), string.Empty);

    private static byte[] BuildMinimalPng(int width, int height)
    {
        var bytes = new byte[33];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8, 4), 13);
        Encoding.ASCII.GetBytes("IHDR").CopyTo(bytes, 12);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        bytes[24] = 8;
        bytes[25] = 6;
        return bytes;
    }

    private sealed class FakeCommandRunner(Func<string, IReadOnlyList<string>, ExternalCommandResult> handler) : IExternalCommandRunner
    {
        public Task<ExternalCommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(fileName, arguments));
    }
}
