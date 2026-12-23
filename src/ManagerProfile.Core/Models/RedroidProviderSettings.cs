using System.Text.Json;

namespace ManagerProfile.Core.Models;

public sealed class RedroidProviderSettings
{
    public const string DefaultDockerBinary = "docker";
    public const string DefaultImageName = "redroid/redroid:12.0.0_64only-latest";
    public const string DefaultGpuMode = "auto";
    public const int DefaultAdbPortRangeStart = 15555;
    public const int DefaultAdbPortRangeEnd = 15655;
    public const int DefaultBootTimeoutSeconds = 90;
    public const int DefaultScrcpyMaxFps = 60;
    public const string DefaultScrcpyBitrate = "4M";

    public const int LightweightWidth = 720;
    public const int LightweightHeight = 1280;
    public const int LightweightDpi = 320;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    public string DockerBinary { get; set; } = DefaultDockerBinary;
    public string ImageName { get; set; } = DefaultImageName;
    public string GpuMode { get; set; } = DefaultGpuMode;
    public int AdbPortRangeStart { get; set; } = DefaultAdbPortRangeStart;
    public int AdbPortRangeEnd { get; set; } = DefaultAdbPortRangeEnd;
    public int BootTimeoutSeconds { get; set; } = DefaultBootTimeoutSeconds;
    public bool AutoPullImage { get; set; } = true;

    // Scrcpy 60 FPS defaults (uses short -b flag for scrcpy 1.25 / 2.x compatibility)
    public int ScrcpyMaxFps { get; set; } = DefaultScrcpyMaxFps;
    public string ScrcpyBitrate { get; set; } = DefaultScrcpyBitrate;
    public bool UseScrcpyByDefault { get; set; } = true;

    // Optional display override to reduce GPU/CPU load when running multiple containers
    public int? OverrideDisplayWidth { get; set; }
    public int? OverrideDisplayHeight { get; set; }
    public int? OverrideDisplayDpi { get; set; }

    public bool HasDisplayOverride =>
        OverrideDisplayWidth is > 0 &&
        OverrideDisplayHeight is > 0 &&
        OverrideDisplayDpi is > 0;

    public void ApplyLightweightPreset()
    {
        OverrideDisplayWidth = LightweightWidth;
        OverrideDisplayHeight = LightweightHeight;
        OverrideDisplayDpi = LightweightDpi;
    }

    public void ClearDisplayOverride()
    {
        OverrideDisplayWidth = null;
        OverrideDisplayHeight = null;
        OverrideDisplayDpi = null;
    }

    public string ToJson() => JsonSerializer.Serialize(this, SerializerOptions);

    public static RedroidProviderSettings FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || string.Equals(json.Trim(), "{}", StringComparison.Ordinal))
        {
            return new RedroidProviderSettings();
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<RedroidProviderSettings>(json, SerializerOptions)
                ?? new RedroidProviderSettings();
            if (string.IsNullOrWhiteSpace(parsed.DockerBinary))
            {
                parsed.DockerBinary = DefaultDockerBinary;
            }

            if (string.IsNullOrWhiteSpace(parsed.ImageName))
            {
                parsed.ImageName = DefaultImageName;
            }

            parsed.GpuMode = NormalizeGpuMode(parsed.GpuMode);

            if (parsed.AdbPortRangeStart < 1024 || parsed.AdbPortRangeStart > 65535)
            {
                parsed.AdbPortRangeStart = DefaultAdbPortRangeStart;
            }

            if (parsed.AdbPortRangeEnd < parsed.AdbPortRangeStart || parsed.AdbPortRangeEnd > 65535)
            {
                parsed.AdbPortRangeEnd = Math.Max(parsed.AdbPortRangeStart, DefaultAdbPortRangeEnd);
            }

            if (parsed.BootTimeoutSeconds < 10 || parsed.BootTimeoutSeconds > 600)
            {
                parsed.BootTimeoutSeconds = DefaultBootTimeoutSeconds;
            }

            if (parsed.ScrcpyMaxFps < 15 || parsed.ScrcpyMaxFps > 120)
            {
                parsed.ScrcpyMaxFps = DefaultScrcpyMaxFps;
            }

            if (string.IsNullOrWhiteSpace(parsed.ScrcpyBitrate))
            {
                parsed.ScrcpyBitrate = DefaultScrcpyBitrate;
            }

            return parsed;
        }
        catch
        {
            return new RedroidProviderSettings();
        }
    }

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(DockerBinary))
        {
            errors.Add("Docker binary không được để trống.");
        }

        if (string.IsNullOrWhiteSpace(ImageName))
        {
            errors.Add("Image Redroid không được để trống.");
        }

        if (!IsSupportedGpuMode(GpuMode))
        {
            errors.Add("GpuMode chỉ hỗ trợ 'auto', 'host' hoặc 'guest'.");
        }

        if (AdbPortRangeStart < 1024 || AdbPortRangeEnd > 65535 || AdbPortRangeStart > AdbPortRangeEnd)
        {
            errors.Add("Dải cổng ADB phải nằm trong 1024–65535 và Start ≤ End.");
        }

        if (BootTimeoutSeconds is < 10 or > 600)
        {
            errors.Add("BootTimeoutSeconds phải nằm trong 10–600 giây.");
        }

        if (ScrcpyMaxFps is < 15 or > 120)
        {
            errors.Add("ScrcpyMaxFps phải nằm trong 15–120 FPS.");
        }

        if (string.IsNullOrWhiteSpace(ScrcpyBitrate))
        {
            errors.Add("ScrcpyBitrate không được để trống (ví dụ: 4M, 8M).");
        }

        if (OverrideDisplayWidth.HasValue || OverrideDisplayHeight.HasValue || OverrideDisplayDpi.HasValue)
        {
            if (OverrideDisplayWidth is not > 0 || OverrideDisplayHeight is not > 0 || OverrideDisplayDpi is not > 0)
            {
                errors.Add("Khi override độ phân giải, cần nhập đủ Width, Height và DPI lớn hơn 0.");
            }
        }

        return errors;
    }

    private static bool IsSupportedGpuMode(string? mode) =>
        string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mode, "host", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mode, "guest", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeGpuMode(string? mode) =>
        IsSupportedGpuMode(mode) ? mode!.Trim().ToLowerInvariant() : DefaultGpuMode;
}
