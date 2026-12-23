using System.Text.Json;
using System.Text.Json.Serialization;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Models;

public sealed record FingerprintBrand(string Brand, string Version);

public sealed record ScreenFingerprint(
    int Width,
    int Height,
    int AvailWidth,
    int AvailHeight,
    int ColorDepth,
    int PixelDepth,
    double DevicePixelRatio);

public sealed record WebGlFingerprint(
    string Vendor,
    string Renderer,
    string UnmaskedVendor,
    string UnmaskedRenderer);

public sealed record NoiseFingerprint(
    double CanvasNoiseSeed,
    double AudioNoiseSeed,
    double ClientRectsNoiseSeed);

public sealed record FingerprintGenerationOptions(
    string Seed,
    FingerprintOs TargetOs,
    BrowserEngineType EngineType,
    string? BrowserVersion = null,
    string? Timezone = null,
    string? Locale = null,
    WebRtcPolicy WebRtcPolicy = WebRtcPolicy.DisableNonProxiedUdp);

public sealed class FingerprintProfile
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public string Seed { get; set; } = string.Empty;
    public FingerprintOs TargetOs { get; set; } = FingerprintOs.Windows;
    public BrowserEngineType EngineType { get; set; } = BrowserEngineType.Chrome;
    public int BrowserMajorVersion { get; set; }
    public string BrowserVersion { get; set; } = string.Empty;
    public string UserAgent { get; set; } = string.Empty;
    public string NavigatorPlatform { get; set; } = string.Empty;
    public string SecChUa { get; set; } = string.Empty;
    public string SecChUaPlatform { get; set; } = string.Empty;
    public string SecChUaMobile { get; set; } = "?0";
    public IReadOnlyList<FingerprintBrand> SecChUaBrands { get; set; } = [];
    public ScreenFingerprint Screen { get; set; } = new(1920, 1080, 1920, 1040, 24, 24, 1.0);
    public WebGlFingerprint WebGl { get; set; } = new(string.Empty, string.Empty, string.Empty, string.Empty);
    public NoiseFingerprint Noise { get; set; } = new(0, 0, 0);
    public IReadOnlyList<string> Fonts { get; set; } = [];
    public int HardwareConcurrency { get; set; }
    public int DeviceMemoryGb { get; set; }
    public WebRtcPolicy WebRtcPolicy { get; set; } = WebRtcPolicy.DisableNonProxiedUdp;
    public string Timezone { get; set; } = string.Empty;
    public string Locale { get; set; } = string.Empty;
    public string AcceptLanguage { get; set; } = string.Empty;

    public string ToJson() => JsonSerializer.Serialize(this, SerializerOptions);

    public static FingerprintProfile FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<FingerprintProfile>(json, SerializerOptions)
            ?? throw new InvalidDataException("Failed to deserialize FingerprintProfile JSON.");
    }
}
