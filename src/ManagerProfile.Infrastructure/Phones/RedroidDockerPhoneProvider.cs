using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Phones;

public sealed partial class RedroidDockerPhoneProvider : IPhoneProvider
{
    private const int MaxEventLogEntries = 200;
    private const string BinderModprobeHint =
        "sudo modprobe binder_linux devices=\"binder,hwbinder,vndbinder\"";

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly IProfileStoragePathProvider _storagePathProvider;
    private readonly IExternalCommandRunner _commandRunner;
    private readonly IPhoneProviderRepository? _providerRepository;
    private readonly ILocalProxyBridge? _proxyBridge;
    private readonly IScrcpyLauncher? _scrcpyLauncher;
    private readonly Func<bool> _isLinux;
    private readonly Func<bool> _binderExists;
    private readonly Func<bool> _driExists;
    private readonly Func<int, bool> _isPortAvailable;
    private readonly TimeSpan _bootPollInterval;

    private readonly ConcurrentDictionary<Guid, RedroidRuntime> _runtimes = new();
    private readonly ConcurrentDictionary<int, Guid> _allocatedPorts = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _phoneLocks = new();

    public RedroidDockerPhoneProvider(
        IProfileStoragePathProvider storagePathProvider,
        IExternalCommandRunner commandRunner,
        IPhoneProviderRepository? providerRepository = null,
        ILocalProxyBridge? proxyBridge = null,
        Func<bool>? isLinuxPredicate = null,
        Func<bool>? binderExistsPredicate = null,
        Func<int, bool>? isPortAvailablePredicate = null,
        TimeSpan? bootPollInterval = null,
        Func<bool>? driExistsPredicate = null,
        IScrcpyLauncher? scrcpyLauncher = null)
    {
        ArgumentNullException.ThrowIfNull(storagePathProvider);
        ArgumentNullException.ThrowIfNull(commandRunner);

        _storagePathProvider = storagePathProvider;
        _commandRunner = commandRunner;
        _providerRepository = providerRepository;
        _proxyBridge = proxyBridge;
        _scrcpyLauncher = scrcpyLauncher;
        _isLinux = isLinuxPredicate ?? OperatingSystem.IsLinux;
        _binderExists = binderExistsPredicate ?? DefaultBinderExists;
        _driExists = driExistsPredicate ?? DefaultDriExists;
        _isPortAvailable = isPortAvailablePredicate ?? DefaultIsPortAvailable;
        _bootPollInterval = bootPollInterval ?? TimeSpan.FromSeconds(1);
    }

    public PhoneProviderType ProviderType => PhoneProviderType.RedroidDocker;
    public PhoneOsSupport SupportedOs => PhoneOsSupport.Android;
    public PhoneProviderCapabilities Capabilities => PhoneProviderCapabilities.ForProviderType(PhoneProviderType.RedroidDocker);

    public event EventHandler<(Guid PhoneId, RedroidSetupStage Stage, string Message)>? SetupStageChanged;

    public static string GetContainerName(Guid phoneId) => $"mp-redroid-{phoneId:N}"[..19];

    public async Task<PhoneProviderTestResult> TestConnectionAsync(
        PhoneProviderConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var settings = RedroidProviderSettings.FromJson(config.CredentialsJson);
        var startedAt = DateTimeOffset.UtcNow;

        var infoResult = await _commandRunner.RunAsync(
            settings.DockerBinary,
            ["info", "--format", "{{.ServerVersion}}"],
            TimeSpan.FromSeconds(10),
            cancellationToken).ConfigureAwait(false);

        if (!infoResult.IsSuccess)
        {
            var errDetail = string.IsNullOrWhiteSpace(infoResult.StandardError)
                ? "Không thể kết nối Docker daemon."
                : infoResult.StandardError;
            return new PhoneProviderTestResult(
                Success: false,
                Message: $"Không thể kết nối Docker ({errDetail}). Hãy đảm bảo Docker daemon đang chạy và user đã thuộc nhóm 'docker' (sudo usermod -aG docker $USER).");
        }

        var serverVersion = string.IsNullOrWhiteSpace(infoResult.StandardOutputText)
            ? "OK"
            : infoResult.StandardOutputText;

        var warnings = new List<string>();
        if (_isLinux() && !_binderExists())
        {
            warnings.Add($"Thiếu kernel module binder (/dev/binderfs hoặc /dev/binder). Hãy chạy: {BinderModprobeHint}");
        }

        var inspectResult = await _commandRunner.RunAsync(
            settings.DockerBinary,
            ["image", "inspect", settings.ImageName, "--format", "{{.Id}}"],
            TimeSpan.FromSeconds(10),
            cancellationToken).ConfigureAwait(false);

        var imageNote = inspectResult.IsSuccess
            ? $"Image '{settings.ImageName}' đã có sẵn trên máy."
            : $"Image '{settings.ImageName}' chưa có local (sẽ tự động tải khi mở máy nếu bật AutoPullImage).";

        var (effectiveGpu, mountDri) = ResolveEffectiveGpuMode(settings, _isLinux(), _driExists());
        var gpuNote = _isLinux()
            ? (_driExists()
                ? $"GPU /dev/dri: Có (chế độ hiệu lực: {effectiveGpu}{(mountDri ? ", gắn --device /dev/dri" : "")})."
                : $"GPU /dev/dri: Không có (dùng chế độ phần mềm: {effectiveGpu}).")
            : $"GPU: {effectiveGpu}.";

        string scrcpyNote;
        if (_scrcpyLauncher is not null)
        {
            var avail = await _scrcpyLauncher.CheckAvailabilityAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            scrcpyNote = avail.IsAvailable
                ? $"Scrcpy: Sẵn sàng ({avail.ScrcpyVersion ?? "OK"})."
                : $"Scrcpy/ADB: Chưa cài (cài để đạt 60 FPS: {avail.InstallHint}).";
        }
        else
        {
            scrcpyNote = $"Scrcpy: Chưa kiểm tra (gợi ý cài: {ScrcpyLauncher.DefaultInstallHint}).";
        }

        var latencyMs = Math.Max(1, (int)(DateTimeOffset.UtcNow - startedAt).TotalMilliseconds);
        if (warnings.Count > 0)
        {
            return new PhoneProviderTestResult(
                Success: false,
                Message: $"Docker v{serverVersion} hoạt động nhưng thiếu điều kiện chạy Redroid: {string.Join(" ", warnings)} {imageNote} {gpuNote} {scrcpyNote}",
                LatencyMs: latencyMs);
        }

        return new PhoneProviderTestResult(
            Success: true,
            Message: $"Docker v{serverVersion} sẵn sàng. {gpuNote} {scrcpyNote} {imageNote}",
            LatencyMs: latencyMs);
    }

