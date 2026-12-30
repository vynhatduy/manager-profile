using System.Collections.Concurrent;
using System.Text.Json;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Phones;

public sealed class SimulatedPhoneProvider : IPhoneProvider
{
    private const string StateFileName = "state.json";
    private const int MaxEventLogEntries = 200;

    private static readonly JsonSerializerOptions StateJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly IProfileStoragePathProvider _storagePathProvider;
    private readonly ConcurrentDictionary<Guid, SimulatedPhoneRuntime> _runtimes = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _phoneLocks = new();

    public SimulatedPhoneProvider(IProfileStoragePathProvider storagePathProvider)
    {
        ArgumentNullException.ThrowIfNull(storagePathProvider);
        _storagePathProvider = storagePathProvider;
    }

    public PhoneProviderType ProviderType => PhoneProviderType.Simulated;
    public PhoneOsSupport SupportedOs => PhoneOsSupport.Both;
    public PhoneProviderCapabilities Capabilities => PhoneProviderCapabilities.SimulatedFull;

    public string GetPhoneDirectory(Guid phoneId) =>
        Path.Combine(_storagePathProvider.ProfilesRootDirectory, "phones", phoneId.ToString("D"));

    public Task<PhoneProviderTestResult> TestConnectionAsync(
        PhoneProviderConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        return Task.FromResult(new PhoneProviderTestResult(
            Success: true,
            Message: "Trình giả lập cục bộ (Simulated) sẵn sàng hoạt động.",
            LatencyMs: 1));
    }

