using ManagerProfile.Core.Interfaces;

namespace ManagerProfile.Infrastructure.Browsers;

public sealed class CoreManagerOptions
{
    public const string CoresDirSettingKey = "storage.cores_dir";

    private volatile string _coresDirectory;

    public string CoresDirectory => _coresDirectory;
    public int DownloadBufferSize { get; init; } = 81920;

    public CoreManagerOptions(string? coresDirectory = null)
    {
        _coresDirectory = TryNormalizeDirectory(coresDirectory, out var normalized)
            ? normalized
            : GetDefaultCoresDirectory();
    }

    public void UpdateCoresDirectory(string? coresDirectory)
    {
        _coresDirectory = TryNormalizeDirectory(coresDirectory, out var normalized)
            ? normalized
            : GetDefaultCoresDirectory();
    }

    public static string GetDefaultCoresDirectory()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = AppContext.BaseDirectory;
        }

        return Path.GetFullPath(Path.Combine(baseDir, "ManagerProfile", "cores"));
    }

    public static bool TryNormalizeDirectory(string? rawPath, out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        try
        {
            normalizedPath = Path.GetFullPath(rawPath.Trim());
            return !string.IsNullOrWhiteSpace(normalizedPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static async Task<string> ResolveConfiguredCoresDirectoryAsync(
        IAppSettingsRepository settingsRepository,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);
        var raw = await settingsRepository.GetAsync(CoresDirSettingKey, cancellationToken).ConfigureAwait(false);
        return TryNormalizeDirectory(raw, out var normalized)
            ? normalized
            : GetDefaultCoresDirectory();
    }
}
