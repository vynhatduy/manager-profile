using System.Security;
using Microsoft.Win32;

namespace ManagerProfile.Platform.Browsers;

public interface IWindowsRegistryProbe
{
    IReadOnlyList<string> GetAppPathExecutableCandidates(string executableFileName);
}

public static class WindowsAppPathsParser
{
    public static IReadOnlyList<string> ExtractCandidates(
        string? defaultValue,
        string? pathValue,
        string executableFileName,
        Func<string, string?>? expandEnvironmentVariables = null)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? candidate)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && seen.Add(candidate))
            {
                results.Add(candidate);
            }
        }

        var parsedDefault = ParseExecutablePath(defaultValue, expandEnvironmentVariables);
        if (parsedDefault is not null)
        {
            Add(parsedDefault);
        }

        if (!string.IsNullOrWhiteSpace(pathValue) && !string.IsNullOrWhiteSpace(executableFileName))
        {
            var expandedPathList = Expand(pathValue, expandEnvironmentVariables);
            if (!string.IsNullOrWhiteSpace(expandedPathList))
            {
                foreach (var rawDir in expandedPathList.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var dir = rawDir.Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(dir) || dir.Contains('\0'))
                    {
                        continue;
                    }

                    var combined = $"{dir.TrimEnd('\\', '/')}\\{executableFileName.TrimStart('\\', '/')}";
                    Add(combined);
                }
            }
        }

        return results;
    }

    public static string? ParseExecutablePath(
        string? rawValue,
        Func<string, string?>? expandEnvironmentVariables = null)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return null;
        }

        var expanded = Expand(rawValue.Trim(), expandEnvironmentVariables);
        if (string.IsNullOrWhiteSpace(expanded) || expanded.Contains('\0'))
        {
            return null;
        }

        string candidate;
        if (expanded.StartsWith('"'))
        {
            var closingQuote = expanded.IndexOf('"', 1);
            if (closingQuote <= 1)
            {
                return null;
            }

            candidate = expanded[1..closingQuote].Trim();
        }
        else
        {
            var exeIdx = expanded.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx >= 0)
            {
                var afterExe = exeIdx + 4;
                candidate = afterExe >= expanded.Length || char.IsWhiteSpace(expanded[afterExe])
                    ? expanded[..afterExe].Trim()
                    : expanded.Trim();
            }
            else
            {
                candidate = expanded.Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(candidate) ||
            candidate.Contains('\0') ||
            !candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return candidate;
    }

    private static string? Expand(string value, Func<string, string?>? expandEnvironmentVariables)
    {
        if (expandEnvironmentVariables is not null)
        {
            return expandEnvironmentVariables(value);
        }

        return OperatingSystem.IsWindows() ? Environment.ExpandEnvironmentVariables(value) : value;
    }
}

public sealed class SystemWindowsRegistryProbe : IWindowsRegistryProbe
{
    public static readonly SystemWindowsRegistryProbe Instance = new();

    private static readonly string[] AppPathsSubKeys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths",
    ];

    public IReadOnlyList<string> GetAppPathExecutableCandidates(string executableFileName)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(executableFileName))
        {
            return [];
        }

        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRange(IEnumerable<string> items)
        {
            foreach (var item in items)
            {
                if (!string.IsNullOrWhiteSpace(item) && seen.Add(item))
                {
                    results.Add(item);
                }
            }
        }

        var trimmedExe = executableFileName.Trim();
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var baseSubKey in AppPathsSubKeys)
            {
                AddRange(ReadAppPathKey(root, $@"{baseSubKey}\{trimmedExe}", trimmedExe));
            }
        }

        return results;
    }

    private static IReadOnlyList<string> ReadAppPathKey(RegistryKey root, string subKeyPath, string executableFileName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        try
        {
            using var key = root.OpenSubKey(subKeyPath, writable: false);
            if (key is null)
            {
                return [];
            }

            var defaultValue = key.GetValue(string.Empty) as string;
            var pathValue = key.GetValue("Path") as string;
            return WindowsAppPathsParser.ExtractCandidates(defaultValue, pathValue, executableFileName);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException or ObjectDisposedException or ArgumentException)
        {
            return [];
        }
    }
}
