using System.Text.RegularExpressions;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Phones;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed partial class RedroidReopenAndSetupUiTests
{
    [Fact]
    public async Task PhoneRowViewModel_CanStartAlwaysTrueForStoppedAndError_AndConcurrentRowsDoNotLockEachOther()
    {
        await using var env = await SetupTestEnv.CreateAsync();

        var p1 = await env.PhoneManager.CreateAsync(new CreatePhoneProfileRequest
        {
            Name = "Phone A",
            OsType = PhoneOsType.Android,
            ProviderId = BuiltInPhoneProviders.SimulatedId,
        });
        var p2 = await env.PhoneManager.CreateAsync(new CreatePhoneProfileRequest
        {
            Name = "Phone B",
            OsType = PhoneOsType.Android,
            ProviderId = BuiltInPhoneProviders.SimulatedId,
        });

        // Mark Phone B as stale Running in DB with no active session -> LoadAsync reconciles to Stopped.
        p2.Status = PhoneStatus.Running;
        await env.PhoneProfiles.UpdateAsync(p2);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var manager = new GatedPhoneManager(env.PhoneManager, p1.Id, gate.Task);
        var vm = new CloudPhonesViewModel(manager, env.SpecGen, env.Proxies, env.Groups, env.Tags, a => a(), providerRepository: env.PhoneProviders);
        await vm.LoadAsync();

        var rowA = vm.PagedRows.Single(r => r.Id == p1.Id);
        var rowB = vm.PagedRows.Single(r => r.Id == p2.Id);

        Assert.Equal(PhoneStatus.Stopped, rowB.Status);
        Assert.True(rowA.CanStart);
        Assert.True(rowA.CanStartOrStop);
        Assert.True(rowB.CanStart);
        Assert.True(rowB.CanStartOrStop);

        // Start Phone A (blocks on gate) -> Phone A is busy/disabled, Phone B MUST remain clickable!
        var startATask = vm.StartOrStopPhoneCommand.ExecuteAsync(rowA);
        await Task.Delay(30);
        Assert.True(rowA.IsBusy);
        Assert.False(rowA.CanStartOrStop);
        Assert.True(rowB.CanStart);
        Assert.True(rowB.CanStartOrStop);
        Assert.True(vm.StartOrStopPhoneCommand.CanExecute(rowB));

        // Release Phone A -> finishes running, then Stop -> CanStart back to true, IsBusy false.
        gate.SetResult();
        await startATask;
        Assert.True(rowA.IsRunning);
        Assert.False(rowA.IsBusy);
        Assert.True(rowA.CanStop);
        Assert.True(rowA.CanStartOrStop);

        await vm.StopPhoneCommand.ExecuteAsync(rowA);
        Assert.Equal(PhoneStatus.Stopped, rowA.Status);
        Assert.False(rowA.IsBusy);
        Assert.True(rowA.CanStart);
        Assert.True(rowA.CanStartOrStop);

        // Failed Start leaves Status = Error, IsBusy = false, CanStart = true!
        manager.FailNextStartForId = p2.Id;
        await vm.StartPhoneCommand.ExecuteAsync(rowB);
        Assert.Equal(PhoneStatus.Error, rowB.Status);
        Assert.False(rowB.IsBusy);
        Assert.True(rowB.CanStart);
        Assert.True(rowB.CanStartOrStop);
    }

    [Fact]
    public async Task CloudPhonesViewModel_ShowsSetupDialog_UpdatesProgress_CancelsSafely_AndRetriesIntoStart()
    {
        await using var env = await SetupTestEnv.CreateAsync();
        var redroidPhone = await env.PhoneManager.CreateAsync(new CreatePhoneProfileRequest
        {
            Name = "Redroid Auto Setup",
            OsType = PhoneOsType.Android,
            ProviderId = BuiltInPhoneProviders.RedroidDockerId,
        });

        var startedIds = new List<Guid>();
        var stubMgr = new RecordingStartPhoneManager(env.PhoneManager, startedIds);

        // 1. Cancel mid-pull -> closes dialog, never calls StartAsync, restores CanStart = true & IsBusy = false.
        var pullReported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelEnv = new FakeRedroidEnvService
        {
            NeedsSetup = true,
            OnEnsure = async (progress, ct) =>
            {
                progress?.Report(new RedroidSetupProgress(RedroidSetupStage.PullingImage, 45, 312_000_000, 695_000_000, "Đang tải hệ điều hành Android...", "Layer abc: 45%"));
                pullReported.TrySetResult();
                await Task.Delay(5000, ct);
                return new RedroidSetupResult(true);
            },
        };

        var vm = new CloudPhonesViewModel(
            stubMgr,
            env.SpecGen,
            env.Proxies,
            env.Groups,
            env.Tags,
            dispatchToUi: a => a(),
            providerRepository: env.PhoneProviders,
            redroidEnvironmentService: cancelEnv);
        await vm.LoadAsync();
        var row = Assert.Single(vm.PagedRows);

        var cancelRun = vm.StartPhoneCommand.ExecuteAsync(row);
        await pullReported.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(vm.SetupProgress.IsOpen);
        Assert.True(vm.SetupProgress.IsStep1Done);
        Assert.True(vm.SetupProgress.IsStep2Done);
        Assert.True(vm.SetupProgress.IsStep3Active);
        Assert.Equal(45d, vm.SetupProgress.ProgressPercent);
        Assert.False(vm.SetupProgress.IsIndeterminate);
        Assert.Contains("45%", vm.SetupProgress.MetricsSummary, StringComparison.Ordinal);

        vm.SetupProgress.CancelCommand.Execute(null);
        await cancelRun;

        Assert.False(vm.SetupProgress.IsOpen);
        Assert.Equal(PhoneStatus.Stopped, row.Status);
        Assert.False(row.IsBusy);
        Assert.True(row.CanStart);
        Assert.DoesNotContain(redroidPhone.Id, startedIds);

        // 2. Fail once -> dialog stays open with error & Retry; clicking Retry succeeds and auto-starts phone!
        var attempt = 0;
        var retryEnv = new FakeRedroidEnvService
        {
            NeedsSetup = true,
            OnEnsure = (progress, _) =>
            {
                attempt++;
                if (attempt == 1)
                {
                    progress?.Report(new RedroidSetupProgress(RedroidSetupStage.ConfiguringEnvironment, null, null, null, "Đang nạp binder..."));
                    return Task.FromResult(new RedroidSetupResult(false, Message: "Bạn đã từ chối cấp quyền."));
                }

                progress?.Report(new RedroidSetupProgress(RedroidSetupStage.PullingImage, 80, 500_000_000, 625_000_000, "Đang tải image..."));
                return Task.FromResult(new RedroidSetupResult(true, RequiredEnvironmentSetup: true));
            },
        };

        var retryVm = new CloudPhonesViewModel(
            stubMgr,
            env.SpecGen,
            env.Proxies,
            env.Groups,
            env.Tags,
            dispatchToUi: a => a(),
            providerRepository: env.PhoneProviders,
            redroidEnvironmentService: retryEnv);
        await retryVm.LoadAsync();
        var retryRow = Assert.Single(retryVm.PagedRows);

        await retryVm.StartPhoneCommand.ExecuteAsync(retryRow);
        Assert.True(retryVm.SetupProgress.IsOpen);
        Assert.True(retryVm.SetupProgress.HasError);
        Assert.True(retryVm.SetupProgress.CanRetry);
        Assert.True(retryVm.SetupProgress.IsStep2Failed);
        Assert.Equal(PhoneStatus.Error, retryRow.Status);
        Assert.True(retryRow.CanStart);

        retryVm.SetupProgress.RetryCommand.Execute(null);
        var waitUntil = DateTime.UtcNow.AddSeconds(3);
        while (retryRow.Status != PhoneStatus.Running && DateTime.UtcNow < waitUntil)
        {
            await Task.Delay(20);
        }

        Assert.Equal(2, attempt);
        Assert.Equal(PhoneStatus.Running, retryRow.Status);
        Assert.False(retryVm.SetupProgress.IsOpen);
        Assert.Contains(redroidPhone.Id, startedIds);

        // 3. When environment + image are already ready -> skips modal completely.
        var readyEnv = new FakeRedroidEnvService { NeedsSetup = false };
        var fastVm = new CloudPhonesViewModel(
            stubMgr,
            env.SpecGen,
            env.Proxies,
            env.Groups,
            env.Tags,
            dispatchToUi: a => a(),
            providerRepository: env.PhoneProviders,
            redroidEnvironmentService: readyEnv);
        await fastVm.LoadAsync();
        var fastRow = Assert.Single(fastVm.PagedRows);
        await fastVm.StartPhoneCommand.ExecuteAsync(fastRow);
        Assert.False(fastVm.SetupProgress.IsOpen);
        Assert.Equal(0, readyEnv.EnsureCalls);
        Assert.Equal(PhoneStatus.Running, fastRow.Status);
    }

    [Fact]
    public void PhoneSetupProgressDialog_AndCloudPhonesView_FollowThemeIconAndCompiledBindingGuards()
    {
        var desktopDir = FindDesktopDirectory();
        var colorAttrRegex = HardcodedColorAttributeRegex();

        foreach (var fileName in new[] { "PhoneSetupProgressDialog.axaml", "CloudPhonesView.axaml" })
        {
            var path = Path.Combine(desktopDir, "Views", fileName);
            Assert.True(File.Exists(path), $"Missing {fileName}");
            var xml = File.ReadAllText(path);
            Assert.DoesNotContain("<PathIcon", xml, StringComparison.Ordinal);
            Assert.False(colorAttrRegex.IsMatch(xml), $"Hardcoded color found in {fileName}");
            Assert.Contains("x:DataType=", xml, StringComparison.Ordinal);
        }

        var cloudPhonesXml = File.ReadAllText(Path.Combine(desktopDir, "Views", "CloudPhonesView.axaml"));
        Assert.Contains("IsEnabled=\"{Binding CanStartOrStop}\"", cloudPhonesXml, StringComparison.Ordinal);
        Assert.Contains("PhoneSetupProgressDialog DataContext=\"{Binding SetupProgress}\"", cloudPhonesXml, StringComparison.Ordinal);

        var dlgXml = File.ReadAllText(Path.Combine(desktopDir, "Views", "PhoneSetupProgressDialog.axaml"));
        Assert.Contains("IsIndeterminate=\"{Binding IsIndeterminate}\"", dlgXml, StringComparison.Ordinal);
        Assert.Contains("Text=\"{Binding ProgressBarLabel}\"", dlgXml, StringComparison.Ordinal);
        Assert.Contains("Text=\"{Binding MetricsSummary}\"", dlgXml, StringComparison.Ordinal);
        Assert.Contains("1. Kiểm tra Docker", dlgXml, StringComparison.Ordinal);
        Assert.Contains("2. Thiết lập môi trường", dlgXml, StringComparison.Ordinal);
        Assert.Contains("3. Tải hệ điều hành Android", dlgXml, StringComparison.Ordinal);
        Assert.Contains("4. Khởi chạy máy", dlgXml, StringComparison.Ordinal);
        Assert.Contains("Thử lại", dlgXml, StringComparison.Ordinal);
    }

    [Fact]
    public void PhoneSetupProgressViewModel_IndeterminateNeverShowsZeroPercent_AndFormatsBytesAndSpeed()
    {
        var vm = new PhoneSetupProgressViewModel();
        using var cts = new CancellationTokenSource();
        vm.Begin(Guid.NewGuid(), "Redroid Test", "redroid/redroid:12.0.0_64only-latest", cts);

        // Indeterminate without elapsed -> never shows "0%".
        vm.Report(new RedroidSetupProgress(RedroidSetupStage.PullingImage, null, null, null, "Đang chuẩn bị layer..."));
        Assert.True(vm.IsIndeterminate);
        Assert.DoesNotContain("0%", vm.ProgressBarLabel, StringComparison.Ordinal);
        Assert.DoesNotContain("0%", vm.MetricsSummary, StringComparison.Ordinal);

        // Indeterminate with elapsed -> displays mm:ss timer.
        vm.Report(new RedroidSetupProgress(
            RedroidSetupStage.PullingImage,
            null,
            null,
            null,
            "Đang tải hệ điều hành Android... (đã chạy 01:15 — tốc độ phụ thuộc kết nối mạng)",
            Elapsed: TimeSpan.FromSeconds(75)));
        Assert.True(vm.IsIndeterminate);
        Assert.Contains("01:15", vm.ProgressBarLabel, StringComparison.Ordinal);
        Assert.Contains("01:15", vm.MetricsSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("0%", vm.ProgressBarLabel, StringComparison.Ordinal);

        // Determinate with downloaded/total bytes & speed -> exact formatted string.
        vm.Report(new RedroidSetupProgress(
            RedroidSetupStage.PullingImage,
            Percentage: 42,
            DownloadedBytes: (long)(290 * 1_048_576d),
            TotalBytes: (long)(690 * 1_048_576d),
            Message: "Đang tải hệ điều hành Android...",
            SpeedBytesPerSecond: 8.4 * 1_048_576d));
        Assert.False(vm.IsIndeterminate);
        Assert.Equal("42%", vm.ProgressBarLabel);
        Assert.Equal("42% • 290.0 / 690.0 MB • 8.4 MB/s", vm.MetricsSummary);
    }

    private static string FindDesktopDirectory()
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(RedroidReopenAndSetupUiTests).Assembly.Location)!);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "ManagerProfile.Desktop");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/ManagerProfile.Desktop.");
    }

    [GeneratedRegex(@"(?:Background|Foreground|BorderBrush|Fill|Stroke)\s*=\s*""#[0-9A-Fa-f]{3,8}""")]
    private static partial Regex HardcodedColorAttributeRegex();

    private sealed class FakeRedroidEnvService : IRedroidEnvironmentService
    {
        public bool NeedsSetup { get; set; }
        public int EnsureCalls { get; private set; }
        public Func<IProgress<RedroidSetupProgress>?, CancellationToken, Task<RedroidSetupResult>>? OnEnsure { get; set; }

        public Task<bool> NeedsInteractiveSetupAsync(RedroidProviderSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult(NeedsSetup);

        public async Task<RedroidSetupResult> EnsureEnvironmentReadyAsync(
            RedroidProviderSettings settings,
            IProgress<RedroidSetupProgress>? progress = null,
            CancellationToken cancellationToken = default,
            string? dataDirectory = null)
        {
            EnsureCalls++;
            try
            {
                return OnEnsure is not null
                    ? await OnEnsure(progress, cancellationToken)
                    : new RedroidSetupResult(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new RedroidSetupResult(false, WasCancelled: true, Message: "Đã hủy.");
            }
        }
    }

    private sealed class GatedPhoneManager(IPhoneManagerService inner, Guid gatedId, Task gateTask) : IPhoneManagerService
    {
        public Guid? FailNextStartForId { get; set; }

        public event EventHandler<PhoneBootstrapProgressEventArgs>? BootstrapProgressChanged
        {
            add => inner.BootstrapProgressChanged += value;
            remove => inner.BootstrapProgressChanged -= value;
        }

        public async Task<PhoneRuntimeSession> StartAsync(Guid id, CancellationToken cancellationToken = default)
        {
            if (id == gatedId)
            {
                await gateTask.WaitAsync(cancellationToken);
            }

            if (FailNextStartForId == id)
            {
                FailNextStartForId = null;
                throw new InvalidOperationException("Simulated start failure");
            }

            return await inner.StartAsync(id, cancellationToken);
        }

        public Task<IReadOnlyList<(PhoneProviderConfig Config, PhoneProviderCapabilities Capabilities)>> GetProvidersAsync(CancellationToken ct = default) => inner.GetProvidersAsync(ct);
        public Task<PhoneProviderTestResult> TestProviderConnectionAsync(Guid providerId, CancellationToken ct = default) => inner.TestProviderConnectionAsync(providerId, ct);
        public Task<IReadOnlyList<PhoneProfile>> ListAsync(PhoneQueryFilter? filter = null, CancellationToken ct = default) => inner.ListAsync(filter, ct);
        public Task<PhoneProfile?> GetByIdAsync(Guid id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);
        public Task<PhoneProfile> CreateAsync(CreatePhoneProfileRequest request, CancellationToken ct = default) => inner.CreateAsync(request, ct);
        public Task<PhoneProfile> UpdateAsync(Guid id, UpdatePhoneProfileRequest request, CancellationToken ct = default) => inner.UpdateAsync(id, request, ct);
        public Task<PhoneProfile> CloneAsync(Guid id, string? newName = null, CancellationToken ct = default) => inner.CloneAsync(id, newName, ct);
        public Task<bool> DeleteAsync(Guid id, bool force = false, CancellationToken ct = default) => inner.DeleteAsync(id, force, ct);
        public PhoneBootstrapInstallSummary? GetLastBootstrapSummary(Guid id) => inner.GetLastBootstrapSummary(id);
        public Task<PhoneBootstrapInstallSummary> RetryBootstrapAppsAsync(Guid id, CancellationToken ct = default) => inner.RetryBootstrapAppsAsync(id, ct);
        public Task<bool> StopAsync(Guid id, CancellationToken ct = default) => inner.StopAsync(id, ct);
        public Task<PhoneRuntimeSession> RebootAsync(Guid id, CancellationToken ct = default) => inner.RebootAsync(id, ct);
        public PhoneRuntimeSession? GetSession(Guid id) => inner.GetSession(id);
        public Task<PhoneTelemetry?> GetTelemetryAsync(Guid id, CancellationToken ct = default) => inner.GetTelemetryAsync(id, ct);
        public Task<IReadOnlyList<InstalledPhoneApp>> ListAppsAsync(Guid id, CancellationToken ct = default) => inner.ListAppsAsync(id, ct);
        public Task<InstalledPhoneApp> InstallAppAsync(Guid id, PhoneInstallAppRequest request, CancellationToken ct = default) => inner.InstallAppAsync(id, request, ct);
        public Task<bool> UninstallAppAsync(Guid id, string packageId, CancellationToken ct = default) => inner.UninstallAppAsync(id, packageId, ct);
        public Task SendInputAsync(Guid id, PhoneInputCommand command, CancellationToken ct = default) => inner.SendInputAsync(id, command, ct);
        public Task<PhoneScreenCaptureResult> CaptureScreenAsync(Guid id, CancellationToken ct = default) => inner.CaptureScreenAsync(id, ct);
        public Task<IReadOnlyList<PhoneEventLogEntry>> GetEventLogAsync(Guid id, CancellationToken ct = default) => inner.GetEventLogAsync(id, ct);
        public Task StopAllAsync(CancellationToken ct = default) => inner.StopAllAsync(ct);
    }

    private sealed class RecordingStartPhoneManager(IPhoneManagerService inner, List<Guid> startedIds) : IPhoneManagerService
    {
        public event EventHandler<PhoneBootstrapProgressEventArgs>? BootstrapProgressChanged
        {
            add => inner.BootstrapProgressChanged += value;
            remove => inner.BootstrapProgressChanged -= value;
        }

        public Task<PhoneRuntimeSession> StartAsync(Guid id, CancellationToken cancellationToken = default)
        {
            startedIds.Add(id);
            return Task.FromResult(new PhoneRuntimeSession(id, PhoneProviderType.RedroidDocker, PhoneStatus.Running, "adb://127.0.0.1:15555", null, DateTimeOffset.UtcNow));
        }

        public Task<IReadOnlyList<(PhoneProviderConfig Config, PhoneProviderCapabilities Capabilities)>> GetProvidersAsync(CancellationToken ct = default) => inner.GetProvidersAsync(ct);
        public Task<PhoneProviderTestResult> TestProviderConnectionAsync(Guid providerId, CancellationToken ct = default) => inner.TestProviderConnectionAsync(providerId, ct);
        public Task<IReadOnlyList<PhoneProfile>> ListAsync(PhoneQueryFilter? filter = null, CancellationToken ct = default) => inner.ListAsync(filter, ct);
        public Task<PhoneProfile?> GetByIdAsync(Guid id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);
        public Task<PhoneProfile> CreateAsync(CreatePhoneProfileRequest request, CancellationToken ct = default) => inner.CreateAsync(request, ct);
        public Task<PhoneProfile> UpdateAsync(Guid id, UpdatePhoneProfileRequest request, CancellationToken ct = default) => inner.UpdateAsync(id, request, ct);
        public Task<PhoneProfile> CloneAsync(Guid id, string? newName = null, CancellationToken ct = default) => inner.CloneAsync(id, newName, ct);
        public Task<bool> DeleteAsync(Guid id, bool force = false, CancellationToken ct = default) => inner.DeleteAsync(id, force, ct);
        public PhoneBootstrapInstallSummary? GetLastBootstrapSummary(Guid id) => inner.GetLastBootstrapSummary(id);
        public Task<PhoneBootstrapInstallSummary> RetryBootstrapAppsAsync(Guid id, CancellationToken ct = default) => inner.RetryBootstrapAppsAsync(id, ct);
        public Task<bool> StopAsync(Guid id, CancellationToken ct = default) => inner.StopAsync(id, ct);
        public Task<PhoneRuntimeSession> RebootAsync(Guid id, CancellationToken ct = default) => inner.RebootAsync(id, ct);
        public PhoneRuntimeSession? GetSession(Guid id) =>
            startedIds.Contains(id)
                ? new PhoneRuntimeSession(id, PhoneProviderType.RedroidDocker, PhoneStatus.Running, "adb://127.0.0.1:15555", null, DateTimeOffset.UtcNow)
                : null;
        public Task<PhoneTelemetry?> GetTelemetryAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<PhoneTelemetry?>(new PhoneTelemetry(10, 512, 2048, 95, true, "WiFi", 5, 10));
        public Task<IReadOnlyList<InstalledPhoneApp>> ListAppsAsync(Guid id, CancellationToken ct = default) => inner.ListAppsAsync(id, ct);
        public Task<InstalledPhoneApp> InstallAppAsync(Guid id, PhoneInstallAppRequest request, CancellationToken ct = default) => inner.InstallAppAsync(id, request, ct);
        public Task<bool> UninstallAppAsync(Guid id, string packageId, CancellationToken ct = default) => inner.UninstallAppAsync(id, packageId, ct);
        public Task SendInputAsync(Guid id, PhoneInputCommand command, CancellationToken ct = default) => inner.SendInputAsync(id, command, ct);
        public Task<PhoneScreenCaptureResult> CaptureScreenAsync(Guid id, CancellationToken ct = default) => inner.CaptureScreenAsync(id, ct);
        public Task<IReadOnlyList<PhoneEventLogEntry>> GetEventLogAsync(Guid id, CancellationToken ct = default) => inner.GetEventLogAsync(id, ct);
        public Task StopAllAsync(CancellationToken ct = default) => inner.StopAllAsync(ct);
    }

    private sealed class SetupTestEnv : IAsyncDisposable
    {
        private readonly string _tempDir;
        private readonly SqliteConnectionFactory _factory;

        public SqliteProxyRepository Proxies { get; }
        public SqliteGroupRepository Groups { get; }
        public SqliteTagRepository Tags { get; }
        public SqlitePhoneProviderRepository PhoneProviders { get; }
        public SqlitePhoneProfileRepository PhoneProfiles { get; }
        public MobileDeviceSpecGenerator SpecGen { get; } = new();
        public PhoneManagerService PhoneManager { get; }

        private SetupTestEnv(
            string tempDir,
            SqliteConnectionFactory factory,
            SqliteProxyRepository proxies,
            SqliteGroupRepository groups,
            SqliteTagRepository tags,
            SqlitePhoneProviderRepository phoneProviders,
            SqlitePhoneProfileRepository phoneProfiles,
            PhoneManagerService phoneManager)
        {
            _tempDir = tempDir;
            _factory = factory;
            Proxies = proxies;
            Groups = groups;
            Tags = tags;
            PhoneProviders = phoneProviders;
            PhoneProfiles = phoneProfiles;
            PhoneManager = phoneManager;
        }

        public static async Task<SetupTestEnv> CreateAsync()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"ui-setup-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "ui-setup.db")));
            await new DatabaseMigrator(factory).InitializeAsync();

            var proxies = new SqliteProxyRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var tags = new SqliteTagRepository(factory);
            var phoneProviders = new SqlitePhoneProviderRepository(factory);
            var phoneProfiles = new SqlitePhoneProfileRepository(factory);
            var pathProvider = new ProfileStoragePathProvider(Path.Combine(tempDir, "profiles"));
            var specGen = new MobileDeviceSpecGenerator();
            var phoneManager = new PhoneManagerService(
                phoneProviders,
                phoneProfiles,
                proxies,
                groups,
                tags,
                pathProvider,
                specGen,
                [new SimulatedPhoneProvider(pathProvider), .. Stage2StubPhoneProvider.CreateAll()]);

            return new SetupTestEnv(tempDir, factory, proxies, groups, tags, phoneProviders, phoneProfiles, phoneManager);
        }

        public async ValueTask DisposeAsync()
        {
            await PhoneManager.StopAllAsync();
            _factory.ClearPools();
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
    }
}
