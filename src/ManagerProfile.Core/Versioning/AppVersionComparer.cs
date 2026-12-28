using System.Text;

namespace ManagerProfile.Core.Versioning;

/// <summary>
/// Safe Semantic Version normalization and comparison utilities for application auto-updates.
/// Delegates parsing and precedence rules to <see cref="SemVersion"/> so there is a single source of truth.
/// </summary>
public static class AppVersionComparer
{
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var trimmed = raw.Trim();
        var plusIndex = trimmed.IndexOf('+');
        if (plusIndex >= 0)
        {
            trimmed = trimmed[..plusIndex];
        }

        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        return trimmed.Trim();
    }

    public static bool TryParse(string? raw, out SemVersion? version) =>
        SemVersion.TryParse(raw, out version);

    public static bool TryCompare(string? left, string? right, out int result)
    {
        result = 0;
        if (!SemVersion.TryParse(left, out var leftSem) || leftSem is null ||
            !SemVersion.TryParse(right, out var rightSem) || rightSem is null)
        {
            return false;
        }

        result = leftSem.CompareTo(rightSem);
        return true;
    }

    /// <summary>
    /// Compares two version strings safely without throwing format exceptions.
    /// Valid SemVer values sort ahead of invalid/empty values.
    /// </summary>
    public static int Compare(string? left, string? right)
    {
        var leftOk = SemVersion.TryParse(left, out var leftSem) && leftSem is not null;
        var rightOk = SemVersion.TryParse(right, out var rightSem) && rightSem is not null;

        if (leftOk && rightOk)
        {
            return leftSem!.CompareTo(rightSem);
        }

        if (leftOk) return 1;
        if (rightOk) return -1;

        return string.Compare(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsNewer(string? candidate, string? current) =>
        TryCompare(candidate, current, out var cmp) && cmp > 0;

    public static bool IsSameVersion(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        if (TryCompare(left, right, out var cmp))
        {
            return cmp == 0;
        }

        return string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Produces a filesystem-safe version folder segment (prevents path traversal).
    /// </summary>
    public static string SanitizeForPath(string? version)
    {
        var normalized = Normalize(version);
        if (string.IsNullOrEmpty(normalized))
        {
            return "unknown";
        }

        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_')
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append('_');
            }
        }

        var sanitized = sb.ToString();
        while (sanitized.Contains("..", StringComparison.Ordinal))
        {
            sanitized = sanitized.Replace("..", "_", StringComparison.Ordinal);
        }

        sanitized = sanitized.Trim('.', '_', ' ');
        return string.IsNullOrWhiteSpace(sanitized) ? "unknown" : sanitized;
    }
}
