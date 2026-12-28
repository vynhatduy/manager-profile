using System.Globalization;
using System.Text.RegularExpressions;

namespace ManagerProfile.Core.Versioning;

/// <summary>
/// Pure .NET 8 BCL Semantic Versioning 2.0 parser and comparer (supports optional leading <c>v</c>,
/// prerelease tags such as <c>-rc.1</c> / <c>-rc1</c>, and build metadata <c>+sha</c>).
/// </summary>
public sealed partial class SemVersion : IComparable<SemVersion>, IEquatable<SemVersion>
{
    public SemVersion(int major, int minor, int patch, string? prerelease = null)
    {
        if (major < 0) throw new ArgumentOutOfRangeException(nameof(major));
        if (minor < 0) throw new ArgumentOutOfRangeException(nameof(minor));
        if (patch < 0) throw new ArgumentOutOfRangeException(nameof(patch));

        Major = major;
        Minor = minor;
        Patch = patch;
        Prerelease = string.IsNullOrWhiteSpace(prerelease) ? null : prerelease.Trim();
    }

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string? Prerelease { get; }
    public bool IsPrerelease => !string.IsNullOrEmpty(Prerelease);

    public static bool TryParse(string? raw, out SemVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var match = SemVerRegex().Match(trimmed);
        if (!match.Success)
        {
            return false;
        }

        if (!int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major) ||
            !int.TryParse(match.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
        {
            return false;
        }

        var patch = 0;
        if (match.Groups["patch"].Success &&
            !int.TryParse(match.Groups["patch"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out patch))
        {
            return false;
        }

        var pre = match.Groups["pre"].Success ? match.Groups["pre"].Value : null;
        version = new SemVersion(major, minor, patch, pre);
        return true;
    }

    public static SemVersion Parse(string raw) =>
        TryParse(raw, out var version) && version is not null
            ? version
            : throw new FormatException($"Invalid semantic version: '{raw}'.");

    public bool IsNewerThan(SemVersion other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return CompareTo(other) > 0;
    }

    public int CompareTo(SemVersion? other)
    {
        if (other is null) return 1;

        var cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;

        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;

        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;

        // Per SemVer 2.0: stable release has higher precedence than prerelease.
        if (!IsPrerelease && !other.IsPrerelease) return 0;
        if (!IsPrerelease) return 1;
        if (!other.IsPrerelease) return -1;

        var leftParts = Prerelease!.Split('.');
        var rightParts = other.Prerelease!.Split('.');
        var count = Math.Min(leftParts.Length, rightParts.Length);

        for (var i = 0; i < count; i++)
        {
            var l = leftParts[i];
            var r = rightParts[i];
            if (string.Equals(l, r, StringComparison.Ordinal))
            {
                continue;
            }

            var lNum = TryParseUnsignedNumeric(l, out var lv);
            var rNum = TryParseUnsignedNumeric(r, out var rv);
            if (lNum && rNum)
            {
                return lv.CompareTo(rv);
            }

            if (lNum) return -1;
            if (rNum) return 1;

            return CompareAlphaNumericIdentifier(l, r);
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }

    private static int CompareAlphaNumericIdentifier(string left, string right)
    {
        // Support both dotted ("rc.1" vs "rc.10") and compact ("rc1" vs "rc10") prerelease tokens.
        var lMatch = TrailingNumberRegex().Match(left);
        var rMatch = TrailingNumberRegex().Match(right);
        if (lMatch.Success && rMatch.Success &&
            string.Equals(lMatch.Groups["prefix"].Value, rMatch.Groups["prefix"].Value, StringComparison.OrdinalIgnoreCase) &&
            ulong.TryParse(lMatch.Groups["num"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var ln) &&
            ulong.TryParse(rMatch.Groups["num"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var rn))
        {
            var numCmp = ln.CompareTo(rn);
            if (numCmp != 0)
            {
                return numCmp;
            }
        }

        return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseUnsignedNumeric(string value, out ulong number) =>
        ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number);

    public bool Equals(SemVersion? other) => other is not null && CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is SemVersion other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, Prerelease?.ToLowerInvariant());

    public override string ToString() =>
        IsPrerelease ? $"{Major}.{Minor}.{Patch}-{Prerelease}" : $"{Major}.{Minor}.{Patch}";

    [GeneratedRegex(@"^(?<major>\d+)\.(?<minor>\d+)(?:\.(?<patch>\d+))?(?:-(?<pre>[0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$")]
    private static partial Regex SemVerRegex();

    [GeneratedRegex(@"^(?<prefix>[A-Za-z-]+)(?<num>\d+)$")]
    private static partial Regex TrailingNumberRegex();
}
