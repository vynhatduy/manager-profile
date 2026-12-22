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
    public string NamePrefix { get; set; } = "Profile";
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

public static class AutoProfileEngineSelector
{
    private static readonly BrowserEngineType[] PriorityOrder =
    [
        BrowserEngineType.PortableChromium,
        BrowserEngineType.Chrome,
        BrowserEngineType.Edge,
        BrowserEngineType.Brave,
        BrowserEngineType.CocCoc,
    ];

    public static BrowserEngineType SelectBestAvailableEngine(
        IReadOnlyList<BrowserCore> cores,
        BrowserEngineType? preferred = null)
    {
        if (preferred.HasValue && Enum.IsDefined(preferred.Value))
        {
            return preferred.Value;
        }

        if (cores is not null)
        {
            foreach (var engine in PriorityOrder)
            {
                var installed = cores.Any(c => c.EngineType == engine && c.IsInstalled);
                if (installed)
                {
                    return engine;
                }
            }
        }

        return BrowserEngineType.Chrome;
    }

    public static BrowserCore? SelectCoreForEngine(IReadOnlyList<BrowserCore> cores, BrowserEngineType engine) =>
        cores.FirstOrDefault(c => c.EngineType == engine && c.IsInstalled && c.IsDefault)
        ?? cores.FirstOrDefault(c => c.EngineType == engine && c.IsInstalled);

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
