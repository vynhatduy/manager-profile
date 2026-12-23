using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Browsers;

public sealed class DefaultBrowserDependencyCatalog : IBrowserDependencyCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly IAppSettingsRepository _settingsRepository;
    private readonly IReadOnlyList<BrowserDependencyEntry> _builtInEntries;

    public DefaultBrowserDependencyCatalog(
        IAppSettingsRepository settingsRepository,
        IEnumerable<BrowserDependencyEntry>? builtInEntries = null)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);
        _settingsRepository = settingsRepository;
        _builtInEntries = (builtInEntries ?? CreateBuiltInDefaults()).ToArray();
    }

    public string GetCurrentRuntimeId()
    {
        if (OperatingSystem.IsWindows())
        {
            return "win-x64";
        }

        if (OperatingSystem.IsMacOS())
        {
            return RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
        }

        return "linux-x64";
    }

    public async Task<BrowserDependencyEntry?> ResolveAsync(
        BrowserEngineType engineType,
        string? runtimeId = null,
        CancellationToken cancellationToken = default)
    {
        var rid = string.IsNullOrWhiteSpace(runtimeId) ? GetCurrentRuntimeId() : runtimeId.Trim().ToLowerInvariant();
        var all = await GetAllEntriesAsync(rid, cancellationToken).ConfigureAwait(false);
        var match = all.FirstOrDefault(e => e.EngineType == engineType && string.Equals(e.RuntimeId, rid, StringComparison.OrdinalIgnoreCase));

        // Check granular per-engine AppSettings overrides.
        var prefix = $"dependencies.{engineType.ToString().ToLowerInvariant()}.{rid}";
        var urlOverride = await _settingsRepository.GetAsync($"{prefix}.url", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(urlOverride))
        {
            return match;
        }

        var shaOverride = await _settingsRepository.GetAsync($"{prefix}.sha256", cancellationToken).ConfigureAwait(false);
        var versionOverride = await _settingsRepository.GetAsync($"{prefix}.version", cancellationToken).ConfigureAwait(false);
        var formatOverrideRaw = await _settingsRepository.GetAsync($"{prefix}.format", cancellationToken).ConfigureAwait(false);
        var kindOverrideRaw = await _settingsRepository.GetAsync($"{prefix}.kind", cancellationToken).ConfigureAwait(false);
        var relExeOverride = await _settingsRepository.GetAsync($"{prefix}.executable", cancellationToken).ConfigureAwait(false);

        CoreArchiveFormat? format = match?.ArchiveFormat;
        if (Enum.TryParse<CoreArchiveFormat>(formatOverrideRaw, ignoreCase: true, out var parsedFormat) && Enum.IsDefined(parsedFormat))
        {
            format = parsedFormat;
        }

        var kind = match?.PackageKind ?? BrowserDependencyPackageKind.PortableArchive;
        if (Enum.TryParse<BrowserDependencyPackageKind>(kindOverrideRaw, ignoreCase: true, out var parsedKind) && Enum.IsDefined(parsedKind))
        {
            kind = parsedKind;
        }

        return new BrowserDependencyEntry(
            EngineType: engineType,
            RuntimeId: rid,
            DisplayName: match?.DisplayName ?? BrowserCoreAvailabilityMessages.GetEngineDisplayName(engineType),
            Version: string.IsNullOrWhiteSpace(versionOverride) ? (match?.Version ?? "latest") : versionOverride.Trim(),
            DownloadUrl: urlOverride.Trim(),
            ExpectedSha256: string.IsNullOrWhiteSpace(shaOverride) ? null : shaOverride.Trim(),
            ArchiveFormat: format,
            PackageKind: kind,
            RelativeExecutablePath: string.IsNullOrWhiteSpace(relExeOverride) ? match?.RelativeExecutablePath : relExeOverride.Trim());
    }

    public async Task<IReadOnlyList<BrowserDependencyEntry>> GetAllEntriesAsync(
        string? runtimeId = null,
        CancellationToken cancellationToken = default)
    {
        var rid = string.IsNullOrWhiteSpace(runtimeId) ? GetCurrentRuntimeId() : runtimeId.Trim().ToLowerInvariant();
        var map = new Dictionary<BrowserEngineType, BrowserDependencyEntry>();

        foreach (var entry in _builtInEntries.Where(e => string.Equals(e.RuntimeId, rid, StringComparison.OrdinalIgnoreCase)))
        {
            map[entry.EngineType] = entry;
        }

        var overrideJson = await _settingsRepository
            .GetAsync(IBrowserDependencyCatalog.CatalogOverrideJsonKey, cancellationToken)
            .ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(overrideJson))
        {
            try
            {
                var customEntries = JsonSerializer.Deserialize<List<BrowserDependencyEntry>>(overrideJson, JsonOptions);
                if (customEntries is not null)
                {
                    foreach (var entry in customEntries.Where(e => string.Equals(e.RuntimeId, rid, StringComparison.OrdinalIgnoreCase)))
                    {
                        map[entry.EngineType] = entry;
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed optional override JSON so built-in catalog keeps working.
            }
        }

        return map.Values.ToArray();
    }

    public static IReadOnlyList<BrowserDependencyEntry> CreateBuiltInDefaults() =>
    [
        // Google Chrome official installers
        new(BrowserEngineType.Chrome, "win-x64", "Google Chrome", "stable",
            "https://dl.google.com/chrome/install/latest/chrome_installer.exe",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.Chrome, "osx-arm64", "Google Chrome", "stable",
            "https://dl.google.com/chrome/mac/universal/stable/GGRO/googlechrome.dmg",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.Chrome, "osx-x64", "Google Chrome", "stable",
            "https://dl.google.com/chrome/mac/universal/stable/GGRO/googlechrome.dmg",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.Chrome, "linux-x64", "Google Chrome (Portable)", "159.0.8154.112",
            "https://storage.googleapis.com/chrome-for-testing-public/159.0.8154.112/linux64/chrome-linux64.zip",
            ExpectedSha256: "6b10f4a9d82f26bff4c2ad4884f3ff955245de7cd8c9ec0745eee485fdd2f4eb",
            ArchiveFormat: CoreArchiveFormat.Zip,
            PackageKind: BrowserDependencyPackageKind.PortableArchive,
            RelativeExecutablePath: "chrome"),

        // Brave Browser official installers + Linux portable zip
        new(BrowserEngineType.Brave, "win-x64", "Brave Browser", "stable",
            "https://laptop-updates.brave.com/latest/winx64",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.Brave, "osx-arm64", "Brave Browser", "stable",
            "https://laptop-updates.brave.com/latest/osxarm64",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.Brave, "osx-x64", "Brave Browser", "stable",
            "https://laptop-updates.brave.com/latest/osx",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.Brave, "linux-x64", "Brave Browser (Portable)", "1.101.68",
            "https://github.com/brave/brave-browser/releases/download/v1.101.68/brave-browser-1.101.68-linux-amd64.zip",
            ArchiveFormat: CoreArchiveFormat.Zip,
            PackageKind: BrowserDependencyPackageKind.PortableArchive,
            RelativeExecutablePath: "brave"),

        // Microsoft Edge official installers + Linux portable .deb
        new(BrowserEngineType.Edge, "win-x64", "Microsoft Edge", "stable",
            "https://c2rsetup.officeapps.live.com/c2r/downloadEdge.aspx?platform=Default&source=EdgeStablePage&Channel=Stable&language=en",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.Edge, "osx-arm64", "Microsoft Edge", "stable",
            "https://go.microsoft.com/fwlink/?linkid=2093504",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.Edge, "osx-x64", "Microsoft Edge", "stable",
            "https://go.microsoft.com/fwlink/?linkid=2093504",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.Edge, "linux-x64", "Microsoft Edge (Portable)", "155.0.4283.62-1",
            "https://packages.microsoft.com/repos/edge/pool/main/m/microsoft-edge-stable/microsoft-edge-stable_155.0.4283.62-1_amd64.deb",
            ArchiveFormat: CoreArchiveFormat.Deb,
            PackageKind: BrowserDependencyPackageKind.PortableArchive,
            RelativeExecutablePath: "opt/microsoft/msedge/msedge"),

        // Cốc Cốc official installers + Linux portable .deb
        new(BrowserEngineType.CocCoc, "win-x64", "Cốc Cốc", "stable",
            "https://files.coccoc.com/browser/coccoc_standalone_vi.exe",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.CocCoc, "osx-arm64", "Cốc Cốc", "stable",
            "https://files.coccoc.com/browser/mac/coccoc.dmg",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.CocCoc, "osx-x64", "Cốc Cốc", "stable",
            "https://files.coccoc.com/browser/mac/coccoc.dmg",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.CocCoc, "linux-x64", "Cốc Cốc (Portable)", "156.0.8078.102-1",
            "https://browser-linux.coccoc.com/deb/pool/main/coccoc-browser-stable_156.0.8078.102-1_amd64.deb",
            ArchiveFormat: CoreArchiveFormat.Deb,
            PackageKind: BrowserDependencyPackageKind.PortableArchive,
            RelativeExecutablePath: "opt/coccoc/browser/coccoc-browser"),

        // Portable Chromium (adryfish/fingerprint-chromium pinned with verified SHA-256 digests)
        new(BrowserEngineType.PortableChromium, "linux-x64", "Portable Chromium", "148.0.7778.215",
            "https://github.com/adryfish/fingerprint-chromium/releases/download/148.0.7778.215/ungoogled-chromium-148.0.7778.215-1-x86_64_linux.tar.xz",
            ExpectedSha256: "70d239830332e5820aa34dfcb284161cac0429eee25da642830afe04bda717f4",
            ArchiveFormat: CoreArchiveFormat.TarXz,
            PackageKind: BrowserDependencyPackageKind.PortableArchive),
        new(BrowserEngineType.PortableChromium, "win-x64", "Portable Chromium", "148.0.7778.215",
            "https://github.com/adryfish/fingerprint-chromium/releases/download/148.0.7778.215/ungoogled-chromium_148.0.7778.215-1.1_windows_x64.zip",
            ExpectedSha256: "9ef3f471b7a6641b4224532522b29141ce3746e27d55788d88e2fd951f362579",
            ArchiveFormat: CoreArchiveFormat.Zip,
            PackageKind: BrowserDependencyPackageKind.PortableArchive),
        new(BrowserEngineType.PortableChromium, "osx-arm64", "Portable Chromium", "148.0.7778.215",
            "https://github.com/adryfish/fingerprint-chromium/releases/download/148.0.7778.215/ungoogled-chromium_148.0.7778.215-1.1_macos.dmg",
            ExpectedSha256: "b72f091e2e1a7583eed389c4b8e3534ed355e568af8c8bbf8fc30a25e23ca679",
            PackageKind: BrowserDependencyPackageKind.Installer),
    ];
}
