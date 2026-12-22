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
        new(BrowserEngineType.Chrome, "linux-x64", "Google Chrome", "stable",
            "https://dl.google.com/linux/direct/google-chrome-stable_current_amd64.deb",
            PackageKind: BrowserDependencyPackageKind.Installer),

        // Brave Browser official installers
        new(BrowserEngineType.Brave, "win-x64", "Brave Browser", "stable",
            "https://laptop-updates.brave.com/latest/winx64",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.Brave, "osx-arm64", "Brave Browser", "stable",
            "https://laptop-updates.brave.com/latest/osxarm64",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.Brave, "osx-x64", "Brave Browser", "stable",
            "https://laptop-updates.brave.com/latest/osx",
            PackageKind: BrowserDependencyPackageKind.Installer),

        // Microsoft Edge official installers
        new(BrowserEngineType.Edge, "win-x64", "Microsoft Edge", "stable",
            "https://c2rsetup.officeapps.live.com/c2r/downloadEdge.aspx?platform=Default&source=EdgeStablePage&Channel=Stable&language=en",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.Edge, "osx-arm64", "Microsoft Edge", "stable",
            "https://go.microsoft.com/fwlink/?linkid=2093504",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.Edge, "osx-x64", "Microsoft Edge", "stable",
            "https://go.microsoft.com/fwlink/?linkid=2093504",
            PackageKind: BrowserDependencyPackageKind.Installer),

        // Cốc Cốc official installers
        new(BrowserEngineType.CocCoc, "win-x64", "Cốc Cốc", "stable",
            "https://files.coccoc.com/browser/coccoc_standalone_vi.exe",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.CocCoc, "osx-arm64", "Cốc Cốc", "stable",
            "https://files.coccoc.com/browser/mac/coccoc.dmg",
            PackageKind: BrowserDependencyPackageKind.Installer),
        new(BrowserEngineType.CocCoc, "osx-x64", "Cốc Cốc", "stable",
            "https://files.coccoc.com/browser/mac/coccoc.dmg",
            PackageKind: BrowserDependencyPackageKind.Installer),

        // Portable Chromium (self-hosted mirror / override recommended for pinned SHA-256)
        new(BrowserEngineType.PortableChromium, "linux-x64", "Portable Chromium", "131.0.6778.85",
            "https://github.com/adryfish/fingerprint-chromium/releases/download/131.0.6778.85/ungoogled-chromium-131.0.6778.85-1-x86_64_linux.tar.xz",
            ArchiveFormat: CoreArchiveFormat.TarXz,
            PackageKind: BrowserDependencyPackageKind.PortableArchive),
        new(BrowserEngineType.PortableChromium, "win-x64", "Portable Chromium", "131.0.6778.85",
            "https://github.com/adryfish/fingerprint-chromium/releases/download/131.0.6778.85/ungoogled-chromium-131.0.6778.85-1.1_windows_x64.zip",
            ArchiveFormat: CoreArchiveFormat.Zip,
            PackageKind: BrowserDependencyPackageKind.PortableArchive),
        new(BrowserEngineType.PortableChromium, "osx-arm64", "Portable Chromium", "131.0.6778.85",
            "https://github.com/adryfish/fingerprint-chromium/releases/download/131.0.6778.85/ungoogled-chromium-131.0.6778.85-1.1_arm64-macos.dmg",
            PackageKind: BrowserDependencyPackageKind.Installer),
    ];
}
