using System.Text.Json;
using System.Text.Json.Serialization;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Models;

public sealed record PhoneProviderCapabilities(
    bool SupportsAndroid,
    bool SupportsIos,
    bool SupportsProxyInjection,
    bool SupportsHardwareSpoofing,
    bool SupportsAppInstall,
    bool SupportsScreenStream,
    bool SupportsInputControl,
    bool SupportsFileTransfer)
{
    public static readonly PhoneProviderCapabilities SimulatedFull = new(
        SupportsAndroid: true,
        SupportsIos: true,
        SupportsProxyInjection: true,
        SupportsHardwareSpoofing: true,
        SupportsAppInstall: true,
        SupportsScreenStream: true,
        SupportsInputControl: true,
        SupportsFileTransfer: true);

    public static PhoneProviderCapabilities ForProviderType(PhoneProviderType providerType) => providerType switch
    {
        PhoneProviderType.Simulated => SimulatedFull,
        PhoneProviderType.LocalAdbBox => new(
            SupportsAndroid: true,
            SupportsIos: false,
            SupportsProxyInjection: true,
            SupportsHardwareSpoofing: true,
            SupportsAppInstall: true,
            SupportsScreenStream: true,
            SupportsInputControl: true,
            SupportsFileTransfer: true),
        PhoneProviderType.LocalIosBox => new(
            SupportsAndroid: false,
            SupportsIos: true,
            SupportsProxyInjection: true,
            SupportsHardwareSpoofing: false,
            SupportsAppInstall: true,
            SupportsScreenStream: true,
            SupportsInputControl: true,
            SupportsFileTransfer: true),
        PhoneProviderType.CloudApi => new(
            SupportsAndroid: true,
            SupportsIos: true,
            SupportsProxyInjection: true,
            SupportsHardwareSpoofing: true,
            SupportsAppInstall: true,
            SupportsScreenStream: true,
            SupportsInputControl: true,
            SupportsFileTransfer: true),
        PhoneProviderType.CustomHttp => new(
            SupportsAndroid: true,
            SupportsIos: true,
            SupportsProxyInjection: false,
            SupportsHardwareSpoofing: false,
            SupportsAppInstall: true,
            SupportsScreenStream: true,
            SupportsInputControl: true,
            SupportsFileTransfer: false),
        PhoneProviderType.RedroidDocker => new(
            SupportsAndroid: true,
            SupportsIos: false,
            SupportsProxyInjection: true,
            SupportsHardwareSpoofing: true,
            SupportsAppInstall: true,
            SupportsScreenStream: true,
            SupportsInputControl: true,
            SupportsFileTransfer: true),
        _ => new(false, false, false, false, false, false, false, false),
    };

    public bool SupportsOs(PhoneOsType osType) => osType switch
    {
        PhoneOsType.Android => SupportsAndroid,
        PhoneOsType.iOS => SupportsIos,
        _ => false,
    };
}

public sealed class MobileDeviceSpec
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    // Common hardware & software fields
    public int Seed { get; set; }
    public PhoneOsType OsType { get; set; } = PhoneOsType.Android;
    public string OsVersion { get; set; } = string.Empty;
    public string Brand { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string Chipset { get; set; } = string.Empty;
    public string GpuRenderer { get; set; } = string.Empty;
    public int RamGb { get; set; }
    public int StorageGb { get; set; }
    public int ScreenWidth { get; set; }
    public int ScreenHeight { get; set; }
    public int DensityDpi { get; set; }
    public double ScaleFactor { get; set; }
    public string WifiMac { get; set; } = string.Empty;
    public string BluetoothMac { get; set; } = string.Empty;
    public string CarrierName { get; set; } = string.Empty;
    public string Mcc { get; set; } = string.Empty;
    public string Mnc { get; set; } = string.Empty;
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public string Timezone { get; set; } = string.Empty;
    public string Locale { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;

    // Android-only fields (null when iOS)
    public string? Imei { get; set; }
    public string? AndroidId { get; set; }
    public string? BuildFingerprint { get; set; }
    public string? SerialNumber { get; set; }
    public string? SecurityPatch { get; set; }

    // iOS-only fields (null when Android)
    public string? Udid { get; set; }
    public string? Idfa { get; set; }
    public string? Idfv { get; set; }
    public string? ModelIdentifier { get; set; }
    public string? IosSerialNumber { get; set; }

    public string ToJson() => JsonSerializer.Serialize(this, SerializerOptions);

    public static MobileDeviceSpec FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<MobileDeviceSpec>(json, SerializerOptions)
            ?? throw new InvalidDataException("Failed to deserialize MobileDeviceSpec JSON.");
    }
}

