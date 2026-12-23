using System.Text.Json;
using System.Text.Json.Serialization;

namespace ManagerProfile.Core.Models;

public enum ProcessCpuPriority
{
    Normal = 0,
    BelowNormal = 1,
    Idle = 2,
}

public enum RamOptimizationMode
{
    Standard = 0,
    Balanced = 1,
    UltraLowRam = 2,
}

public sealed record ProcessLaunchOptions(
    ProcessCpuPriority CpuPriority = ProcessCpuPriority.Normal,
    int MaxMemoryMb = 0);

public sealed class ResourceLimitConfig
{
    public static readonly IReadOnlyList<string> ImageUrlPatterns =
    [
        "*.png",
        "*.jpg",
        "*.jpeg",
        "*.gif",
        "*.webp",
        "*.bmp",
        "*.svg",
        "*.ico",
        "*.avif",
    ];

    public static readonly IReadOnlyList<string> MediaUrlPatterns =
    [
        "*.mp4",
        "*.webm",
        "*.mkv",
        "*.avi",
        "*.mov",
        "*.mp3",
        "*.wav",
        "*.ogg",
        "*.m4a",
        "*.flac",
        "*.m3u8",
        "*.mpd",
    ];

    public static readonly IReadOnlyList<string> FontUrlPatterns =
    [
        "*.woff",
        "*.woff2",
        "*.ttf",
        "*.otf",
        "*.eot",
    ];

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public bool BlockImages { get; set; }
    public bool BlockMedia { get; set; }
    public bool BlockFonts { get; set; }
    public IReadOnlyList<string> BlockedUrlPatterns { get; set; } = [];
    public ProcessCpuPriority CpuPriority { get; set; } = ProcessCpuPriority.Normal;
    public int MaxMemoryMb { get; set; }
    public bool DisableGpu { get; set; }
    public bool LowRamMode { get; set; } = true;
    public int MaxRendererProcesses { get; set; } = 3;
    public long DiskCacheSizeBytes { get; set; } = 52_428_800;
    public RamOptimizationMode RamOptimizationMode { get; set; } = RamOptimizationMode.Balanced;
    public bool AutoPurgeEnabled { get; set; } = true;
    public int AutoPurgeIntervalSeconds { get; set; } = 90;

    public static int GetDefaultAutoPurgeIntervalSeconds(RamOptimizationMode mode) => mode switch
    {
        RamOptimizationMode.Balanced => 90,
        RamOptimizationMode.UltraLowRam => 45,
        _ => 0,
    };

    public bool HasAnyBlockedUrls =>
        BlockImages || BlockMedia || BlockFonts ||
        BlockedUrlPatterns.Any(p => !string.IsNullOrWhiteSpace(p));

    public IReadOnlyList<string> BuildBlockedUrlPatterns()
    {
        var patterns = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRange(IEnumerable<string> items)
        {
            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item))
                {
                    continue;
                }

                var trimmed = item.Trim();
                if (seen.Add(trimmed))
                {
                    patterns.Add(trimmed);
                }
            }
        }

        if (BlockImages) AddRange(ImageUrlPatterns);
        if (BlockMedia) AddRange(MediaUrlPatterns);
        if (BlockFonts) AddRange(FontUrlPatterns);
        AddRange(BlockedUrlPatterns);

        return patterns;
    }

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (!Enum.IsDefined(CpuPriority))
        {
            errors.Add($"Unsupported CPU priority: '{CpuPriority}'.");
        }

        if (MaxMemoryMb < 0)
        {
            errors.Add("MaxMemoryMb cannot be negative (use 0 for unlimited).");
        }

        if (MaxRendererProcesses < 0)
        {
            errors.Add("MaxRendererProcesses cannot be negative (use 0 for unlimited).");
        }

        if (DiskCacheSizeBytes < 0)
        {
            errors.Add("DiskCacheSizeBytes cannot be negative (use 0 for default).");
        }

        if (!Enum.IsDefined(RamOptimizationMode))
        {
            errors.Add($"Unsupported RAM optimization mode: '{RamOptimizationMode}'.");
        }

        if (AutoPurgeIntervalSeconds < 0)
        {
            errors.Add("AutoPurgeIntervalSeconds cannot be negative (use 0 to disable).");
        }

        return errors;
    }

    public string ToJson() => JsonSerializer.Serialize(this, SerializerOptions);

    public static ResourceLimitConfig FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || string.Equals(json.Trim(), "{}", StringComparison.Ordinal))
        {
            return new ResourceLimitConfig();
        }

        try
        {
            return JsonSerializer.Deserialize<ResourceLimitConfig>(json, SerializerOptions)
                ?? new ResourceLimitConfig();
        }
        catch
        {
            return new ResourceLimitConfig();
        }
    }
}
