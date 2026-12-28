using System.Security.Cryptography;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;
using ManagerProfile.Platform.Browsers;

namespace ManagerProfile.Infrastructure.Browsers;

internal sealed record CoreDirectoryMatch(
    BrowserEngineType EngineType,
    string Version,
    string InstallDirectory,
    string ExecutablePath,
    string RelativeExecutablePath);

internal sealed record CachedFileMatch(
    string FilePath,
    bool IsInActiveDirectory);

internal static class BrowserDownloadCacheHelper
{
    private const int MaxExecutableSearchDepth = 3;

    private static readonly string[] SafePackageExtensions =
    [
        ".tar.xz",
        ".tar.gz",
        ".tgz",
        ".txz",
        ".exe",
        ".msi",
        ".dmg",
        ".pkg",
        ".deb",
        ".rpm",
        ".zip",
        ".appimage",
    ];

    private static readonly string[] NestedRelativeHints =
    [
        "chrome-win/chrome.exe",
        "chrome-win64/chrome.exe",
        "Chrome-bin/chrome.exe",
        "chromium/chrome.exe",
        "Application/chrome.exe",
        "Application/msedge.exe",
        "Application/brave.exe",
        "Application/browser.exe",
        "opt/microsoft/msedge/msedge",
        "opt/microsoft/msedge/microsoft-edge",
        "opt/coccoc/browser/coccoc-browser",
        "opt/coccoc/browser/coccoc",
        "Chromium.app/Contents/MacOS/Chromium",
        "Google Chrome.app/Contents/MacOS/Google Chrome",
    ];

    public static string GetActiveDownloadsDirectory(string coresDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(coresDirectory);
        return Path.GetFullPath(Path.Combine(coresDirectory, ".downloads"));
    }

