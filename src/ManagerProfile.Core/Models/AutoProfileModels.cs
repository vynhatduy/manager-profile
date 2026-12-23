using System.Text.RegularExpressions;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Models;

public enum AutoProfileProxyMode
{
    BalancedLiveProxies = 0,
    Direct = 1,
}

public sealed class AutoProfileRequest
{
    public const int MinBatchCount = 1;
    public const int MaxBatchCount = 50;

    public int Count { get; set; } = 1;
    public string NamePrefix { get; set; } = string.Empty;
    public BrowserEngineType? PreferredEngine { get; set; }
    public FingerprintOs? TargetOs { get; set; }
    public Guid? GroupId { get; set; }
    public AutoProfileProxyMode ProxyMode { get; set; } = AutoProfileProxyMode.BalancedLiveProxies;
    public string? StartupUrl { get; set; }
    public string? Notes { get; set; }
}

public sealed record AutoProfileCreationResult(
    IReadOnlyList<Profile> CreatedProfiles,
    BrowserEngineType AssignedEngine,
    int AssignedProxyCount,
    string SummaryMessage);

public static class BrowserCoreAvailabilityMessages
{
    public const string NoBrowserAvailableMessage =
        "Chưa tìm thấy trình duyệt nào khả dụng trên máy (Chrome, Brave, Edge, Cốc Cốc hoặc Core nhẹ). Hãy mở hồ sơ để tải gói tài nguyên, hoặc cài trình duyệt trên máy rồi thử lại.";

    public static string MissingExecutable(string displayName) =>
        $"Chưa tìm thấy tệp thực thi cho {displayName}. Gói tài nguyên sẽ được tải khi mở hồ sơ lần đầu; nếu vẫn lỗi, hãy cài {displayName} trên máy rồi thử lại.";

    public static string MissingExecutable(BrowserEngineType engineType) =>
        MissingExecutable(GetEngineDisplayName(engineType));

    public static string GetEngineDisplayName(BrowserEngineType engineType) => engineType switch
    {
        BrowserEngineType.Chrome => "Google Chrome",
        BrowserEngineType.Brave => "Brave Browser",
        BrowserEngineType.Edge => "Microsoft Edge",
        BrowserEngineType.CocCoc => "Cốc Cốc",
        BrowserEngineType.PortableChromium => "Portable Chromium",
        _ => engineType.ToString(),
    };
}

public static class AutoProfileEngineSelector
{
    private static readonly BrowserEngineType[] PriorityOrder =
    [
        BrowserEngineType.PortableChromium,
        BrowserEngineType.Chrome,
        BrowserEngineType.Brave,
        BrowserEngineType.Edge,
        BrowserEngineType.CocCoc,
    ];

    public static BrowserEngineType SelectBestAvailableEngine(
        IReadOnlyList<BrowserCore> cores,
        BrowserEngineType? preferred = null,
        Func<string, bool>? fileExists = null)
    {
        if (preferred.HasValue && Enum.IsDefined(preferred.Value))
        {
            return preferred.Value;
        }

        if (TrySelectBestAvailableCore(cores, preferred: null, fileExists, out var core) && core is not null)
        {
            return core.EngineType;
        }

        return BrowserEngineType.PortableChromium;
    }

    public static bool TrySelectBestAvailableCore(
        IReadOnlyList<BrowserCore>? cores,
        BrowserEngineType? preferred,
        Func<string, bool>? fileExists,
        out BrowserCore? selectedCore)
    {
        selectedCore = null;
        if (cores is null || cores.Count == 0)
        {
            return false;
        }

        if (preferred.HasValue && Enum.IsDefined(preferred.Value))
        {
            selectedCore = SelectCoreForEngine(cores, preferred.Value, fileExists);
            return selectedCore is not null;
        }

        foreach (var engine in PriorityOrder)
        {
            var candidate = SelectCoreForEngine(cores, engine, fileExists);
            if (candidate is not null)
            {
                selectedCore = candidate;
                return true;
            }
        }

        return false;
    }

    public static BrowserCore? SelectCoreForEngine(
        IReadOnlyList<BrowserCore> cores,
        BrowserEngineType engine,
        Func<string, bool>? fileExists = null)
    {
        bool IsUsable(BrowserCore core) =>
            core.EngineType == engine &&
            core.IsInstalled &&
            !string.IsNullOrWhiteSpace(core.ExecutablePath) &&
            (fileExists is null || fileExists(core.ExecutablePath));

        return cores.FirstOrDefault(c => IsUsable(c) && c.IsDefault)
               ?? cores.FirstOrDefault(IsUsable);
    }

    public static FingerprintOs SelectHostFriendlyOs(FingerprintOs? explicitOs = null)
    {
        if (explicitOs.HasValue && Enum.IsDefined(explicitOs.Value))
        {
            return explicitOs.Value;
        }

        if (OperatingSystem.IsMacOS())
        {
            return FingerprintOs.MacOS;
        }

        if (OperatingSystem.IsLinux())
        {
            return FingerprintOs.Linux;
        }

        return FingerprintOs.Windows;
    }
}

public static partial class AutoProfileNameHelper
{
    public static IReadOnlyList<string> NextNames(
        IEnumerable<string> existingNames,
        string? prefix,
        int count)
    {
        if (count < 1)
        {
            return [];
        }

        var cleanPrefix = string.IsNullOrWhiteSpace(prefix) ? "Profile" : prefix.Trim();
        var pattern = new Regex(
            $"^{Regex.Escape(cleanPrefix)}\\s*#(\\d+)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        var maxIndex = 0;
        if (existingNames is not null)
        {
            foreach (var name in existingNames)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var match = pattern.Match(name.Trim());
                if (match.Success && int.TryParse(match.Groups[1].Value, out var number) && number > maxIndex)
                {
                    maxIndex = number;
                }
            }
        }

        var width = Math.Max(2, (maxIndex + count).ToString().Length);
        var result = new List<string>(count);
        for (var i = 1; i <= count; i++)
        {
            result.Add($"{cleanPrefix} #{(maxIndex + i).ToString().PadLeft(width, '0')}");
        }

        return result;
    }
}
