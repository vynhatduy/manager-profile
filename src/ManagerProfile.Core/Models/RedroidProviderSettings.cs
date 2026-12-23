using System.Text.Json;

namespace ManagerProfile.Core.Models;

public sealed class RedroidProviderSettings
{
    public const string DefaultDockerBinary = "docker";
    public const string DefaultImageName = "redroid/redroid:12.0.0_64only-latest";
    public const string DefaultGpuMode = "guest";
    public const int DefaultAdbPortRangeStart = 15555;
    public const int DefaultAdbPortRangeEnd = 15655;
    public const int DefaultBootTimeoutSeconds = 90;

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

            if (!string.Equals(parsed.GpuMode, "guest", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(parsed.GpuMode, "host", StringComparison.OrdinalIgnoreCase))
            {
                parsed.GpuMode = DefaultGpuMode;
            }
            else
            {
                parsed.GpuMode = parsed.GpuMode.Trim().ToLowerInvariant();
            }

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

        if (!string.Equals(GpuMode, "guest", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(GpuMode, "host", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("GpuMode chỉ hỗ trợ 'guest' hoặc 'host'.");
        }

        if (AdbPortRangeStart < 1024 || AdbPortRangeEnd > 65535 || AdbPortRangeStart > AdbPortRangeEnd)
        {
            errors.Add("Dải cổng ADB phải nằm trong 1024–65535 và Start ≤ End.");
        }

        if (BootTimeoutSeconds is < 10 or > 600)
        {
            errors.Add("BootTimeoutSeconds phải nằm trong 10–600 giây.");
        }

        return errors;
    }
}