    public static IReadOnlyList<string> GetLegacyDownloadDirectories(string activeDownloadsDirectory)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = AppContext.BaseDirectory;
        }

        var normalizedActive = Path.GetFullPath(activeDownloadsDirectory);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        {
            normalizedActive,
        };

        var candidates = new[]
        {
            Path.Combine(localAppData, "ManagerProfile", "downloads", "browsers"),
            Path.Combine(localAppData, "ManagerProfile", "downloads"),
            Path.Combine(localAppData, "ManagerProfile", "dowload", "browsers"),
            Path.Combine(localAppData, "ManagerProfile", "dowload"),
        };

        var results = new List<string>(candidates.Length);
        foreach (var raw in candidates)
        {
            var full = Path.GetFullPath(raw);
            if (!string.Equals(full, normalizedActive, comparison) && seen.Add(full))
            {
                results.Add(full);
            }
        }

        return results;
    }

    public static string InferPackageExtension(
        string downloadUrl,
        string runtimeId,
        BrowserDependencyPackageKind packageKind)
    {
        var uriPath = Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri)
            ? uri.AbsolutePath
            : downloadUrl ?? string.Empty;

        foreach (var ext in SafePackageExtensions)
        {
            if (uriPath.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                return ext;
            }
        }

        if (runtimeId.StartsWith("win", StringComparison.OrdinalIgnoreCase))
        {
            return packageKind == BrowserDependencyPackageKind.PortableArchive ? ".zip" : ".exe";
        }

        if (runtimeId.StartsWith("osx", StringComparison.OrdinalIgnoreCase))
        {
            return ".dmg";
        }

        return packageKind == BrowserDependencyPackageKind.PortableArchive ? ".tar.gz" : ".deb";
    }

    public static string InferInstallerFileName(BrowserDependencyEntry entry)
    {
        var ext = InferPackageExtension(entry.DownloadUrl, entry.RuntimeId, entry.PackageKind);
        var versionSegment = SanitizeVersionForFileName(entry.Version);
        return $"{entry.EngineType.ToString().ToLowerInvariant()}-{versionSegment}{ext}";
    }

    public static IReadOnlyList<string> GetLegacyInstallerFileNames(BrowserDependencyEntry entry)
    {
        var ext = InferPackageExtension(entry.DownloadUrl, entry.RuntimeId, entry.PackageKind);
        var engineSegment = entry.EngineType.ToString().ToLowerInvariant();
        var rid = entry.RuntimeId.Trim().ToLowerInvariant();
        var names = new List<string>
        {
            $"{engineSegment}-{rid}{ext}",
        };

        // Also match previous Windows URL quirk if Edge was saved with .aspx extension by older builds.
        if (entry.RuntimeId.StartsWith("win", StringComparison.OrdinalIgnoreCase) &&
            entry.DownloadUrl.Contains(".aspx", StringComparison.OrdinalIgnoreCase))
        {
            names.Add($"{engineSegment}-{rid}.aspx");
        }

        return names;
    }

    public static async Task<CachedFileMatch?> FindExistingCachedFileAsync(
        string activeDownloadsDirectory,
        IReadOnlyList<string> legacyDirectories,
        IReadOnlyList<string> candidateFileNames,
        string? expectedSha256,
        CancellationToken cancellationToken)
    {
        var activeFull = Path.GetFullPath(activeDownloadsDirectory);
        foreach (var fileName in candidateFileNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var activeCandidate = Path.Combine(activeFull, fileName);
            if (await IsUsableCachedFileAsync(activeCandidate, expectedSha256, cancellationToken).ConfigureAwait(false))
            {
                return new CachedFileMatch(activeCandidate, IsInActiveDirectory: true);
            }
        }

        foreach (var legacyDir in legacyDirectories)
        {
            if (string.IsNullOrWhiteSpace(legacyDir) || !Directory.Exists(legacyDir))
            {
                continue;
            }

            foreach (var fileName in candidateFileNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var legacyCandidate = Path.Combine(legacyDir, fileName);
                if (await IsUsableCachedFileAsync(legacyCandidate, expectedSha256, cancellationToken).ConfigureAwait(false))
                {
                    return new CachedFileMatch(legacyCandidate, IsInActiveDirectory: false);
                }
            }
        }

        return null;
    }

    public static async Task<bool> IsUsableCachedFileAsync(
        string filePath,
        string? expectedSha256,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        FileInfo info;
        try
        {
            info = new FileInfo(filePath);
            if (info.Length <= 0)
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(expectedSha256))
        {
            return true;
        }

        try
        {
            var expected = CorePathSafety.NormalizeSha256(expectedSha256);
            await using var stream = File.OpenRead(filePath);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
            return string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    public static IReadOnlyList<CoreDirectoryMatch> FindCoreDirectoryMatches(
        string coresDirectory,
        BrowserEngineType? engineFilter,
        IFileSystemProbe probe)
    {
        if (string.IsNullOrWhiteSpace(coresDirectory))
        {
            return [];
        }

        string fullRoot;
        try
        {
            fullRoot = Path.GetFullPath(coresDirectory);
        }
        catch
        {
            return [];
        }

        if (!Directory.Exists(fullRoot))
        {
            return [];
        }

        var matches = new List<CoreDirectoryMatch>();
        IEnumerable<string> subDirs;
        try
        {
            subDirs = Directory.EnumerateDirectories(fullRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        foreach (var dir in subDirs)
        {
            var folderName = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(folderName) ||
                folderName.StartsWith('.') ||
                string.Equals(folderName, "vpn", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryParseEngineAndVersionFromFolderName(folderName, out var engineType, out var version))
            {
                continue;
            }

            if (engineFilter.HasValue && engineFilter.Value != engineType)
            {
                continue;
            }

            var fullDir = Path.GetFullPath(dir);
            if (!CorePathSafety.IsPathInsideDirectory(fullDir, fullRoot))
            {
                continue;
            }

            if (TryFindExecutableInDirectory(fullDir, engineType, probe, out var relExe))
            {
                var fullExe = Path.GetFullPath(Path.Combine(fullDir, relExe));
                if (CorePathSafety.IsPathInsideDirectory(fullExe, fullDir))
                {
                    matches.Add(new CoreDirectoryMatch(engineType, version, fullDir, fullExe, relExe));
                }
            }
        }

        return matches
            .OrderByDescending(m => m.Version, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.InstallDirectory, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static bool TryParseEngineAndVersionFromFolderName(
        string folderName,
        out BrowserEngineType engineType,
        out string version)
    {
        engineType = default;
        version = string.Empty;
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return false;
        }

        var trimmed = folderName.Trim();
        (string Prefix, BrowserEngineType Engine)[] mappings =
        [
            ("portablechromium-", BrowserEngineType.PortableChromium),
            ("ungoogled-chromium_", BrowserEngineType.PortableChromium),
            ("ungoogled-chromium-", BrowserEngineType.PortableChromium),
            ("chromium-", BrowserEngineType.PortableChromium),
            ("chrome-", BrowserEngineType.Chrome),
            ("edge-", BrowserEngineType.Edge),
            ("brave-", BrowserEngineType.Brave),
            ("coccoc-", BrowserEngineType.CocCoc),
        ];

        foreach (var (prefix, engine) in mappings)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var rest = trimmed[prefix.Length..].Trim();
                if (IsPlausibleVersionSegment(rest))
                {
                    engineType = engine;
                    version = rest;
                    return true;
                }

                return false;
            }
        }

        return false;
    }

    public static bool TryFindExecutableInDirectory(
        string rootDirectory,
        BrowserEngineType? engineType,
        IFileSystemProbe probe,
        out string relativeExecutable)
    {
        relativeExecutable = string.Empty;
        if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
        {
            return false;
        }

        var fullRoot = Path.GetFullPath(rootDirectory);
        var preferredNames = engineType.HasValue
            ? DefaultBrowserPaths.GetCandidateExecutableNames(engineType.Value)
            :
            [
                "chrome",
                "chromium",
                "brave",
                "brave-browser",
                "msedge",
                "coccoc-browser",
                "chrome-wrapper",
                "chrome.exe",
                "msedge.exe",
                "brave.exe",
                "browser.exe",
            ];

        var nameComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var preferredNameSet = new HashSet<string>(preferredNames, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        // 1. Check direct root candidates matching engine names first.
        foreach (var name in preferredNames)
        {
            var candidate = Path.GetFullPath(Path.Combine(fullRoot, name));
            if (CorePathSafety.IsPathInsideDirectory(candidate, fullRoot) && probe.FileExists(candidate))
            {
                relativeExecutable = name;
                return true;
            }
        }

        // 2. Check well-known nested layouts (Windows chrome-win/chrome.exe, Linux deb opt/..., macOS .app bundle).
        foreach (var relHint in NestedRelativeHints)
        {
            var normalized = relHint.Replace('/', Path.DirectorySeparatorChar);
            var fileName = Path.GetFileName(normalized);
            if (engineType.HasValue && !preferredNameSet.Contains(fileName))
            {
                continue;
            }

            var candidate = Path.GetFullPath(Path.Combine(fullRoot, normalized));
            if (CorePathSafety.IsPathInsideDirectory(candidate, fullRoot) && probe.FileExists(candidate))
            {
                relativeExecutable = normalized;
                return true;
            }
        }

        // 3. Bounded BFS search up to depth 3 inside extracted root (handles arbitrary wrapper folders like chrome-win64/).
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((fullRoot, 0));
        var candidates = new List<(string Relative, int Depth)>();

        while (queue.Count > 0)
        {
            var (currentDir, depth) = queue.Dequeue();
            if (depth >= MaxExecutableSearchDepth)
            {
                continue;
            }

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(currentDir);
            }
            catch
            {
                continue;
            }

            foreach (var subDir in subDirs)
            {
                var subName = Path.GetFileName(subDir);
                if (string.IsNullOrWhiteSpace(subName) || subName.StartsWith('.'))
                {
                    continue;
                }

                var fullSubDir = Path.GetFullPath(subDir);
                if (!CorePathSafety.IsPathInsideDirectory(fullSubDir, fullRoot))
                {
                    continue;
                }

                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(fullSubDir);
                }
                catch
                {
                    continue;
                }

                foreach (var file in files)
                {
                    var fileName = Path.GetFileName(file);
                    if (preferredNames.Any(n => string.Equals(n, fileName, nameComparison)))
                    {
                        var fullFile = Path.GetFullPath(file);
                        if (CorePathSafety.IsPathInsideDirectory(fullFile, fullRoot) && probe.FileExists(fullFile))
                        {
                            var rel = Path.GetRelativePath(fullRoot, fullFile);
                            candidates.Add((rel, depth + 1));
                        }
                    }
                }

                if (depth + 1 < MaxExecutableSearchDepth)
                {
                    queue.Enqueue((fullSubDir, depth + 1));
                }
            }
        }

        if (candidates.Count == 0)
        {
            return false;
        }

        relativeExecutable = candidates
            .OrderBy(c => c.Depth)
            .ThenBy(c => c.Relative, StringComparer.OrdinalIgnoreCase)
            .First()
            .Relative;
        return true;
    }

    public static string SanitizeVersionForFileName(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return "latest";
        }

        var trimmed = version.Trim();
        try
        {
            return CorePathSafety.SanitizeSegment(trimmed, nameof(version));
        }
        catch (ArgumentException)
        {
            var chars = trimmed
                .Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '-')
                .ToArray();
            var cleaned = new string(chars).Trim('.', '-', '_');
            return string.IsNullOrWhiteSpace(cleaned) ? "latest" : cleaned;
        }
    }

    private static bool IsPlausibleVersionSegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
        {
            return false;
        }

        return char.IsAsciiDigit(segment[0]) ||
               string.Equals(segment, "stable", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(segment, "latest", StringComparison.OrdinalIgnoreCase);
    }
}
