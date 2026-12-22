using System.Text.RegularExpressions;

namespace ManagerProfile.Core.Browsers;

public static partial class BrowserVersionParser
{
    [GeneratedRegex(@"\b(\d+(?:\.\d+){1,3})\b", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    public static string? Parse(string? rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return null;
        }

        var match = VersionRegex().Match(rawOutput);
        return match.Success ? match.Groups[1].Value : null;
    }
}
