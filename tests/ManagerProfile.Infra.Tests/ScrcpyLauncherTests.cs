using System.Text;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;
using ManagerProfile.Infrastructure.Phones;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Infra.Tests;

public sealed class ScrcpyLauncherTests
{
    [Fact]
    public async Task CheckAvailabilityAsync_ReportsReadyAndMissingWithInstallHint()
    {
        var readyRunner = new FakeRunner((_, args) =>
            args[0] == "version"
                ? Ok("Android Debug Bridge version 1.0.41")
                : Ok("scrcpy 1.25 <https://github.com/Genymobile/scrcpy>"));
        var readyLauncher = new ScrcpyLauncher(readyRunner);
        var ready = await readyLauncher.CheckAvailabilityAsync();
        Assert.True(ready.IsAvailable);
        Assert.Equal("adb", ready.AdbPath);
        Assert.Equal("scrcpy", ready.ScrcpyPath);
        Assert.Contains("1.25", ready.ScrcpyVersion, StringComparison.Ordinal);

        var missingRunner = new FakeRunner((file, _) =>
            file == "adb"
                ? Ok("Android Debug Bridge version 1.0.41")
                : new ExternalCommandResult(-1, [], "not found"));
        var missingLauncher = new ScrcpyLauncher(missingRunner);
        var missing = await missingLauncher.CheckAvailabilityAsync();
        Assert.False(missing.IsAvailable);
        Assert.Null(missing.ScrcpyPath);
        Assert.Equal("sudo apt install -y adb scrcpy", missing.InstallHint);
    }

    [Fact]
    public async Task OpenAsync_ConnectsAdb_UsesShortBitrateFlag_PreventsDuplicates_AndDisconnectsOnClose()
    {
        var commands = new List<string>();
        var startedProcesses = new List<(string File, IReadOnlyList<string> Args, FakeProcess Handle)>();

        var runner = new FakeRunner((file, args) =>
        {
            commands.Add($"{file} {string.Join(' ', args)}");
            return Ok("connected to 127.0.0.1:15555");
        });

        var launcher = new ScrcpyLauncher(runner, (file, args) =>
        {
            var handle = new FakeProcess(4321);
            startedProcesses.Add((file, args, handle));
            return handle;
        });

        var phone = new PhoneProfile
        {
            Name = "Farm 01",
            OsType = PhoneOsType.Android,
            DeviceSpec = new MobileDeviceSpecGenerator().Generate(PhoneOsType.Android, seed: 7),
        };

        var session1 = await launcher.OpenAsync(phone, "adb://127.0.0.1:15555", new ScrcpyLaunchOptions(60, "4M"));
        Assert.Equal("127.0.0.1:15555", session1.Endpoint);
        Assert.True(launcher.IsRunning(phone.Id));

        // Duplicate open returns existing session without spawning a second process.
        var session2 = await launcher.OpenAsync(phone, "adb://127.0.0.1:15555", new ScrcpyLaunchOptions(60, "4M"));
        Assert.Equal(session1.ProcessId, session2.ProcessId);
        Assert.Single(startedProcesses);

        // Verify scrcpy args use short -b flag (NEVER --video-bit-rate) for scrcpy 1.25 compatibility.
        var (_, argsUsed, procHandle) = startedProcesses[0];
        var joined = string.Join(' ', argsUsed);
        Assert.Contains("-s 127.0.0.1:15555", joined, StringComparison.Ordinal);
        Assert.Contains("--max-fps 60", joined, StringComparison.Ordinal);
        Assert.Contains("-b 4M", joined, StringComparison.Ordinal);
        Assert.DoesNotContain("--video-bit-rate", joined, StringComparison.Ordinal);
        Assert.Contains("--window-title", argsUsed);
        Assert.Contains(commands, c => c == "adb connect 127.0.0.1:15555");

        // Close kills process and calls adb disconnect.
        await launcher.CloseAsync(phone.Id);
        Assert.True(procHandle.Terminated);
        Assert.False(launcher.IsRunning(phone.Id));
        Assert.Contains(commands, c => c == "adb disconnect 127.0.0.1:15555");
    }

    [Fact]
    public async Task PhoneManagerService_StopAsyncAndStopAllAsync_CloseScrcpyBeforeStoppingContainer()
    {
        await using var db = new SqliteTestDatabase();
        await db.InitializeAsync();
        var tempRoot = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"scrcpy-mgr-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var pathProvider = new ProfileStoragePathProvider(tempRoot);
            var callOrder = new List<string>();
            var spyScrcpy = new SpyScrcpyLauncher(callOrder);
            var fakeSim = new SimulatedPhoneProvider(pathProvider);
            var manager = new PhoneManagerService(
                db.PhoneProviders,
                db.PhoneProfiles,
                db.Proxies,
                db.Groups,
                db.Tags,
                pathProvider,
                new MobileDeviceSpecGenerator(),
                [fakeSim, .. Stage2StubPhoneProvider.CreateAll()],
                spyScrcpy);

            var phone = await manager.CreateAsync(new CreatePhoneProfileRequest
            {
                Name = "Stop Order Phone",
                OsType = PhoneOsType.Android,
                ProviderId = BuiltInPhoneProviders.SimulatedId,
            });
            await manager.StartAsync(phone.Id);
            await manager.StopAsync(phone.Id);
            Assert.Contains($"close:{phone.Id}", callOrder);

            await manager.StopAllAsync();
            Assert.Contains("close_all", callOrder);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static ExternalCommandResult Ok(string text) =>
        new(0, Encoding.UTF8.GetBytes(text), string.Empty);

    private sealed class FakeRunner(Func<string, IReadOnlyList<string>, ExternalCommandResult> handler) : IExternalCommandRunner
    {
        public Task<ExternalCommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(fileName, arguments));
    }

    private sealed class FakeProcess(int id) : IScrcpyProcessHandle
    {
        public int? Id { get; } = id;
        public bool HasExited { get; private set; }
        public bool Terminated { get; private set; }
        public event EventHandler? Exited;

        public void Terminate()
        {
            Terminated = true;
            HasExited = true;
            Exited?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose() { }
    }

    private sealed class SpyScrcpyLauncher(List<string> log) : IScrcpyLauncher
    {
        public Task<ScrcpyAvailabilityResult> CheckAvailabilityAsync(string? adbBinary = null, string? scrcpyBinary = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScrcpyAvailabilityResult(true, "adb", "scrcpy", "1.25", ScrcpyLauncher.DefaultInstallHint));
        public Task<ScrcpySession> OpenAsync(PhoneProfile profile, string adbEndpoint, ScrcpyLaunchOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScrcpySession(profile.Id, adbEndpoint, 99, DateTimeOffset.UtcNow));
        public bool IsRunning(Guid phoneId) => false;
        public Task CloseAsync(Guid phoneId, CancellationToken cancellationToken = default)
        {
            log.Add($"close:{phoneId}");
            return Task.CompletedTask;
        }
        public Task CloseAllAsync(CancellationToken cancellationToken = default)
        {
            log.Add("close_all");
            return Task.CompletedTask;
        }
    }
}