    public async Task<PhoneRuntimeSession> StartAsync(
        PhoneProfile phone,
        PhoneStartRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(phone);
        var gate = GetLock(phone.Id);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var dataDir = ResolveDataDirectory(phone);
            Directory.CreateDirectory(dataDir);

            var persisted = await LoadOrInitializeStateAsync(phone, dataDir, cancellationToken).ConfigureAwait(false);
            var runtime = _runtimes.GetOrAdd(phone.Id, _ => new SimulatedPhoneRuntime(phone.Id, dataDir, phone.OsType, phone.DeviceSpec, persisted));

            runtime.DataDirectory = dataDir;
            runtime.OsType = phone.OsType;
            runtime.DeviceSpec = phone.DeviceSpec;

            if (runtime.Status == PhoneStatus.Running)
            {
                return runtime.ToSession();
            }

            // Simulate Stopped -> Booting -> Running lifecycle.
            runtime.Status = PhoneStatus.Booting;
            runtime.AddEvent("Lifecycle", $"Đang khởi động {phone.DeviceSpec.DeviceName} ({phone.OsType} {phone.DeviceSpec.OsVersion})...");

            var now = DateTimeOffset.UtcNow;
            runtime.StartedAtUtc = now;
            var effectiveMode = request?.NetworkMode ?? phone.NetworkMode;
            runtime.NetworkMode = effectiveMode;
            if (effectiveMode == ProfileNetworkMode.Vpn && request?.VpnProfile is { } vpn)
            {
                runtime.VpnNetworkLabel = VpnNetworkLabelFormatter.FormatVpnBadge(vpn);
                runtime.ControlEndpoint = $"sim://127.0.0.1/{phone.Id:D}?network=vpn&label={Uri.EscapeDataString(runtime.VpnNetworkLabel)}";
                runtime.ProxyLocalPort = request.VpnLocalPort;
            }
            else
            {
                runtime.VpnNetworkLabel = null;
                runtime.ControlEndpoint = $"sim://127.0.0.1/{phone.Id:D}";
                runtime.ProxyLocalPort = request?.Proxy is { ProxyType: not ProxyType.Direct } proxy ? proxy.Port : null;
            }

            runtime.Status = PhoneStatus.Running;
            runtime.BatteryPercent = 65 + (Math.Abs(phone.DeviceSpec.Seed) % 30);
            runtime.IsCharging = Math.Abs(phone.DeviceSpec.Seed) % 3 == 0;
            runtime.AddEvent("Lifecycle", runtime.VpnNetworkLabel is not null
                ? $"Thiết bị đã sẵn sàng qua {runtime.VpnNetworkLabel} tại {runtime.ControlEndpoint}."
                : $"Thiết bị đã sẵn sàng tại {runtime.ControlEndpoint}.");

            await SaveStateAsync(runtime, cancellationToken).ConfigureAwait(false);
            return runtime.ToSession();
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
            if (!_runtimes.TryGetValue(phoneId, out var runtime) || runtime.Status == PhoneStatus.Stopped)
            {
                return false;
            }

            runtime.Status = PhoneStatus.Stopped;
            runtime.ControlEndpoint = string.Empty;
            runtime.ProxyLocalPort = null;
            runtime.NetworkMode = ProfileNetworkMode.Direct;
            runtime.VpnNetworkLabel = null;
            runtime.StartedAtUtc = null;
            runtime.AddEvent("Lifecycle", "Thiết bị đã tắt nguồn.");
            await SaveStateAsync(runtime, cancellationToken).ConfigureAwait(false);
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
            runtime.AddEvent("Lifecycle", "Đang khởi động lại thiết bị...");

            runtime.StartedAtUtc = DateTimeOffset.UtcNow;
            runtime.ControlEndpoint = $"sim://127.0.0.1/{phoneId:D}";
            runtime.Status = PhoneStatus.Running;
            runtime.AddEvent("Lifecycle", "Khởi động lại hoàn tất.");

            await SaveStateAsync(runtime, cancellationToken).ConfigureAwait(false);
            return runtime.ToSession();
        }
        finally
        {
            gate.Release();
        }
    }

    public Task<PhoneTelemetry> GetTelemetryAsync(Guid phoneId, CancellationToken cancellationToken = default)
    {
        var runtime = GetRequiredRuntime(phoneId);
        var totalRamMb = Math.Max(1024, runtime.DeviceSpec.RamGb * 1024);

        if (runtime.Status != PhoneStatus.Running)
        {
            return Task.FromResult(new PhoneTelemetry(
                CpuPercent: 0,
                RamUsedMb: 0,
                RamTotalMb: totalRamMb,
                BatteryPercent: runtime.BatteryPercent,
                IsCharging: runtime.IsCharging,
                NetworkType: "None",
                SignalStrength: 0,
                UptimeSeconds: 0));
        }

        var uptime = runtime.StartedAtUtc.HasValue
            ? Math.Max(0, (long)(DateTimeOffset.UtcNow - runtime.StartedAtUtc.Value).TotalSeconds)
            : 0L;
        var hash = Math.Abs(phoneId.GetHashCode() ^ (int)(uptime / 5));
        var cpuPercent = Math.Round(8.5 + (hash % 240) / 10.0, 1);
        var ramRatio = 0.28 + ((hash % 18) / 100.0);
        var ramUsedMb = Math.Clamp((int)(totalRamMb * ramRatio), 512, totalRamMb - 256);
        var networkType = runtime.NetworkMode == ProfileNetworkMode.Vpn && !string.IsNullOrWhiteSpace(runtime.VpnNetworkLabel)
            ? runtime.VpnNetworkLabel
            : runtime.DeviceSpec.RamGb >= 8 ? "5G" : "4G";
        var signalStrength = 3 + (hash % 3); // 3..5 bars

        return Task.FromResult(new PhoneTelemetry(
            CpuPercent: cpuPercent,
            RamUsedMb: ramUsedMb,
            RamTotalMb: totalRamMb,
            BatteryPercent: runtime.BatteryPercent,
            IsCharging: runtime.IsCharging,
            NetworkType: networkType,
            SignalStrength: signalStrength,
            UptimeSeconds: uptime));
    }

    public async Task<IReadOnlyList<InstalledPhoneApp>> ListAppsAsync(
        Guid phoneId,
        CancellationToken cancellationToken = default)
    {
        var gate = GetLock(phoneId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var runtime = await EnsureRuntimeLoadedAsync(phoneId, cancellationToken).ConfigureAwait(false);
            return runtime.Apps.ToArray();
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<InstalledPhoneApp> InstallAppAsync(
        Guid phoneId,
        PhoneInstallAppRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.PackageId))
        {
            throw new ArgumentException("PackageId cannot be empty.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.DisplayName))
        {
            throw new ArgumentException("DisplayName cannot be empty.", nameof(request));
        }

        var gate = GetLock(phoneId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var runtime = await EnsureRuntimeLoadedAsync(phoneId, cancellationToken).ConfigureAwait(false);
            var pkgId = request.PackageId.Trim();
            var existingIndex = runtime.Apps.FindIndex(a => string.Equals(a.PackageId, pkgId, StringComparison.OrdinalIgnoreCase));
            var app = new InstalledPhoneApp(
                PackageId: pkgId,
                DisplayName: request.DisplayName.Trim(),
                Version: string.IsNullOrWhiteSpace(request.Version) ? "1.0.0" : request.Version.Trim(),
                IsSystemApp: false,
                InstalledAtUtc: DateTimeOffset.UtcNow);

            if (existingIndex >= 0)
            {
                if (runtime.Apps[existingIndex].IsSystemApp)
                {
                    throw new InvalidOperationException($"Cannot overwrite system app '{pkgId}'.");
                }

                runtime.Apps[existingIndex] = app;
                runtime.AddEvent("App", $"Đã cập nhật ứng dụng {app.DisplayName} ({app.PackageId} v{app.Version}).");
            }
            else
            {
                runtime.Apps.Add(app);
                runtime.AddEvent("App", $"Đã cài đặt ứng dụng {app.DisplayName} ({app.PackageId} v{app.Version}).");
            }

            await SaveStateAsync(runtime, cancellationToken).ConfigureAwait(false);
            return app;
        }
        finally
        {
            gate.Release();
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

        var gate = GetLock(phoneId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var runtime = await EnsureRuntimeLoadedAsync(phoneId, cancellationToken).ConfigureAwait(false);
            var pkgId = packageId.Trim();
            var existingIndex = runtime.Apps.FindIndex(a => string.Equals(a.PackageId, pkgId, StringComparison.OrdinalIgnoreCase));
            if (existingIndex < 0)
            {
                return false;
            }

            var target = runtime.Apps[existingIndex];
            if (target.IsSystemApp)
            {
                throw new InvalidOperationException($"Cannot uninstall system app '{target.PackageId}'.");
            }

            runtime.Apps.RemoveAt(existingIndex);
            runtime.AddEvent("App", $"Đã gỡ cài đặt ứng dụng {target.DisplayName} ({target.PackageId}).");
            await SaveStateAsync(runtime, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SendInputAsync(
        Guid phoneId,
        PhoneInputCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Enum.IsDefined(command.CommandType))
        {
            throw new ArgumentOutOfRangeException(nameof(command), command.CommandType, "Unsupported input command type.");
        }

        var gate = GetLock(phoneId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var runtime = GetRequiredRuntime(phoneId);
            if (runtime.Status != PhoneStatus.Running)
            {
                throw new InvalidOperationException($"Phone '{phoneId}' must be Running to accept input commands.");
            }

            string summary;
            switch (command.CommandType)
            {
                case PhoneInputCommandType.Tap:
                    if (!command.X.HasValue || !command.Y.HasValue)
                        throw new ArgumentException("Tap command requires X and Y coordinates.", nameof(command));
                    summary = $"Tap ({command.X.Value}, {command.Y.Value})";
                    break;

                case PhoneInputCommandType.Swipe:
                    if (!command.X.HasValue || !command.Y.HasValue || !command.EndX.HasValue || !command.EndY.HasValue)
                        throw new ArgumentException("Swipe command requires X, Y, EndX, and EndY coordinates.", nameof(command));
                    summary = $"Swipe ({command.X.Value},{command.Y.Value})->({command.EndX.Value},{command.EndY.Value})";
                    break;

                case PhoneInputCommandType.Text:
                    if (string.IsNullOrEmpty(command.Text))
                        throw new ArgumentException("Text command requires non-empty Text.", nameof(command));
                    summary = $"Text \"{command.Text}\"";
                    break;

                case PhoneInputCommandType.KeyEvent:
                    if (!command.KeyEvent.HasValue || !Enum.IsDefined(command.KeyEvent.Value))
                        throw new ArgumentException("KeyEvent command requires a valid KeyEvent value.", nameof(command));

                    if (command.KeyEvent.Value == PhoneKeyEvent.Rotate)
                    {
                        runtime.Orientation = runtime.Orientation == PhoneScreenOrientation.Portrait
                            ? PhoneScreenOrientation.Landscape
                            : PhoneScreenOrientation.Portrait;
                        summary = $"Key Rotate -> {runtime.Orientation}";
                    }
                    else
                    {
                        summary = $"Key {command.KeyEvent.Value}";
                    }
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(command), command.CommandType, "Unsupported input command type.");
            }

            runtime.LastActionText = summary;
            runtime.AddEvent("Input", summary);
            await SaveStateAsync(runtime, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<PhoneScreenCaptureResult> CaptureScreenAsync(
        Guid phoneId,
        CancellationToken cancellationToken = default)
    {
        var gate = GetLock(phoneId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        SimulatedPhoneRuntime runtime;
        PhoneScreenOrientation orientation;
        PhoneStatus status;
        MobileDeviceSpec spec;
        InstalledPhoneApp[] apps;
        string? lastAction;
        try
        {
            runtime = await EnsureRuntimeLoadedAsync(phoneId, cancellationToken).ConfigureAwait(false);
            orientation = runtime.Orientation;
            status = runtime.Status;
            spec = runtime.DeviceSpec;
            apps = runtime.Apps.ToArray();
            lastAction = runtime.LastActionText;
        }
        finally
        {
            gate.Release();
        }

        var telemetry = await GetTelemetryAsync(phoneId, cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var pngBytes = PurePngRenderer.RenderDeviceFrame(
            spec,
            status,
            orientation,
            telemetry,
            apps,
            lastAction,
            now);

        var (width, height) = ReadPngDimensions(pngBytes);
        return new PhoneScreenCaptureResult(pngBytes, width, height, orientation, now);
    }

    public async Task<IReadOnlyList<PhoneEventLogEntry>> GetEventLogAsync(
        Guid phoneId,
        CancellationToken cancellationToken = default)
    {
        var gate = GetLock(phoneId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var runtime = await EnsureRuntimeLoadedAsync(phoneId, cancellationToken).ConfigureAwait(false);
            return runtime.EventLog.ToArray();
        }
        finally
        {
            gate.Release();
        }
    }

    internal void ForgetRuntime(Guid phoneId)
    {
        _runtimes.TryRemove(phoneId, out _);
        if (_phoneLocks.TryRemove(phoneId, out var gate))
        {
            gate.Dispose();
        }
    }

    private SemaphoreSlim GetLock(Guid phoneId) =>
        _phoneLocks.GetOrAdd(phoneId, _ => new SemaphoreSlim(1, 1));

    private string ResolveDataDirectory(PhoneProfile phone) =>
        string.IsNullOrWhiteSpace(phone.DataDirectory)
            ? GetPhoneDirectory(phone.Id)
            : phone.DataDirectory;

    private SimulatedPhoneRuntime GetRequiredRuntime(Guid phoneId)
    {
        if (!_runtimes.TryGetValue(phoneId, out var runtime))
        {
            throw new InvalidOperationException($"Phone '{phoneId}' has not been started in the simulator.");
        }

        return runtime;
    }

    private async Task<SimulatedPhoneRuntime> EnsureRuntimeLoadedAsync(Guid phoneId, CancellationToken cancellationToken)
    {
        if (_runtimes.TryGetValue(phoneId, out var existing))
        {
            return existing;
        }

        var dataDir = GetPhoneDirectory(phoneId);
        var statePath = Path.Combine(dataDir, StateFileName);
        if (!File.Exists(statePath))
        {
            throw new InvalidOperationException($"Phone '{phoneId}' has no active or persisted simulator state.");
        }

        var persisted = await ReadStateFileAsync(statePath, cancellationToken).ConfigureAwait(false);
        var runtime = new SimulatedPhoneRuntime(
            phoneId,
            dataDir,
            persisted.OsType,
            persisted.DeviceSpec ?? new MobileDeviceSpec { OsType = persisted.OsType },
            persisted);
        _runtimes[phoneId] = runtime;
        return runtime;
    }

    private static async Task<PersistedSimulatorState> LoadOrInitializeStateAsync(
        PhoneProfile phone,
        string dataDir,
        CancellationToken cancellationToken)
    {
        var statePath = Path.Combine(dataDir, StateFileName);
        if (File.Exists(statePath))
        {
            try
            {
                var loaded = await ReadStateFileAsync(statePath, cancellationToken).ConfigureAwait(false);
                if (loaded.Apps.Count == 0)
                {
                    loaded.Apps = CreateSystemApps(phone.OsType).ToList();
                }

                return loaded;
            }
            catch
            {
                // Re-initialize cleanly if state file is corrupted.
            }
        }

        return new PersistedSimulatorState
        {
            OsType = phone.OsType,
            Orientation = PhoneScreenOrientation.Portrait,
            Apps = CreateSystemApps(phone.OsType).ToList(),
            EventLog = [],
            DeviceSpec = phone.DeviceSpec,
        };
    }

    private static async Task<PersistedSimulatorState> ReadStateFileAsync(
        string statePath,
        CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(statePath);
        return await JsonSerializer.DeserializeAsync<PersistedSimulatorState>(stream, StateJsonOptions, cancellationToken)
            .ConfigureAwait(false) ?? new PersistedSimulatorState();
    }

    private static async Task SaveStateAsync(SimulatedPhoneRuntime runtime, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(runtime.DataDirectory);
        var statePath = Path.Combine(runtime.DataDirectory, StateFileName);
        var tempPath = $"{statePath}.{Guid.NewGuid():N}.tmp";
        var payload = new PersistedSimulatorState
        {
            OsType = runtime.OsType,
            Orientation = runtime.Orientation,
            Apps = runtime.Apps.ToList(),
            EventLog = runtime.EventLog.ToList(),
            LastActionText = runtime.LastActionText,
            DeviceSpec = runtime.DeviceSpec,
        };

        await using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(fs, payload, StateJsonOptions, cancellationToken).ConfigureAwait(false);
        }

        File.Move(tempPath, statePath, overwrite: true);
    }

    private static IReadOnlyList<InstalledPhoneApp> CreateSystemApps(PhoneOsType osType)
    {
        var now = DateTimeOffset.UtcNow;
        return osType == PhoneOsType.iOS
            ?
            [
                new("com.apple.Preferences", "Settings", "18.0", true, now),
                new("com.apple.mobilesafari", "Safari", "18.0", true, now),
                new("com.apple.AppStore", "App Store", "3.0", true, now),
            ]
            :
            [
                new("com.android.settings", "Settings", "14.0", true, now),
                new("com.android.chrome", "Chrome", "131.0", true, now),
                new("com.android.vending", "Play Store", "43.2", true, now),
            ];
    }

    private static (int Width, int Height) ReadPngDimensions(byte[] pngBytes)
    {
        if (pngBytes.Length < 24)
        {
            return (0, 0);
        }

        var width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(16, 4));
        var height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(20, 4));
        return (width, height);
    }

    private sealed class PersistedSimulatorState
    {
        public PhoneOsType OsType { get; set; } = PhoneOsType.Android;
        public PhoneScreenOrientation Orientation { get; set; } = PhoneScreenOrientation.Portrait;
        public List<InstalledPhoneApp> Apps { get; set; } = [];
        public List<PhoneEventLogEntry> EventLog { get; set; } = [];
        public string? LastActionText { get; set; }
        public MobileDeviceSpec? DeviceSpec { get; set; }
    }

    private sealed class SimulatedPhoneRuntime(
        Guid phoneId,
        string dataDirectory,
        PhoneOsType osType,
        MobileDeviceSpec deviceSpec,
        PersistedSimulatorState persisted)
    {
        public Guid PhoneId { get; } = phoneId;
        public string DataDirectory { get; set; } = dataDirectory;
        public PhoneOsType OsType { get; set; } = osType;
        public MobileDeviceSpec DeviceSpec { get; set; } = deviceSpec;
        public PhoneStatus Status { get; set; } = PhoneStatus.Stopped;
        public string ControlEndpoint { get; set; } = string.Empty;
        public int? ProxyLocalPort { get; set; }
        public ProfileNetworkMode NetworkMode { get; set; } = ProfileNetworkMode.Direct;
        public string? VpnNetworkLabel { get; set; }
        public DateTimeOffset? StartedAtUtc { get; set; }
        public PhoneScreenOrientation Orientation { get; set; } = persisted.Orientation;
        public int BatteryPercent { get; set; } = 82;
        public bool IsCharging { get; set; }
        public string? LastActionText { get; set; } = persisted.LastActionText;
        public List<InstalledPhoneApp> Apps { get; } = persisted.Apps.Count > 0 ? persisted.Apps.ToList() : CreateSystemApps(osType).ToList();
        public List<PhoneEventLogEntry> EventLog { get; } = persisted.EventLog.ToList();

        public void AddEvent(string category, string message)
        {
            EventLog.Add(new PhoneEventLogEntry(DateTimeOffset.UtcNow, category, message));
            if (EventLog.Count > MaxEventLogEntries)
            {
                EventLog.RemoveAt(0);
            }
        }

        public PhoneRuntimeSession ToSession() => new(
            PhoneId: PhoneId,
            ProviderType: PhoneProviderType.Simulated,
            Status: Status,
            ControlEndpoint: ControlEndpoint,
            ProxyLocalPort: ProxyLocalPort,
            StartedAtUtc: StartedAtUtc ?? DateTimeOffset.UtcNow);
    }
}
