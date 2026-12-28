using ManagerProfile.Core.Enums;

namespace ManagerProfile.Platform.Browsers;

public static class DefaultBrowserPaths
{
    public static string GetDisplayName(BrowserEngineType engineType) => engineType switch
    {
        BrowserEngineType.Chrome => "Google Chrome",
        BrowserEngineType.Edge => "Microsoft Edge",
        BrowserEngineType.Brave => "Brave Browser",
        BrowserEngineType.CocCoc => "Cốc Cốc",
        BrowserEngineType.PortableChromium => "Portable Chromium",
        _ => engineType.ToString(),
    };

    public static string? GetWindowsExecutableFileName(BrowserEngineType engineType) => engineType switch
    {
        BrowserEngineType.Chrome => "chrome.exe",
        BrowserEngineType.Edge => "msedge.exe",
        BrowserEngineType.Brave => "brave.exe",
        BrowserEngineType.CocCoc => "browser.exe",
        BrowserEngineType.PortableChromium => "chrome.exe",
        _ => null,
    };

    public static IReadOnlyList<string> GetCandidateExecutableNames(BrowserEngineType engineType) => engineType switch
    {
        BrowserEngineType.Chrome => ["chrome.exe", "google-chrome", "google-chrome-stable", "chrome"],
        BrowserEngineType.Edge => ["msedge.exe", "msedge", "microsoft-edge", "microsoft-edge-stable"],
        BrowserEngineType.Brave => ["brave.exe", "brave", "brave-browser", "brave-browser-stable"],
        BrowserEngineType.CocCoc => ["browser.exe", "coccoc-browser", "coccoc-browser-stable", "coccoc"],
        BrowserEngineType.PortableChromium => ["chrome.exe", "chrome", "chromium", "chrome-wrapper"],
        _ => ["chrome.exe", "chrome"],
    };

    public static IReadOnlyList<string> GetCandidatePaths(
        PlatformKind platform,
        BrowserEngineType engineType,
        IFileSystemProbe probe) =>
        GetCandidatePaths(platform, engineType, probe, registryProbe: null);

    public static IReadOnlyList<string> GetCandidatePaths(
        PlatformKind platform,
        BrowserEngineType engineType,
        IFileSystemProbe probe,
        IWindowsRegistryProbe? registryProbe)
    {
        ArgumentNullException.ThrowIfNull(probe);

        var candidates = new List<string>();
        var seen = new HashSet<string>(
            platform == PlatformKind.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        void Add(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && seen.Add(path))
            {
                candidates.Add(path);
            }
        }

        switch (platform)
        {
            case PlatformKind.Windows:
                AddWindowsCandidates(engineType, probe, registryProbe, Add);
                break;
            case PlatformKind.MacOS:
                AddMacCandidates(engineType, probe, Add);
                break;
            case PlatformKind.Linux:
                AddLinuxCandidates(engineType, probe, Add);
                break;
        }

        return candidates;
    }