public sealed record PhoneRuntimeSession(
    Guid PhoneId,
    PhoneProviderType ProviderType,
    PhoneStatus Status,
    string ControlEndpoint,
    int? ProxyLocalPort,
    DateTimeOffset StartedAtUtc);

public sealed record PhoneTelemetry(
    double CpuPercent,
    int RamUsedMb,
    int RamTotalMb,
    int BatteryPercent,
    bool IsCharging,
    string NetworkType,
    int SignalStrength,
    long UptimeSeconds);

public sealed record InstalledPhoneApp(
    string PackageId,
    string DisplayName,
    string Version,
    bool IsSystemApp,
    DateTimeOffset InstalledAtUtc);

public sealed record PhoneInputCommand(
    PhoneInputCommandType CommandType,
    int? X = null,
    int? Y = null,
    int? EndX = null,
    int? EndY = null,
    int? DurationMs = null,
    string? Text = null,
    PhoneKeyEvent? KeyEvent = null)
{
    public static PhoneInputCommand Tap(int x, int y) =>
        new(PhoneInputCommandType.Tap, X: x, Y: y);

    public static PhoneInputCommand Swipe(int x, int y, int endX, int endY, int durationMs = 300) =>
        new(PhoneInputCommandType.Swipe, X: x, Y: y, EndX: endX, EndY: endY, DurationMs: durationMs);

    public static PhoneInputCommand InputText(string text) =>
        new(PhoneInputCommandType.Text, Text: text);

    public static PhoneInputCommand Key(PhoneKeyEvent keyEvent) =>
        new(PhoneInputCommandType.KeyEvent, KeyEvent: keyEvent);
}

public sealed record PhoneProviderTestResult(
    bool Success,
    string Message,
    int? LatencyMs = null);

public sealed record PhoneStartRequest(
    ProxyServer? Proxy = null,
    string? TimezoneOverride = null,
    string? LocaleOverride = null,
    ProfileNetworkMode? NetworkMode = null,
    VpnProfile? VpnProfile = null,
    int? VpnLocalPort = null,
    bool? UseSimulatedSim = null);

public sealed record PhoneInstallAppRequest(
    string PackageId,
    string DisplayName,
    string Version = "1.0.0",
    string? SourcePath = null);

public sealed record PhoneScreenCaptureResult(
    byte[] PngBytes,
    int Width,
    int Height,
    PhoneScreenOrientation Orientation,
    DateTimeOffset CapturedAtUtc);

public sealed record PhoneEventLogEntry(
    DateTimeOffset TimestampUtc,
    string Category,
    string Message);

public sealed record PhoneQueryFilter(
    PhoneOsType? OsType = null,
    Guid? ProviderId = null,
    Guid? GroupId = null,
    PhoneStatus? Status = null,
    string? Search = null);

public sealed class CreatePhoneProfileRequest
{
    public string? Name { get; set; }
    public PhoneOsType OsType { get; set; } = PhoneOsType.Android;
    public Guid? ProviderId { get; set; }
    public string? RemoteDeviceId { get; set; }
    public Guid? GroupId { get; set; }
    public Guid? ProxyId { get; set; }
    public ProfileNetworkMode? NetworkMode { get; set; }
    public Guid? VpnProfileId { get; set; }
    public bool UseSimulatedSim { get; set; }
    public IReadOnlyList<Guid>? TagIds { get; set; }
    public string? Notes { get; set; }
    public int? Seed { get; set; }
    public string? PreferredBrand { get; set; }
    public string? Timezone { get; set; }
    public string? Locale { get; set; }
    public MobileDeviceSpec? DeviceSpec { get; set; }
    public PhoneRamOptimizationMode RamMode { get; set; } = PhoneRamOptimizationMode.Balanced;
    public IReadOnlyList<PhoneBootstrapAppSelection>? BootstrapApps { get; set; }
}

public sealed class UpdatePhoneProfileRequest
{
    public string? Name { get; set; }
    public Guid? ProviderId { get; set; }
    public bool ClearGroup { get; set; }
    public Guid? GroupId { get; set; }
    public bool ClearProxy { get; set; }
    public Guid? ProxyId { get; set; }
    public ProfileNetworkMode? NetworkMode { get; set; }
    public bool ClearVpn { get; set; }
    public Guid? VpnProfileId { get; set; }
    public bool? UseSimulatedSim { get; set; }
    public string? RemoteDeviceId { get; set; }
    public IReadOnlyList<Guid>? TagIds { get; set; }
    public string? Notes { get; set; }
    public MobileDeviceSpec? DeviceSpec { get; set; }
    public PhoneRamOptimizationMode? RamMode { get; set; }
    public IReadOnlyList<PhoneBootstrapAppSelection>? BootstrapApps { get; set; }
}