    public async Task<PhoneRuntimeSession> StartAsync(
        PhoneProfile phone,
        PhoneStartRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(phone);
        if (phone.OsType != PhoneOsType.Android)
        {
            throw new NotSupportedException(
                "Nhà cung cấp Android Docker (Redroid) chỉ hỗ trợ hệ điều hành Android (chưa hỗ trợ iOS).");
        }

        var gate = GetLock(phone.Id);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var settings = await LoadSettingsAsync(phone.ProviderId, cancellationToken).ConfigureAwait(false);
            var containerName = GetContainerName(phone.Id);
            if (_runtimes.TryGetValue(phone.Id, out var active) && active.Status == PhoneStatus.Running)
            {
                var aliveRes = await _commandRunner.RunAsync(
                    active.DockerBinary,
                    ["inspect", "-f", "{{.State.Running}}", active.ContainerName],
                    TimeSpan.FromSeconds(5),
                    cancellationToken).ConfigureAwait(false);

                if (aliveRes.IsSuccess &&
                    string.Equals(aliveRes.StandardOutputText.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                {
                    return active.ToSession();
                }

                // Stale cached runtime (container died or docker daemon restarted): clean up cleanly before re-booting.
                await active.DisposeProxySessionAsync().ConfigureAwait(false);
                ReleasePort(active.AdbPort);
                active.Status = PhoneStatus.Stopped;
                active.ControlEndpoint = string.Empty;
                active.ProxyLocalPort = null;
                active.NetworkMode = ProfileNetworkMode.Direct;
                active.VpnNetworkLabel = null;
                active.StartedAtUtc = null;
            }
            var dataDir = ResolveAndroidDataDirectory(phone);
            Directory.CreateDirectory(dataDir);

            // Auto-pull image if missing locally.
            var inspect = await _commandRunner.RunAsync(
                settings.DockerBinary,
                ["image", "inspect", settings.ImageName, "--format", "{{.Id}}"],
                TimeSpan.FromSeconds(15),
                cancellationToken).ConfigureAwait(false);

            if (!inspect.IsSuccess)
            {
                if (!settings.AutoPullImage)
                {
                    throw new InvalidOperationException(
                        $"Chưa có image Redroid '{settings.ImageName}' trên máy và AutoPullImage đang tắt.");
                }

                var pull = await _commandRunner.RunAsync(
                    settings.DockerBinary,
                    ["pull", settings.ImageName],
                    TimeSpan.FromMinutes(10),
                    cancellationToken).ConfigureAwait(false);

                if (!pull.IsSuccess)
                {
                    throw new InvalidOperationException(
                        $"Không thể tải image Redroid '{settings.ImageName}': {pull.StandardError}");
                }
            }

            // Cleanup stale container with identical name if left over.
            await _commandRunner.RunAsync(
                settings.DockerBinary,
                ["rm", "-f", containerName],
                TimeSpan.FromSeconds(15),
                cancellationToken).ConfigureAwait(false);

            var adbPort = AllocatePort(phone.Id, settings);
            var runtime = new RedroidRuntime(phone.Id, containerName, settings.DockerBinary, adbPort, phone.DeviceSpec, phone.RamMode);
            runtime.Status = PhoneStatus.Booting;
            runtime.AddEvent("Lifecycle", $"Đang khởi động container {containerName} ({settings.ImageName}) tại cổng {adbPort}...");
            _runtimes[phone.Id] = runtime;
            RaiseSetupStage(phone.Id, RedroidSetupStage.StartingContainer, $"Đang khởi chạy container {containerName}...");

            var useSimulatedSim = request?.UseSimulatedSim ?? phone.UseSimulatedSim;
            var runArgs = BuildDockerRunArguments(
                containerName,
                dataDir,
                adbPort,
                phone.DeviceSpec,
                settings,
                _isLinux(),
                _driExists(),
                phone.RamMode,
                useSimulatedSim);
            var runResult = await _commandRunner.RunAsync(
                settings.DockerBinary,
                runArgs,
                TimeSpan.FromSeconds(30),
                cancellationToken).ConfigureAwait(false);

            if (!runResult.IsSuccess)
            {
                ReleasePort(adbPort);
                _runtimes.TryRemove(phone.Id, out _);
                throw new InvalidOperationException(
                    $"Không thể khởi chạy container Redroid '{containerName}': {runResult.StandardError}");
            }

            try
            {
                RaiseSetupStage(phone.Id, RedroidSetupStage.WaitingForBoot, "Đang chờ hệ điều hành Android khởi động xong...");
                await WaitForBootCompletedAsync(runtime, TimeSpan.FromSeconds(settings.BootTimeoutSeconds), cancellationToken)
                    .ConfigureAwait(false);

                await ApplyRamModePostBootTweaksAsync(runtime, cancellationToken).ConfigureAwait(false);
                await ApplyGeoIpOverridesAsync(runtime, request?.TimezoneOverride, request?.LocaleOverride, cancellationToken).ConfigureAwait(false);

                var effectiveMode = request?.NetworkMode ?? (
                    request?.VpnLocalPort.HasValue == true
                        ? ProfileNetworkMode.Vpn
                        : request?.Proxy is { ProxyType: not ProxyType.Direct }
                            ? ProfileNetworkMode.Proxy
                            : ProfileNetworkMode.Direct);

                var proxyLocalPort = await ApplyNetworkAsync(runtime, effectiveMode, request?.Proxy, request?.VpnProfile, request?.VpnLocalPort, cancellationToken)
                    .ConfigureAwait(false);
                runtime.NetworkMode = effectiveMode;
                runtime.VpnNetworkLabel = effectiveMode == ProfileNetworkMode.Vpn && request?.VpnProfile is not null
                    ? VpnNetworkLabelFormatter.FormatVpnBadge(request.VpnProfile)
                    : (effectiveMode == ProfileNetworkMode.Vpn ? "VPN" : null);
                runtime.ProxyLocalPort = proxyLocalPort;
                runtime.StartedAtUtc = DateTimeOffset.UtcNow;
                runtime.ControlEndpoint = $"adb://127.0.0.1:{adbPort}";
                runtime.Status = PhoneStatus.Running;
                runtime.AddEvent("Lifecycle", $"Android đã boot xong tại {runtime.ControlEndpoint}.");
                RaiseSetupStage(phone.Id, RedroidSetupStage.Ready, "Android đã sẵn sàng.");
                return runtime.ToSession();
            }
            catch
            {
                await CleanupFailedContainerAsync(runtime).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> StopAsync(Guid phoneId, CancellationToken cancellationToken = default)
    {
        var gate = GetLock(phoneId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_scrcpyLauncher is not null)
            {
                try
                {
                    await _scrcpyLauncher.CloseAsync(phoneId, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            if (!_runtimes.TryGetValue(phoneId, out var runtime))
            {
                var settings = await LoadSettingsAsync(BuiltInPhoneProviders.RedroidDockerId, CancellationToken.None).ConfigureAwait(false);
                var orphanName = GetContainerName(phoneId);
                try
                {
                    var inspectRes = await _commandRunner.RunAsync(
                        settings.DockerBinary,
                        ["inspect", orphanName],
                        TimeSpan.FromSeconds(5),
                        CancellationToken.None).ConfigureAwait(false);
                    if (inspectRes.IsSuccess)
                    {
                        await _commandRunner.RunAsync(
                            settings.DockerBinary,
                            ["stop", "-t", "5", orphanName],
                            TimeSpan.FromSeconds(15),
                            CancellationToken.None).ConfigureAwait(false);
                        await _commandRunner.RunAsync(
                            settings.DockerBinary,
                            ["rm", "-f", orphanName],
                            TimeSpan.FromSeconds(15),
                            CancellationToken.None).ConfigureAwait(false);
                        return true;
                    }
                }
                catch
                {
                }

                return false;
            }

            try
            {
                try
                {
                    await _commandRunner.RunAsync(
                        runtime.DockerBinary,
                        ["stop", "-t", "5", runtime.ContainerName],
                        TimeSpan.FromSeconds(15),
                        cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort stop; proceed to forced removal and resource cleanup.
                }

                try
                {
                    await _commandRunner.RunAsync(
                        runtime.DockerBinary,
                        ["rm", "-f", runtime.ContainerName],
                        TimeSpan.FromSeconds(15),
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort force remove; container may already be absent or daemon stopped.
                }

                try
                {
                    await _commandRunner.RunAsync(
                        ScrcpyLauncher.DefaultAdbBinary,
                        ["disconnect", $"127.0.0.1:{runtime.AdbPort}"],
                        TimeSpan.FromSeconds(5),
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // adb may not be installed or endpoint already disconnected.
                }
            }
            finally
            {
                await runtime.DisposeProxySessionAsync().ConfigureAwait(false);
                ReleasePort(runtime.AdbPort);
                runtime.Status = PhoneStatus.Stopped;
                runtime.ControlEndpoint = string.Empty;
                runtime.ProxyLocalPort = null;
                runtime.NetworkMode = ProfileNetworkMode.Direct;
                runtime.VpnNetworkLabel = null;
                runtime.StartedAtUtc = null;
                runtime.AddEvent("Lifecycle", $"Đã dừng container {runtime.ContainerName} (giữ nguyên dữ liệu /data).");
            }

            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<PhoneRuntimeSession> RebootAsync(Guid phoneId, CancellationToken cancellationToken = default)
    {
        var gate = GetLock(phoneId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var runtime = GetRequiredRuntime(phoneId);
            runtime.Status = PhoneStatus.Rebooting;
            runtime.AddEvent("Lifecycle", $"Đang khởi động lại container {runtime.ContainerName}...");

            var restartResult = await _commandRunner.RunAsync(
                runtime.DockerBinary,
                ["restart", runtime.ContainerName],
                TimeSpan.FromSeconds(30),
                cancellationToken).ConfigureAwait(false);

            if (!restartResult.IsSuccess)
            {
                runtime.Status = PhoneStatus.Error;
                throw new InvalidOperationException(
                    $"Không thể khởi động lại container '{runtime.ContainerName}': {restartResult.StandardError}");
            }

            var settings = await LoadSettingsAsync(BuiltInPhoneProviders.RedroidDockerId, cancellationToken).ConfigureAwait(false);
            await WaitForBootCompletedAsync(runtime, TimeSpan.FromSeconds(settings.BootTimeoutSeconds), cancellationToken)
                .ConfigureAwait(false);
            await ApplyRamModePostBootTweaksAsync(runtime, cancellationToken).ConfigureAwait(false);

            runtime.StartedAtUtc = DateTimeOffset.UtcNow;
            runtime.ControlEndpoint = $"adb://127.0.0.1:{runtime.AdbPort}";
            runtime.Status = PhoneStatus.Running;
            runtime.AddEvent("Lifecycle", "Khởi động lại Android hoàn tất.");
            return runtime.ToSession();
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<PhoneTelemetry> GetTelemetryAsync(Guid phoneId, CancellationToken cancellationToken = default)
    {
        var runtime = GetRequiredRuntime(phoneId);
        var defaultRamTotalMb = Math.Max(1024, runtime.DeviceSpec.RamGb * 1024);

        var statsTask = _commandRunner.RunAsync(
            runtime.DockerBinary,
            ["stats", "--no-stream", "--format", "{{.CPUPerc}}|{{.MemUsage}}", runtime.ContainerName],
            TimeSpan.FromSeconds(10),
            cancellationToken);

        var batteryTask = _commandRunner.RunAsync(
            runtime.DockerBinary,
            ["exec", runtime.ContainerName, "dumpsys", "battery"],
            TimeSpan.FromSeconds(10),
            cancellationToken);

        await Task.WhenAll(statsTask, batteryTask).ConfigureAwait(false);

        var cpuPercent = 0.0;
        var ramUsedMb = 0;
        var ramTotalMb = defaultRamTotalMb;
        var statsResult = await statsTask.ConfigureAwait(false);
        if (statsResult.IsSuccess && !string.IsNullOrWhiteSpace(statsResult.StandardOutputText))
        {
            (cpuPercent, ramUsedMb, ramTotalMb) = ParseDockerStats(statsResult.StandardOutputText, defaultRamTotalMb);
        }

        var batteryPercent = 100;
        var isCharging = true;
        var batteryResult = await batteryTask.ConfigureAwait(false);
        if (batteryResult.IsSuccess && !string.IsNullOrWhiteSpace(batteryResult.StandardOutputText))
        {
            (batteryPercent, isCharging) = ParseBatteryDump(batteryResult.StandardOutputText);
        }

        var uptime = runtime.StartedAtUtc.HasValue
            ? Math.Max(0, (long)(DateTimeOffset.UtcNow - runtime.StartedAtUtc.Value).TotalSeconds)
            : 0L;

        return new PhoneTelemetry(
            CpuPercent: cpuPercent,
            RamUsedMb: ramUsedMb,
            RamTotalMb: ramTotalMb,
            BatteryPercent: batteryPercent,
            IsCharging: isCharging,
            NetworkType: runtime.NetworkMode == ProfileNetworkMode.Vpn && !string.IsNullOrWhiteSpace(runtime.VpnNetworkLabel)
                ? runtime.VpnNetworkLabel
                : "WiFi/ETH",
            SignalStrength: 5,
            UptimeSeconds: uptime);
    }

    public async Task<IReadOnlyList<InstalledPhoneApp>> ListAppsAsync(
        Guid phoneId,
        CancellationToken cancellationToken = default)
    {
        var runtime = GetRequiredRuntime(phoneId);
        var now = DateTimeOffset.UtcNow;

        var userRes = await _commandRunner.RunAsync(
            runtime.DockerBinary,
            ["exec", runtime.ContainerName, "pm", "list", "packages", "-3"],
            TimeSpan.FromSeconds(15),
            cancellationToken).ConfigureAwait(false);

        var sysRes = await _commandRunner.RunAsync(
            runtime.DockerBinary,
            ["exec", runtime.ContainerName, "pm", "list", "packages", "-s"],
            TimeSpan.FromSeconds(15),
            cancellationToken).ConfigureAwait(false);

        var apps = new List<InstalledPhoneApp>();
        if (userRes.IsSuccess)
        {
            apps.AddRange(ParsePackageList(userRes.StandardOutputText, isSystemApp: false, now));
        }

        if (sysRes.IsSuccess)
        {
            apps.AddRange(ParsePackageList(sysRes.StandardOutputText, isSystemApp: true, now));
        }

        return apps;
    }

    public async Task<InstalledPhoneApp> InstallAppAsync(
        Guid phoneId,
        PhoneInstallAppRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SourcePath))
        {
            throw new ArgumentException("Vui lòng chọn file .apk trên máy host để cài đặt vào Redroid.", nameof(request));
        }

        var apkPath = request.SourcePath.Trim();
        if (!File.Exists(apkPath))
        {
            throw new FileNotFoundException($"Không tìm thấy file APK: '{apkPath}'.", apkPath);
        }

        var runtime = GetRequiredRuntime(phoneId);
        var tempExtractDir = Path.Combine(Path.GetTempPath(), $"mp-split-{Guid.NewGuid():N}");
        IReadOnlyList<string> splitFiles = [];
        try
        {
            splitFiles = ExtractSplitApksIfArchive(apkPath, tempExtractDir);
            if (splitFiles.Count > 0)
            {
                await InstallSplitApksAsync(runtime, splitFiles, apkPath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await InstallSingleApkAsync(runtime, apkPath, cancellationToken).ConfigureAwait(false);
            }

            var displayName = string.IsNullOrWhiteSpace(request.DisplayName)
                ? Path.GetFileNameWithoutExtension(apkPath)
                : request.DisplayName.Trim();
            var pkgId = string.IsNullOrWhiteSpace(request.PackageId)
                ? Path.GetFileNameWithoutExtension(apkPath)
                : request.PackageId.Trim();

            var app = new InstalledPhoneApp(
                PackageId: pkgId,
                DisplayName: displayName,
                Version: string.IsNullOrWhiteSpace(request.Version) ? "APK" : request.Version.Trim(),
                IsSystemApp: false,
                InstalledAtUtc: DateTimeOffset.UtcNow);
            var modeTag = splitFiles.Count > 0 ? $" ({splitFiles.Count} split APK)" : string.Empty;
            runtime.AddEvent("App", $"Đã cài đặt '{Path.GetFileName(apkPath)}'{modeTag} thành công.");
            return app;
        }
        finally
        {
            TryDeleteHostDirectory(tempExtractDir);
        }
    }

    private async Task InstallSingleApkAsync(
        RedroidRuntime runtime,
        string apkPath,
        CancellationToken cancellationToken)
    {
        const string remoteTmpApk = "/data/local/tmp/install.apk";

        var copyRes = await _commandRunner.RunAsync(
            runtime.DockerBinary,
            ["cp", apkPath, $"{runtime.ContainerName}:{remoteTmpApk}"],
            TimeSpan.FromMinutes(2),
            cancellationToken).ConfigureAwait(false);

        if (!copyRes.IsSuccess)
        {
            throw new InvalidOperationException($"Không thể copy file APK vào container: {copyRes.StandardError}");
        }

        try
        {
            var installRes = await _commandRunner.RunAsync(
                runtime.DockerBinary,
                ["exec", runtime.ContainerName, "pm", "install", "-r", remoteTmpApk],
                TimeSpan.FromMinutes(3),
                cancellationToken).ConfigureAwait(false);

            if (!installRes.IsSuccess || installRes.StandardOutputText.Contains("Failure", StringComparison.OrdinalIgnoreCase))
            {
                var reason = FirstNonEmpty(installRes.StandardError, installRes.StandardOutputText);
                throw new InvalidOperationException(TranslateAdbInstallError(reason));
            }
        }
        finally
        {
            await _commandRunner.RunAsync(
                runtime.DockerBinary,
                ["exec", runtime.ContainerName, "rm", "-f", remoteTmpApk],
                TimeSpan.FromSeconds(10),
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task InstallSplitApksAsync(
        RedroidRuntime runtime,
        IReadOnlyList<string> splitFiles,
        string originalPackagePath,
        CancellationToken cancellationToken)
    {
        const string remoteSplitDir = "/data/local/tmp/split_install";
        string? sessionId = null;

        await _commandRunner.RunAsync(
            runtime.DockerBinary,
            ["exec", runtime.ContainerName, "rm", "-rf", remoteSplitDir],
            TimeSpan.FromSeconds(10),
            cancellationToken).ConfigureAwait(false);

        var mkdirRes = await _commandRunner.RunAsync(
            runtime.DockerBinary,
            ["exec", runtime.ContainerName, "mkdir", "-p", remoteSplitDir],
            TimeSpan.FromSeconds(10),
            cancellationToken).ConfigureAwait(false);

        if (!mkdirRes.IsSuccess)
        {
            throw new InvalidOperationException($"Không thể tạo thư mục tạm split APK trong container: {mkdirRes.StandardError}");
        }

        try
        {
            var remoteEntries = new List<(string Name, string RemotePath, long SizeBytes)>(splitFiles.Count);
            for (var i = 0; i < splitFiles.Count; i++)
            {
                var hostFile = splitFiles[i];
                var entryName = $"{i}.apk";
                var remotePath = $"{remoteSplitDir}/{entryName}";
                var copyRes = await _commandRunner.RunAsync(
                    runtime.DockerBinary,
                    ["cp", hostFile, $"{runtime.ContainerName}:{remotePath}"],
                    TimeSpan.FromMinutes(2),
                    cancellationToken).ConfigureAwait(false);

                if (!copyRes.IsSuccess)
                {
                    throw new InvalidOperationException(
                        $"Không thể copy phần split APK '{Path.GetFileName(hostFile)}' từ '{Path.GetFileName(originalPackagePath)}': {copyRes.StandardError}");
                }

                remoteEntries.Add((entryName, remotePath, new FileInfo(hostFile).Length));
            }

            var createRes = await _commandRunner.RunAsync(
                runtime.DockerBinary,
                ["exec", runtime.ContainerName, "pm", "install-create", "-r"],
                TimeSpan.FromSeconds(30),
                cancellationToken).ConfigureAwait(false);

            if (!createRes.IsSuccess)
            {
                var reason = FirstNonEmpty(createRes.StandardError, createRes.StandardOutputText);
                throw new InvalidOperationException(TranslateAdbInstallError(reason));
            }

            var sessionMatch = InstallSessionIdRegex().Match(createRes.StandardOutputText);
            if (!sessionMatch.Success)
            {
                throw new InvalidOperationException(
                    $"Không đọc được session id từ lệnh pm install-create: {createRes.StandardOutputText}");
            }

            sessionId = sessionMatch.Groups[1].Value;

            foreach (var (name, remotePath, sizeBytes) in remoteEntries)
            {
                var writeRes = await _commandRunner.RunAsync(
                    runtime.DockerBinary,
                    [
                        "exec", runtime.ContainerName,
                        "pm", "install-write",
                        "-S", sizeBytes.ToString(CultureInfo.InvariantCulture),
                        sessionId,
                        name,
                        remotePath,
                    ],
                    TimeSpan.FromMinutes(2),
                    cancellationToken).ConfigureAwait(false);

                if (!writeRes.IsSuccess || writeRes.StandardOutputText.Contains("Failure", StringComparison.OrdinalIgnoreCase))
                {
                    var reason = FirstNonEmpty(writeRes.StandardError, writeRes.StandardOutputText);
                    throw new InvalidOperationException(TranslateAdbInstallError(reason));
                }
            }

            var commitRes = await _commandRunner.RunAsync(
                runtime.DockerBinary,
                ["exec", runtime.ContainerName, "pm", "install-commit", sessionId],
                TimeSpan.FromMinutes(3),
                cancellationToken).ConfigureAwait(false);

            if (!commitRes.IsSuccess || commitRes.StandardOutputText.Contains("Failure", StringComparison.OrdinalIgnoreCase))
            {
                var reason = FirstNonEmpty(commitRes.StandardError, commitRes.StandardOutputText);
                throw new InvalidOperationException(TranslateAdbInstallError(reason));
            }

            sessionId = null; // Committed cleanly; no need to abandon.
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                await _commandRunner.RunAsync(
                    runtime.DockerBinary,
                    ["exec", runtime.ContainerName, "pm", "install-abandon", sessionId],
                    TimeSpan.FromSeconds(10),
                    CancellationToken.None).ConfigureAwait(false);
            }

            await _commandRunner.RunAsync(
                runtime.DockerBinary,
                ["exec", runtime.ContainerName, "rm", "-rf", remoteSplitDir],
                TimeSpan.FromSeconds(10),
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    internal static IReadOnlyList<string> ExtractSplitApksIfArchive(string sourcePath, string extractDirectory)
    {
        var ext = Path.GetExtension(sourcePath);
        var isExplicitBundle = string.Equals(ext, ".xapk", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(ext, ".apkm", StringComparison.OrdinalIgnoreCase);

        ZipArchive archive;
        try
        {
            archive = ZipFile.OpenRead(sourcePath);
        }
        catch (InvalidDataException) when (isExplicitBundle)
        {
            throw new InvalidOperationException(TranslateAdbInstallError("INSTALL_PARSE_FAILED_NOT_APK"));
        }
        catch (InvalidDataException)
        {
            // Non-ZIP single file — let pm install report the exact Android parser error.
            return [];
        }

        using (archive)
        {
            var apkEntries = archive.Entries
                .Where(e =>
                    !string.IsNullOrEmpty(e.Name) &&
                    e.Name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) &&
                    !e.FullName.Contains("__MACOSX", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var hasRootManifest = archive.Entries.Any(e =>
                string.Equals(e.FullName, "AndroidManifest.xml", StringComparison.OrdinalIgnoreCase));

            if (!isExplicitBundle && (hasRootManifest || apkEntries.Length == 0))
            {
                return [];
            }

            if (apkEntries.Length == 0)
            {
                throw new InvalidOperationException(
                    $"Gói '{Path.GetFileName(sourcePath)}' không chứa file .apk con hợp lệ nào.");
            }

            Directory.CreateDirectory(extractDirectory);
            var extracted = new List<string>(apkEntries.Length);
            for (var i = 0; i < apkEntries.Length; i++)
            {
                var destPath = Path.Combine(extractDirectory, $"{i}.apk");
                apkEntries[i].ExtractToFile(destPath, overwrite: true);
                extracted.Add(destPath);
            }

            return extracted;
        }
    }

    public static string TranslateAdbInstallError(string? rawError)
    {
        var raw = string.IsNullOrWhiteSpace(rawError) ? "Lỗi không xác định khi cài APK." : rawError.Trim();

        if (raw.Contains("INSTALL_FAILED_NO_MATCHING_ABIS", StringComparison.OrdinalIgnoreCase))
        {
            return "Ứng dụng thiếu thư viện ARM (INSTALL_FAILED_NO_MATCHING_ABIS) — image Redroid cần libndk_translation (dùng scripts/build-redroid-arm.sh) hoặc file .apk hỗ trợ x86_64.";
        }

        if (raw.Contains("INSTALL_PARSE_FAILED_NOT_APK", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("INSTALL_FAILED_INVALID_APK", StringComparison.OrdinalIgnoreCase))
        {
            return "File tải về không phải APK hợp lệ (INSTALL_PARSE_FAILED_NOT_APK — có thể bị trang HTML/Cloudflare chặn). Hãy chọn file .apk cục bộ.";
        }

        if (raw.Contains("INSTALL_FAILED_MISSING_SPLIT", StringComparison.OrdinalIgnoreCase))
        {
            return "File APK bị thiếu phần tách (INSTALL_FAILED_MISSING_SPLIT). Hãy dùng file .xapk / .apkm đầy đủ.";
        }

        if (raw.Contains("INSTALL_FAILED_INSUFFICIENT_STORAGE", StringComparison.OrdinalIgnoreCase))
        {
            return "Container Android không đủ dung lượng trống (INSTALL_FAILED_INSUFFICIENT_STORAGE).";
        }

        if (raw.Contains("INSTALL_FAILED_VERSION_DOWNGRADE", StringComparison.OrdinalIgnoreCase))
        {
            return "Thiết bị đã cài sẵn phiên bản mới hơn (INSTALL_FAILED_VERSION_DOWNGRADE).";
        }

        if (raw.Contains("INSTALL_FAILED_UPDATE_INCOMPATIBLE", StringComparison.OrdinalIgnoreCase))
        {
            return "Xung đột chữ ký với phiên bản đã cài sẵn (INSTALL_FAILED_UPDATE_INCOMPATIBLE). Hãy gỡ bản cũ trước khi cài lại.";
        }

        if (raw.Contains("INSTALL_FAILED_OLDER_SDK", StringComparison.OrdinalIgnoreCase))
        {
            return "Phiên bản Android của container cũ hơn mức yêu cầu của ứng dụng (INSTALL_FAILED_OLDER_SDK).";
        }

        if (raw.Contains("INSTALL_FAILED_ALREADY_EXISTS", StringComparison.OrdinalIgnoreCase))
        {
            return "Ứng dụng đã tồn tại trên thiết bị (INSTALL_FAILED_ALREADY_EXISTS).";
        }

        return $"Cài đặt APK thất bại: {raw}";
    }

    private static string FirstNonEmpty(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) ? a : (b ?? string.Empty);

    private static void TryDeleteHostDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }

    public async Task<bool> UninstallAppAsync(
        Guid phoneId,
        string packageId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(packageId))
        {
            throw new ArgumentException("PackageId cannot be empty.", nameof(packageId));
        }

        var runtime = GetRequiredRuntime(phoneId);
        var pkg = packageId.Trim();
        var result = await _commandRunner.RunAsync(
            runtime.DockerBinary,
            ["exec", runtime.ContainerName, "pm", "uninstall", pkg],
            TimeSpan.FromSeconds(30),
            cancellationToken).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return false;
        }

        var ok = result.StandardOutputText.Contains("Success", StringComparison.OrdinalIgnoreCase) ||
                 !result.StandardOutputText.Contains("Failure", StringComparison.OrdinalIgnoreCase);
        if (ok)
        {
            runtime.AddEvent("App", $"Đã gỡ cài đặt ứng dụng '{pkg}'.");
        }

        return ok;
    }

    public async Task SendInputAsync(
        Guid phoneId,
        PhoneInputCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var runtime = GetRequiredRuntime(phoneId);
        if (runtime.Status != PhoneStatus.Running)
        {
            throw new InvalidOperationException($"Thiết bị Redroid '{phoneId}' chưa ở trạng thái Running.");
        }

        switch (command.CommandType)
        {
            case PhoneInputCommandType.Tap:
                if (!command.X.HasValue || !command.Y.HasValue)
                    throw new ArgumentException("Tap requires X and Y coordinates.", nameof(command));
                await ExecAndCheckAsync(
                    runtime,
                    ["input", "tap", command.X.Value.ToString(CultureInfo.InvariantCulture), command.Y.Value.ToString(CultureInfo.InvariantCulture)],
                    cancellationToken).ConfigureAwait(false);
                runtime.AddEvent("Input", $"Tap ({command.X.Value}, {command.Y.Value})");
                break;

            case PhoneInputCommandType.Swipe:
                if (!command.X.HasValue || !command.Y.HasValue || !command.EndX.HasValue || !command.EndY.HasValue)
                    throw new ArgumentException("Swipe requires X, Y, EndX, EndY.", nameof(command));
                var duration = Math.Clamp(command.DurationMs ?? 300, 50, 5000);
                await ExecAndCheckAsync(
                    runtime,
                    [
                        "input", "swipe",
                        command.X.Value.ToString(CultureInfo.InvariantCulture),
                        command.Y.Value.ToString(CultureInfo.InvariantCulture),
                        command.EndX.Value.ToString(CultureInfo.InvariantCulture),
                        command.EndY.Value.ToString(CultureInfo.InvariantCulture),
                        duration.ToString(CultureInfo.InvariantCulture),
                    ],
                    cancellationToken).ConfigureAwait(false);
                runtime.AddEvent("Input", $"Swipe ({command.X.Value},{command.Y.Value})->({command.EndX.Value},{command.EndY.Value})");
                break;

            case PhoneInputCommandType.Text:
                if (string.IsNullOrEmpty(command.Text))
                    throw new ArgumentException("Text requires non-empty text.", nameof(command));
                var escaped = EscapeAndroidInputText(command.Text);
                await ExecAndCheckAsync(runtime, ["input", "text", escaped], cancellationToken).ConfigureAwait(false);
                runtime.AddEvent("Input", $"Text \"{command.Text}\"");
                break;

            case PhoneInputCommandType.KeyEvent:
                if (!command.KeyEvent.HasValue || !Enum.IsDefined(command.KeyEvent.Value))
                    throw new ArgumentException("KeyEvent requires a valid key.", nameof(command));

                if (command.KeyEvent.Value == PhoneKeyEvent.Rotate)
                {
                    var nextRotation = runtime.Orientation == PhoneScreenOrientation.Portrait ? 1 : 0;
                    await ExecAndCheckAsync(runtime, ["settings", "put", "system", "accelerometer_rotation", "0"], cancellationToken).ConfigureAwait(false);
                    await ExecAndCheckAsync(runtime, ["settings", "put", "system", "user_rotation", nextRotation.ToString(CultureInfo.InvariantCulture)], cancellationToken).ConfigureAwait(false);
                    runtime.Orientation = nextRotation == 1 ? PhoneScreenOrientation.Landscape : PhoneScreenOrientation.Portrait;
                    runtime.AddEvent("Input", $"Key Rotate -> {runtime.Orientation}");
                }
                else
                {
                    var keyCode = MapAndroidKeyCode(command.KeyEvent.Value);
                    await ExecAndCheckAsync(runtime, ["input", "keyevent", keyCode.ToString(CultureInfo.InvariantCulture)], cancellationToken).ConfigureAwait(false);
                    runtime.AddEvent("Input", $"Key {command.KeyEvent.Value} ({keyCode})");
                }
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(command), command.CommandType, "Unsupported input command type.");
        }
    }

    public async Task<PhoneScreenCaptureResult> CaptureScreenAsync(
        Guid phoneId,
        CancellationToken cancellationToken = default)
    {
        var runtime = GetRequiredRuntime(phoneId);
        var result = await _commandRunner.RunAsync(
            runtime.DockerBinary,
            ["exec", runtime.ContainerName, "screencap", "-p"],
            TimeSpan.FromSeconds(10),
            cancellationToken).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"Không thể chụp màn hình Redroid: {result.StandardError}");
        }

        if (result.StandardOutputBytes.Length < 24 ||
            !result.StandardOutputBytes.AsSpan(0, 8).SequenceEqual(PngSignature))
        {
            throw new InvalidDataException("Dữ liệu screencap -p trả về không phải ảnh PNG hợp lệ.");
        }

        var width = BinaryPrimitives.ReadInt32BigEndian(result.StandardOutputBytes.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(result.StandardOutputBytes.AsSpan(20, 4));
        var orientation = width > height ? PhoneScreenOrientation.Landscape : PhoneScreenOrientation.Portrait;
        runtime.Orientation = orientation;

        return new PhoneScreenCaptureResult(
            PngBytes: result.StandardOutputBytes,
            Width: width,
            Height: height,
            Orientation: orientation,
            CapturedAtUtc: DateTimeOffset.UtcNow);
    }

    public Task<IReadOnlyList<PhoneEventLogEntry>> GetEventLogAsync(
        Guid phoneId,
        CancellationToken cancellationToken = default)
    {
        if (!_runtimes.TryGetValue(phoneId, out var runtime))
        {
            return Task.FromResult<IReadOnlyList<PhoneEventLogEntry>>([]);
        }

        return Task.FromResult(runtime.SnapshotEvents());
    }

    public static string EscapeAndroidInputText(string raw)
    {
        var sb = new StringBuilder(raw.Length * 2);
        foreach (var ch in raw)
        {
            switch (ch)
            {
                case ' ':
                    sb.Append("%s");
                    break;
                case '\\':
                case '"':
                case '\'':
                case '&':
                case '|':
                case ';':
                case '(':
                case ')':
                case '<':
                case '>':
                case '$':
                case '`':
                case '!':
                case '*':
                case '?':
                case '~':
                    sb.Append('\\');
                    sb.Append(ch);
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }

        return sb.ToString();
    }

    public static int MapAndroidKeyCode(PhoneKeyEvent keyEvent) => keyEvent switch
    {
        PhoneKeyEvent.Home => 3,
        PhoneKeyEvent.Back => 4,
        PhoneKeyEvent.Recents => 187,
        PhoneKeyEvent.Power => 26,
        PhoneKeyEvent.VolumeUp => 24,
        PhoneKeyEvent.VolumeDown => 25,
        _ => throw new ArgumentOutOfRangeException(nameof(keyEvent), keyEvent, "Unsupported Android key event."),
    };

    public static (string EffectiveMode, bool MountDriDevice) ResolveEffectiveGpuMode(
        RedroidProviderSettings settings,
        bool isLinux,
        bool driExists)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var requested = settings.GpuMode?.Trim().ToLowerInvariant() ?? RedroidProviderSettings.DefaultGpuMode;

        return requested switch
        {
            "host" => ("host", isLinux && driExists),
            "guest" => ("guest", false),
            _ => isLinux && driExists ? ("host", true) : ("guest", false),
        };
    }

    internal static IReadOnlyList<string> BuildDockerRunArguments(
        string containerName,
        string dataDir,
        int adbPort,
        MobileDeviceSpec spec,
        RedroidProviderSettings settings,
        bool isLinux = false,
        bool driExists = false,
        PhoneRamOptimizationMode ramMode = PhoneRamOptimizationMode.Balanced,
        bool useSimulatedSim = false)
    {
        var baseWidth = settings.OverrideDisplayWidth is > 0
            ? settings.OverrideDisplayWidth.Value
            : (spec.ScreenWidth > 0 ? spec.ScreenWidth : 1080);
        var baseHeight = settings.OverrideDisplayHeight is > 0
            ? settings.OverrideDisplayHeight.Value
            : (spec.ScreenHeight > 0 ? spec.ScreenHeight : 2340);
        var baseDpi = settings.OverrideDisplayDpi is > 0
            ? settings.OverrideDisplayDpi.Value
            : (spec.DensityDpi > 0 ? spec.DensityDpi : 420);

        int width = baseWidth;
        int height = baseHeight;
        int dpi = baseDpi;
        string? memoryLimit = null;
        string? heapGrowth = null;
        string? heapSize = null;
        bool lowRam = false;

        switch (ramMode)
        {
            case PhoneRamOptimizationMode.Balanced:
                if (width > 720 || height > 1280)
                {
                    width = 720;
                    height = 1280;
                    dpi = Math.Min(dpi, 320);
                }
                memoryLimit = "1536m";
                heapGrowth = "192m";
                heapSize = "384m";
                break;

            case PhoneRamOptimizationMode.UltraLowRam:
                width = 540;
                height = 960;
                dpi = 240;
                memoryLimit = "1152m";
                heapGrowth = "128m";
                heapSize = "256m";
                lowRam = true;
                break;
        }

        var brand = string.IsNullOrWhiteSpace(spec.Brand) ? "Samsung" : spec.Brand;
        var model = string.IsNullOrWhiteSpace(spec.Model) ? "SM-S921B" : spec.Model;
        var (effectiveGpuMode, mountDri) = ResolveEffectiveGpuMode(settings, isLinux, driExists);

        var args = new List<string>
        {
            "run", "-d",
            "--privileged",
            "--name", containerName,
            "--add-host=host.docker.internal:host-gateway",
        };

        if (!string.IsNullOrEmpty(memoryLimit))
        {
            args.Add($"--memory={memoryLimit}");
        }

        if (mountDri)
        {
            args.Add("--device");
            args.Add("/dev/dri");
        }

        args.AddRange(
        [
            "-v", $"{dataDir}:/data",
            "-p", $"127.0.0.1:{adbPort}:5555",
            settings.ImageName,
            $"androidboot.redroid_width={width}",
            $"androidboot.redroid_height={height}",
            $"androidboot.redroid_dpi={dpi}",
            $"androidboot.redroid_gpu_mode={effectiveGpuMode}",
            $"ro.product.brand={brand}",
            $"ro.product.model={model}",
            $"ro.product.manufacturer={brand}",
        ]);

        if (lowRam)
        {
            args.Add("ro.config.low_ram=true");
        }

        if (!string.IsNullOrEmpty(heapGrowth))
        {
            args.Add($"dalvik.vm.heapgrowthlimit={heapGrowth}");
        }

        if (!string.IsNullOrEmpty(heapSize))
        {
            args.Add($"dalvik.vm.heapsize={heapSize}");
        }

        if (useSimulatedSim)
        {
            var carrierName = string.IsNullOrWhiteSpace(spec.CarrierName) ? "Viettel" : spec.CarrierName.Trim();
            var mccMnc = $"{spec.Mcc}{spec.Mnc}".Trim();
            args.Add("gsm.sim.state=READY");
            args.Add($"gsm.sim.operator.alpha={carrierName}");
            args.Add($"gsm.operator.alpha={carrierName}");
            if (!string.IsNullOrEmpty(mccMnc))
            {
                args.Add($"gsm.sim.operator.numeric={mccMnc}");
                args.Add($"gsm.operator.numeric={mccMnc}");
            }
        }

        return args;
    }

    internal static (double CpuPercent, int RamUsedMb, int RamTotalMb) ParseDockerStats(string output, int fallbackTotalMb)
    {
        var line = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;
        var parts = line.Split('|');
        if (parts.Length < 2)
        {
            return (0, 0, fallbackTotalMb);
        }

        var cpuRaw = parts[0].Trim().TrimEnd('%');
        double.TryParse(cpuRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var cpuPercent);

        var memParts = parts[1].Split('/');
        var usedMb = memParts.Length >= 1 ? ParseMemoryToMb(memParts[0]) : 0;
        var totalMb = memParts.Length >= 2 ? ParseMemoryToMb(memParts[1]) : fallbackTotalMb;
        if (totalMb <= 0)
        {
            totalMb = fallbackTotalMb;
        }

        return (Math.Round(Math.Max(0, cpuPercent), 1), Math.Max(0, usedMb), totalMb);
    }

    internal static (int BatteryPercent, bool IsCharging) ParseBatteryDump(string output)
    {
        var levelMatch = BatteryLevelRegex().Match(output);
        var level = levelMatch.Success && int.TryParse(levelMatch.Groups[1].Value, out var parsed)
            ? Math.Clamp(parsed, 0, 100)
            : 100;

        var acCharging = output.Contains("AC powered: true", StringComparison.OrdinalIgnoreCase);
        var usbCharging = output.Contains("USB powered: true", StringComparison.OrdinalIgnoreCase);
        var statusCharging = output.Contains("status: 2", StringComparison.OrdinalIgnoreCase);
        return (level, acCharging || usbCharging || statusCharging);
    }

    private static int ParseMemoryToMb(string raw)
    {
        var match = MemoryValueRegex().Match(raw.Trim());
        if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
        {
            return 0;
        }

        var unit = match.Groups[2].Value.ToUpperInvariant();
        return unit switch
        {
            "GIB" or "GB" => (int)Math.Round(val * 1024),
            "MIB" or "MB" => (int)Math.Round(val),
            "KIB" or "KB" => (int)Math.Round(val / 1024.0),
            "B" => (int)Math.Round(val / (1024.0 * 1024.0)),
            _ => (int)Math.Round(val),
        };
    }

    private static IReadOnlyList<InstalledPhoneApp> ParsePackageList(string raw, bool isSystemApp, DateTimeOffset nowUtc)
    {
        var list = new List<InstalledPhoneApp>();
        foreach (var line in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("package:", StringComparison.OrdinalIgnoreCase))
            {
                var pkg = trimmed["package:".Length..].Trim();
                if (!string.IsNullOrWhiteSpace(pkg))
                {
                    var shortLabel = pkg.Split('.').LastOrDefault() ?? pkg;
                    list.Add(new InstalledPhoneApp(
                        PackageId: pkg,
                        DisplayName: shortLabel,
                        Version: isSystemApp ? "system" : "installed",
                        IsSystemApp: isSystemApp,
                        InstalledAtUtc: nowUtc));
                }
            }
        }

        return list;
    }

    private async Task WaitForBootCompletedAsync(
        RedroidRuntime runtime,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var res = await _commandRunner.RunAsync(
                runtime.DockerBinary,
                ["exec", runtime.ContainerName, "getprop", "sys.boot_completed"],
                TimeSpan.FromSeconds(10),
                cancellationToken).ConfigureAwait(false);

            if (res.IsSuccess && string.Equals(res.StandardOutputText.Trim(), "1", StringComparison.Ordinal))
            {
                return;
            }

            if (!res.IsSuccess)
            {
                // Transient errors (e.g. "exec /bin/getprop: no such file or directory") happen
                // while Android is mounting /system. Only abort early if the container actually exited.
                var stateRes = await _commandRunner.RunAsync(
                    runtime.DockerBinary,
                    ["inspect", "-f", "{{.State.Running}}", runtime.ContainerName],
                    TimeSpan.FromSeconds(5),
                    cancellationToken).ConfigureAwait(false);

                if (stateRes.IsSuccess &&
                    string.Equals(stateRes.StandardOutputText.Trim(), "false", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Container Redroid '{runtime.ContainerName}' đã dừng đột ngột trong lúc khởi động Android.");
                }
            }

            await Task.Delay(_bootPollInterval, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException(
            $"Container Redroid '{runtime.ContainerName}' không hoàn tất khởi động (sys.boot_completed) sau {timeout.TotalSeconds:0} giây.");
    }

    private async Task ApplyRamModePostBootTweaksAsync(RedroidRuntime runtime, CancellationToken cancellationToken)
    {
        if (runtime.RamMode == PhoneRamOptimizationMode.Standard)
        {
            return;
        }

        string[] keys =
        [
            "window_animation_scale",
            "transition_animation_scale",
            "animator_duration_scale",
        ];

        foreach (var key in keys)
        {
            try
            {
                await _commandRunner.RunAsync(
                    runtime.DockerBinary,
                    ["exec", runtime.ContainerName, "settings", "put", "global", key, "0"],
                    TimeSpan.FromSeconds(10),
                    cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Non-fatal optimization tweak.
            }
        }

        runtime.AddEvent("RAM", $"Đã tắt hiệu ứng thừa (animation scale = 0) cho chế độ {runtime.RamMode}.");
    }

    private async Task ApplyGeoIpOverridesAsync(
        RedroidRuntime runtime,
        string? timezoneOverride,
        string? localeOverride,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(timezoneOverride))
        {
            try
            {
                await _commandRunner.RunAsync(
                    runtime.DockerBinary,
                    ["exec", runtime.ContainerName, "setprop", "persist.sys.timezone", timezoneOverride.Trim()],
                    TimeSpan.FromSeconds(10),
                    cancellationToken).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (!string.IsNullOrWhiteSpace(localeOverride))
        {
            try
            {
                await _commandRunner.RunAsync(
                    runtime.DockerBinary,
                    ["exec", runtime.ContainerName, "setprop", "persist.sys.locale", localeOverride.Trim()],
                    TimeSpan.FromSeconds(10),
                    cancellationToken).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private async Task<int?> ApplyNetworkAsync(
        RedroidRuntime runtime,
        ProfileNetworkMode effectiveMode,
        ProxyServer? proxy,
        VpnProfile? vpnProfile,
        int? vpnLocalPort,
        CancellationToken cancellationToken)
    {
        if (effectiveMode == ProfileNetworkMode.Vpn && vpnLocalPort.HasValue)
        {
            var vpnTarget = $"host.docker.internal:{vpnLocalPort.Value}";
            await ExecAndCheckAsync(runtime, ["settings", "put", "global", "http_proxy", vpnTarget], cancellationToken).ConfigureAwait(false);
            var label = vpnProfile is not null ? VpnNetworkLabelFormatter.FormatVpnBadge(vpnProfile) : "VPN";
            runtime.AddEvent("VPN", $"Đã gắn {label} qua bridge nội bộ {vpnTarget}.");
            return vpnLocalPort.Value;
        }

        if (effectiveMode != ProfileNetworkMode.Proxy || proxy is null || proxy.ProxyType == ProxyType.Direct)
        {
            await _commandRunner.RunAsync(
                runtime.DockerBinary,
                ["exec", runtime.ContainerName, "settings", "put", "global", "http_proxy", ":0"],
                TimeSpan.FromSeconds(10),
                cancellationToken).ConfigureAwait(false);
            return null;
        }

        var requiresBridge = !string.IsNullOrWhiteSpace(proxy.Username) ||
                             proxy.ProxyType != ProxyType.Http ||
                             IsLoopbackHost(proxy.Host);

        if (requiresBridge && _proxyBridge is not null)
        {
            var bridgeSession = await _proxyBridge.StartAsync(proxy, cancellationToken).ConfigureAwait(false);
            runtime.ProxyBridgeSession = bridgeSession;
            var target = $"host.docker.internal:{bridgeSession.LocalPort}";
            await ExecAndCheckAsync(runtime, ["settings", "put", "global", "http_proxy", target], cancellationToken).ConfigureAwait(false);
            runtime.AddEvent("Proxy", $"Đã gắn proxy qua bridge nội bộ {target}.");
            return bridgeSession.LocalPort;
        }

        var directTarget = $"{proxy.Host}:{proxy.Port}";
        await ExecAndCheckAsync(runtime, ["settings", "put", "global", "http_proxy", directTarget], cancellationToken).ConfigureAwait(false);
        runtime.AddEvent("Proxy", $"Đã gắn proxy {directTarget}.");
        return proxy.Port;
    }

    private async Task ExecAndCheckAsync(RedroidRuntime runtime, IReadOnlyList<string> innerArgs, CancellationToken cancellationToken)
    {
        var args = new List<string>(2 + innerArgs.Count) { "exec", runtime.ContainerName };
        args.AddRange(innerArgs);
        var res = await _commandRunner.RunAsync(runtime.DockerBinary, args, TimeSpan.FromSeconds(15), cancellationToken)
            .ConfigureAwait(false);
        if (!res.IsSuccess)
        {
            throw new InvalidOperationException($"Lệnh Android thất bại ({string.Join(' ', innerArgs)}): {res.StandardError}");
        }
    }

    private async Task CleanupFailedContainerAsync(RedroidRuntime runtime)
    {
        try
        {
            await _commandRunner.RunAsync(
                runtime.DockerBinary,
                ["rm", "-f", runtime.ContainerName],
                TimeSpan.FromSeconds(15),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }

        await runtime.DisposeProxySessionAsync().ConfigureAwait(false);
        ReleasePort(runtime.AdbPort);
        _runtimes.TryRemove(runtime.PhoneId, out _);
    }

    private async Task<RedroidProviderSettings> LoadSettingsAsync(Guid providerId, CancellationToken cancellationToken)
    {
        if (_providerRepository is null)
        {
            return new RedroidProviderSettings();
        }

        var config = await _providerRepository.GetByIdAsync(providerId, cancellationToken).ConfigureAwait(false);
        return config is null ? new RedroidProviderSettings() : RedroidProviderSettings.FromJson(config.CredentialsJson);
    }

    private string ResolveAndroidDataDirectory(PhoneProfile phone)
    {
        var baseDir = string.IsNullOrWhiteSpace(phone.DataDirectory)
            ? Path.Combine(_storagePathProvider.ProfilesRootDirectory, "phones", phone.Id.ToString("D"))
            : phone.DataDirectory;
        return Path.Combine(baseDir, "data");
    }

    private int AllocatePort(Guid phoneId, RedroidProviderSettings settings)
    {
        for (var port = settings.AdbPortRangeStart; port <= settings.AdbPortRangeEnd; port++)
        {
            if (_allocatedPorts.TryAdd(port, phoneId))
            {
                if (_isPortAvailable(port))
                {
                    return port;
                }

                _allocatedPorts.TryRemove(port, out _);
            }
        }

        throw new InvalidOperationException(
            $"Không còn cổng ADB trống trong dải {settings.AdbPortRangeStart}–{settings.AdbPortRangeEnd}.");
    }

    private void ReleasePort(int port) => _allocatedPorts.TryRemove(port, out _);

    private SemaphoreSlim GetLock(Guid phoneId) =>
        _phoneLocks.GetOrAdd(phoneId, _ => new SemaphoreSlim(1, 1));

    private RedroidRuntime GetRequiredRuntime(Guid phoneId) =>
        _runtimes.TryGetValue(phoneId, out var runtime)
            ? runtime
            : throw new InvalidOperationException($"Thiết bị Redroid '{phoneId}' chưa được khởi động.");

    internal static bool IsBinderSupportedInKernel(
        Func<string, bool> fileExists,
        Func<string, bool> dirExists,
        Func<string, string> readAllText)
    {
        if (dirExists("/dev/binderfs") || fileExists("/dev/binder") || dirExists("/dev/binder"))
        {
            return true;
        }

        try
        {
            if (fileExists("/proc/filesystems"))
            {
                var content = readAllText("/proc/filesystems");
                return content.Contains("binder", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
        }

        return false;
    }

    internal static bool DefaultBinderExists() =>
        IsBinderSupportedInKernel(File.Exists, Directory.Exists, File.ReadAllText);

    private void RaiseSetupStage(Guid phoneId, RedroidSetupStage stage, string message)
    {
        try
        {
            SetupStageChanged?.Invoke(this, (phoneId, stage, message));
        }
        catch
        {
        }
    }

    private static bool DefaultDriExists() => Directory.Exists("/dev/dri");

    private static bool DefaultIsPortAvailable(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));

    [GeneratedRegex(@"level:\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex BatteryLevelRegex();

    [GeneratedRegex(@"^([0-9]+(?:\.[0-9]+)?)\s*([A-Za-z]+)$")]
    private static partial Regex MemoryValueRegex();

    [GeneratedRegex(@"\[(\d+)\]")]
    private static partial Regex InstallSessionIdRegex();

    private sealed class RedroidRuntime(
        Guid phoneId,
        string containerName,
        string dockerBinary,
        int adbPort,
        MobileDeviceSpec deviceSpec,
        PhoneRamOptimizationMode ramMode)
    {
        private readonly object _eventsLock = new();
        private readonly List<PhoneEventLogEntry> _events = [];

        public Guid PhoneId { get; } = phoneId;
        public string ContainerName { get; } = containerName;
        public string DockerBinary { get; } = dockerBinary;
        public int AdbPort { get; } = adbPort;
        public MobileDeviceSpec DeviceSpec { get; } = deviceSpec;
        public PhoneRamOptimizationMode RamMode { get; } = ramMode;
        public PhoneStatus Status { get; set; } = PhoneStatus.Stopped;
        public PhoneScreenOrientation Orientation { get; set; } = PhoneScreenOrientation.Portrait;
        public string ControlEndpoint { get; set; } = string.Empty;
        public int? ProxyLocalPort { get; set; }
        public ProfileNetworkMode NetworkMode { get; set; } = ProfileNetworkMode.Direct;
        public string? VpnNetworkLabel { get; set; }
        public DateTimeOffset? StartedAtUtc { get; set; }
        public IProxyBridgeSession? ProxyBridgeSession { get; set; }

        public void AddEvent(string category, string message)
        {
            lock (_eventsLock)
            {
                _events.Add(new PhoneEventLogEntry(DateTimeOffset.UtcNow, category, message));
                if (_events.Count > MaxEventLogEntries)
                {
                    _events.RemoveAt(0);
                }
            }
        }

        public IReadOnlyList<PhoneEventLogEntry> SnapshotEvents()
        {
            lock (_eventsLock)
            {
                return _events.ToArray();
            }
        }

        public async Task DisposeProxySessionAsync()
        {
            var session = ProxyBridgeSession;
            ProxyBridgeSession = null;
            if (session is not null)
            {
                try
                {
                    await session.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }

        public PhoneRuntimeSession ToSession() => new(
            PhoneId: PhoneId,
            ProviderType: PhoneProviderType.RedroidDocker,
            Status: Status,
            ControlEndpoint: ControlEndpoint,
            ProxyLocalPort: ProxyLocalPort,
            StartedAtUtc: StartedAtUtc ?? DateTimeOffset.UtcNow);
    }
}
