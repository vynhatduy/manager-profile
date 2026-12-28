using System.Globalization;
using System.Text;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Models;

public static class TrashSettings
{
    public const string RetentionDaysSettingKey = "trash.retention_days";
    public const int DefaultRetentionDays = 30;
    public const int MaxRetentionDays = 3650;

    public static int ParseRetentionDays(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultRetentionDays;
        }

        return int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var days) && days >= 0
            ? Math.Min(days, MaxRetentionDays)
            : DefaultRetentionDays;
    }
}

public sealed class ProfileBulkExportRecord
{
    public string Name { get; set; } = string.Empty;
    public BrowserEngineType BrowserEngine { get; set; } = BrowserEngineType.Chrome;
    public FingerprintOs Os { get; set; } = FingerprintOs.Windows;
    public string? GroupName { get; set; }
    public IReadOnlyList<string> Tags { get; set; } = [];
    public string? Notes { get; set; }
    public IReadOnlyList<string> StartupUrls { get; set; } = [];
    public string? Proxy { get; set; }
    public RamOptimizationMode RamOptimizationMode { get; set; } = RamOptimizationMode.Balanced;
    public IReadOnlyList<BrowserCookie>? Cookies { get; set; }
}

public sealed record ProfileBulkImportError(int RowNumber, string Reason);

public sealed record ProfileBulkImportResult(
    int TotalRows,
    int ImportedCount,
    int SkippedCount,
    IReadOnlyList<ProfileBulkImportError> Errors);

public sealed record CacheCleanResult(
    int CleanedProfilesCount,
    int SkippedRunningCount,
    int DeletedFilesCount,
    long FreedBytes);

public enum ProxyAssignStrategy
{
    UnusedOnly = 0,
    LeastUsedBalanced = 1,
}

public sealed record ProxyAutoAssignRequest(
    IReadOnlyList<Guid>? ProfileIds = null,
    ProxyAssignStrategy Strategy = ProxyAssignStrategy.UnusedOnly,
    bool OverwriteExistingProxy = false);

public sealed record ProxyAutoAssignResult(
    int AssignedCount,
    int SkippedAlreadyHasProxyCount,
    int UnassignedDueToNoProxyCount);

public static class StorageSizeFormatter
{
    public static string FormatBytes(long bytes)
    {
        var safe = Math.Max(0L, bytes);
        if (safe >= 1024L * 1024L * 1024L)
        {
            return $"{safe / (1024d * 1024d * 1024d):0.00} GB";
        }

        if (safe >= 1024L * 1024L)
        {
            return $"{safe / (1024d * 1024d):0.00} MB";
        }

        if (safe >= 1024L)
        {
            return $"{safe / 1024d:0.0} KB";
        }

        return $"{safe} B";
    }
}

public static class SafeFileNameHelper
{
    public static string SanitizeFileNameSegment(string? raw, int maxLength = 60)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "profile";
        }

        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var sb = new StringBuilder(Math.Min(raw.Length, maxLength));
        var lastWasUnderscore = false;

        foreach (var ch in raw.Trim())
        {
            if (invalid.Contains(ch) || char.IsWhiteSpace(ch) || ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
            {
                if (!lastWasUnderscore && sb.Length > 0)
                {
                    sb.Append('_');
                    lastWasUnderscore = true;
                }
            }
            else
            {
                sb.Append(ch);
                lastWasUnderscore = false;
            }

            if (sb.Length >= maxLength)
            {
                break;
            }
        }

        var result = sb.ToString().Trim('_', '.');
        return string.IsNullOrWhiteSpace(result) ? "profile" : result;
    }

    public static string BuildCookieFileName(string? profileName, Guid profileId, string extension = ".json")
    {
        var safeName = SanitizeFileNameSegment(profileName);
        var shortId = profileId.ToString("N")[..8];
        var ext = string.IsNullOrWhiteSpace(extension) ? ".json" : (extension.StartsWith('.') ? extension : $".{extension}");
        return $"{safeName}_{shortId}{ext}";
    }
}
