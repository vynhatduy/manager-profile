using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Platform.Browsers;

namespace ManagerProfile.Infrastructure.Browsers;

public sealed class BrowserDetector : IBrowserDetector
{
    public static readonly IReadOnlyList<BrowserEngineType> SystemEngines =
    [
        BrowserEngineType.Chrome,
        BrowserEngineType.Edge,
        BrowserEngineType.Brave,
        BrowserEngineType.CocCoc,
    ];

    private const string ManualPathSettingPrefix = "browser.path.";
    private const string UnknownVersion = "Unknown";

    private readonly PlatformKind _platform;
    private readonly IFileSystemProbe _fileSystemProbe;
    private readonly IBrowserVersionReader _versionReader;
    private readonly IWindowsRegistryProbe? _registryProbe;
    private readonly CoreManagerOptions? _coreManagerOptions;
    private readonly IAppSettingsRepository _settingsRepository;
    private readonly IBrowserCoreRepository _coreRepository;

    public BrowserDetector(
        IAppSettingsRepository settingsRepository,
        IBrowserCoreRepository coreRepository,
        IFileSystemProbe? fileSystemProbe = null,
        IBrowserVersionReader? versionReader = null,
        PlatformKind? platform = null,
        IWindowsRegistryProbe? registryProbe = null,
        CoreManagerOptions? coreManagerOptions = null)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);
        ArgumentNullException.ThrowIfNull(coreRepository);

        _settingsRepository = settingsRepository;
        _coreRepository = coreRepository;
        _fileSystemProbe = fileSystemProbe ?? new SystemFileSystemProbe();
        _versionReader = versionReader ?? new ProcessBrowserVersionReader();
        _platform = platform ?? CurrentPlatform.Kind;
        _registryProbe = registryProbe;
        _coreManagerOptions = coreManagerOptions;
    }

    public static string GetManualPathSettingKey(BrowserEngineType engineType) =>
        $"{ManualPathSettingPrefix}{engineType.ToString().ToLowerInvariant()}";

    public async Task<IReadOnlyList<BrowserDetectionResult>> DetectAllAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<BrowserDetectionResult>(SystemEngines.Count);
        foreach (var engine in SystemEngines)
        {
            results.Add(await DetectAsync(engine, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    public async Task<BrowserDetectionResult> DetectAsync(BrowserEngineType engineType, CancellationToken cancellationToken = default)
    {
        EnsureSystemEngine(engineType);
        var displayName = DefaultBrowserPaths.GetDisplayName(engineType);

        var manualPath = await _settingsRepository
            .GetAsync(GetManualPathSettingKey(engineType), cancellationToken)
            .ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(manualPath))
        {
            var trimmedPath = manualPath.Trim();
            if (!_fileSystemProbe.FileExists(trimmedPath))
            {
                return new BrowserDetectionResult(
                    engineType,
                    displayName,
                    IsFound: false,
                    ExecutablePath: trimmedPath,
                    Version: null,
                    IsCustomPath: true,
                    Source: "Manual",
                    Message: $"Configured manual path does not exist: '{trimmedPath}'.");
            }

            var manualVersion = await ReadVersionSafelyAsync(trimmedPath, cancellationToken).ConfigureAwait(false);
            var message = _fileSystemProbe.IsExecutable(trimmedPath)
                ? null
                : "Configured file is not marked executable.";

            return new BrowserDetectionResult(
                engineType,
                displayName,
                IsFound: true,
                ExecutablePath: trimmedPath,
                Version: manualVersion,
                IsCustomPath: true,
                Source: "Manual",
                Message: message);
        }

        var candidates = DefaultBrowserPaths.GetCandidatePaths(_platform, engineType, _fileSystemProbe, _registryProbe);
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_fileSystemProbe.FileExists(candidate) && _fileSystemProbe.IsExecutable(candidate))
            {
                var version = await ReadVersionSafelyAsync(candidate, cancellationToken).ConfigureAwait(false);
                return new BrowserDetectionResult(
                    engineType,
                    displayName,
                    IsFound: true,
                    ExecutablePath: candidate,
                    Version: version,
                    IsCustomPath: false,
                    Source: "Auto");
            }
        }

        // Fallback: scan configured storage.cores_dir for extracted binaries belonging strictly to this engine.
        if (_coreManagerOptions is not null)
        {
            var coresMatches = BrowserDownloadCacheHelper.FindCoreDirectoryMatches(
                _coreManagerOptions.CoresDirectory,
                engineType,
                _fileSystemProbe);
            foreach (var match in coresMatches)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_fileSystemProbe.FileExists(match.ExecutablePath) && _fileSystemProbe.IsExecutable(match.ExecutablePath))
                {
                    var version = await ReadVersionSafelyAsync(match.ExecutablePath, cancellationToken).ConfigureAwait(false);
                    if (string.Equals(version, UnknownVersion, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(match.Version))
                    {
                        version = match.Version;
                    }

                    return new BrowserDetectionResult(
                        engineType,
                        displayName,
                        IsFound: true,
                        ExecutablePath: match.ExecutablePath,
                        Version: version,
                        IsCustomPath: false,
                        Source: "CoresDir");
                }
            }
        }

        return new BrowserDetectionResult(
            engineType,
            displayName,
            IsFound: false,
            ExecutablePath: null,
            Version: null,
            IsCustomPath: false,
            Source: "Auto",
            Message: $"{displayName} was not found on {_platform}.");
    }

    public async Task<BrowserDetectionResult> SetManualPathAsync(
        BrowserEngineType engineType,
        string executablePath,
        CancellationToken cancellationToken = default)
    {
        EnsureSystemEngine(engineType);
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));
        }

        var trimmed = executablePath.Trim();
        if (!_fileSystemProbe.FileExists(trimmed))
        {
            throw new FileNotFoundException($"Browser executable not found at '{trimmed}'.", trimmed);
        }

        await _settingsRepository
            .SetAsync(GetManualPathSettingKey(engineType), trimmed, cancellationToken)
            .ConfigureAwait(false);

        return await DetectAsync(engineType, cancellationToken).ConfigureAwait(false);
    }

    public Task ClearManualPathAsync(BrowserEngineType engineType, CancellationToken cancellationToken = default)
    {
        EnsureSystemEngine(engineType);
        return _settingsRepository.DeleteAsync(GetManualPathSettingKey(engineType), cancellationToken);
    }

    public async Task<IReadOnlyList<BrowserCore>> SyncSystemBrowsersAsync(CancellationToken cancellationToken = default)
    {
        var detections = await DetectAllAsync(cancellationToken).ConfigureAwait(false);
        var existingAll = await _coreRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var existingSystemByEngine = existingAll
            .Where(c => c.IsSystemBrowser)
            .GroupBy(c => c.EngineType)
            .ToDictionary(g => g.Key, g => g.First());

        var synced = new List<BrowserCore>();

        foreach (var detection in detections)
        {
            existingSystemByEngine.TryGetValue(detection.EngineType, out var existing);

            if (detection.IsFound && !string.IsNullOrWhiteSpace(detection.ExecutablePath))
            {
                var version = string.IsNullOrWhiteSpace(detection.Version) ? UnknownVersion : detection.Version;
                if (string.Equals(detection.Source, "CoresDir", StringComparison.Ordinal))
                {
                    // Keep cores_dir binaries registered as portable cores (never marked IsSystemBrowser)
                    // so uninstall/isolation rules stay consistent.
                    var fullExe = Path.GetFullPath(detection.ExecutablePath);
                    var pathComp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                    var existingPortable = existingAll.FirstOrDefault(c =>
                        !c.IsSystemBrowser &&
                        c.EngineType == detection.EngineType &&
                        string.Equals(Path.GetFullPath(c.ExecutablePath), fullExe, pathComp));
                    var installDir = _coreManagerOptions is not null
                        ? FindContainingCoreDirectory(_coreManagerOptions.CoresDirectory, fullExe)
                        : Path.GetDirectoryName(fullExe);

                    if (existingPortable is not null)
                    {
                        existingPortable.Name = detection.DisplayName;
                        existingPortable.Version = version;
                        existingPortable.ExecutablePath = fullExe;
                        existingPortable.InstallDirectory = installDir ?? existingPortable.InstallDirectory;
                        existingPortable.IsInstalled = true;
                        await _coreRepository.UpdateAsync(existingPortable, cancellationToken).ConfigureAwait(false);
                        synced.Add(existingPortable);
                    }
                    else
                    {
                        var hasDefault = await _coreRepository
                            .GetDefaultAsync(detection.EngineType, cancellationToken)
                            .ConfigureAwait(false) is not null;
                        var createdPortable = await _coreRepository.CreateAsync(new BrowserCore
                        {
                            Name = detection.DisplayName,
                            EngineType = detection.EngineType,
                            Version = version,
                            ExecutablePath = fullExe,
                            InstallDirectory = installDir,
                            IsSystemBrowser = false,
                            IsDefault = !hasDefault,
                            IsInstalled = true,
                        }, cancellationToken).ConfigureAwait(false);
                        synced.Add(createdPortable);
                    }

                    continue;
                }

                if (existing is not null)
                {
                    existing.Name = detection.DisplayName;
                    existing.Version = version;
                    existing.ExecutablePath = detection.ExecutablePath;
                    existing.IsInstalled = true;
                    await _coreRepository.UpdateAsync(existing, cancellationToken).ConfigureAwait(false);
                    synced.Add(existing);
                }
                else
                {
                    var hasDefault = await _coreRepository
                        .GetDefaultAsync(detection.EngineType, cancellationToken)
                        .ConfigureAwait(false) is not null;

                    var created = await _coreRepository.CreateAsync(new BrowserCore
                    {
                        Name = detection.DisplayName,
                        EngineType = detection.EngineType,
                        Version = version,
                        ExecutablePath = detection.ExecutablePath,
                        IsSystemBrowser = true,
                        IsDefault = !hasDefault,
                        IsInstalled = true,
                    }, cancellationToken).ConfigureAwait(false);
                    synced.Add(created);
                }
            }
            else if (existing is not null && existing.IsInstalled)
            {
                existing.IsInstalled = false;
                await _coreRepository.UpdateAsync(existing, cancellationToken).ConfigureAwait(false);
                synced.Add(existing);
            }
        }

        return synced;
    }

    private async Task<string> ReadVersionSafelyAsync(string executablePath, CancellationToken cancellationToken)
    {
        try
        {
            var version = await _versionReader.ReadVersionAsync(executablePath, cancellationToken).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(version) ? UnknownVersion : version;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return UnknownVersion;
        }
    }

    private static string? FindContainingCoreDirectory(string coresDirectory, string executablePath)
    {
        if (string.IsNullOrWhiteSpace(coresDirectory) || string.IsNullOrWhiteSpace(executablePath))
        {
            return Path.GetDirectoryName(executablePath);
        }

        var fullRoot = Path.GetFullPath(coresDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var current = Path.GetDirectoryName(Path.GetFullPath(executablePath));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        while (!string.IsNullOrWhiteSpace(current))
        {
            var parent = Path.GetDirectoryName(current);
            if (parent is not null && string.Equals(parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), fullRoot, comparison))
            {
                return current;
            }

            current = parent;
        }

        return Path.GetDirectoryName(executablePath);
    }

    private static void EnsureSystemEngine(BrowserEngineType engineType)
    {
        if (!SystemEngines.Contains(engineType))
        {
            throw new ArgumentOutOfRangeException(
                nameof(engineType),
                engineType,
                "IBrowserDetector supports system browsers only (Chrome, Edge, Brave, CocCoc).");
        }
    }
}