    private static void AddWindowsCandidates(
        BrowserEngineType engineType,
        IFileSystemProbe probe,
        IWindowsRegistryProbe? registryProbe,
        Action<string?> add)
    {
        var relativePaths = engineType switch
        {
            BrowserEngineType.Chrome => [@"Google\Chrome\Application\chrome.exe"],
            BrowserEngineType.Edge => [@"Microsoft\Edge\Application\msedge.exe"],
            BrowserEngineType.Brave => [@"BraveSoftware\Brave-Browser\Application\brave.exe"],
            BrowserEngineType.CocCoc => [@"CocCoc\Browser\Application\browser.exe"],
            _ => Array.Empty<string>(),
        };

        var localAppData = probe.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            var userProfile = probe.GetEnvironmentVariable("USERPROFILE");
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                localAppData = CombineWindows(userProfile, @"AppData\Local");
            }
            else if (OperatingSystem.IsWindows())
            {
                var specialLocal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(specialLocal))
                {
                    localAppData = specialLocal;
                }
            }
        }

        var roots = new[]
        {
            probe.GetEnvironmentVariable("ProgramFiles"),
            probe.GetEnvironmentVariable("ProgramFiles(x86)"),
            probe.GetEnvironmentVariable("ProgramW6432"),
            localAppData,
        };

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            foreach (var relative in relativePaths)
            {
                add(CombineWindows(root, relative));
            }
        }

        var exeName = GetWindowsExecutableFileName(engineType);
        if (!string.IsNullOrWhiteSpace(exeName) && engineType != BrowserEngineType.PortableChromium)
        {
            var reg = registryProbe ?? SystemWindowsRegistryProbe.Instance;
            try
            {
                foreach (var regCandidate in reg.GetAppPathExecutableCandidates(exeName))
                {
                    add(regCandidate);
                }
            }
            catch
            {
                // Registry lookup must never break browser detection.
            }
        }
    }

    private static void AddMacCandidates(BrowserEngineType engineType, IFileSystemProbe probe, Action<string?> add)
    {
        var relativeBundleExe = engineType switch
        {
            BrowserEngineType.Chrome => "Google Chrome.app/Contents/MacOS/Google Chrome",
            BrowserEngineType.Edge => "Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
            BrowserEngineType.Brave => "Brave Browser.app/Contents/MacOS/Brave Browser",
            BrowserEngineType.CocCoc => "CocCoc.app/Contents/MacOS/CocCoc",
            _ => null,
        };

        if (relativeBundleExe is null)
        {
            return;
        }

        add(CombineUnix("/Applications", relativeBundleExe));

        var home = probe.GetHomeDirectory();
        if (!string.IsNullOrWhiteSpace(home))
        {
            add(CombineUnix(CombineUnix(home, "Applications"), relativeBundleExe));
        }
    }

    private static void AddLinuxCandidates(BrowserEngineType engineType, IFileSystemProbe probe, Action<string?> add)
    {
        (string[] AbsolutePaths, string[] PathBinaries) spec = engineType switch
        {
            BrowserEngineType.Chrome => (
                [
                    "/usr/bin/google-chrome",
                    "/usr/bin/google-chrome-stable",
                    "/opt/google/chrome/google-chrome",
                ],
                ["google-chrome", "google-chrome-stable"]),
            BrowserEngineType.Edge => (
                [
                    "/usr/bin/microsoft-edge",
                    "/usr/bin/microsoft-edge-stable",
                    "/opt/microsoft/msedge/msedge",
                ],
                ["microsoft-edge", "microsoft-edge-stable"]),
            BrowserEngineType.Brave => (
                [
                    "/usr/bin/brave-browser",
                    "/usr/bin/brave-browser-stable",
                    "/opt/brave.com/brave/brave",
                    "/opt/brave.com/brave/brave-browser",
                    "/snap/bin/brave",
                ],
                ["brave-browser", "brave-browser-stable", "brave"]),
            BrowserEngineType.CocCoc => (
                [
                    "/usr/bin/coccoc-browser-stable",
                    "/usr/bin/coccoc-browser",
                    "/opt/coccoc/browser/coccoc-browser",
                    "/usr/bin/coccoc",
                    "/opt/coccoc/browser/coccoc",
                ],
                ["coccoc-browser-stable", "coccoc-browser", "coccoc"]),
            _ => ([], []),
        };

        foreach (var path in spec.AbsolutePaths)
        {
            add(path);
        }

        foreach (var dir in probe.GetPathDirectories())
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            foreach (var binary in spec.PathBinaries)
            {
                add(CombineUnix(dir, binary));
            }
        }
    }

    private static string CombineWindows(string root, string relative) =>
        $"{root.TrimEnd('\\', '/')}\\{relative.TrimStart('\\', '/')}";

    private static string CombineUnix(string root, string relative) =>
        $"{root.TrimEnd('/')}/{relative.TrimStart('/')}";
}
