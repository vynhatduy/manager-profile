using ManagerProfile.Core.Interfaces;

namespace ManagerProfile.Infrastructure.Storage;

public sealed class ProfileStoragePathProvider : IProfileStoragePathProvider
{
    private volatile string _profilesRootDirectory;

    public ProfileStoragePathProvider(string? initialRootDirectory = null)
    {
        _profilesRootDirectory = ResolveDefaultIfEmpty(initialRootDirectory);
    }

    public event EventHandler<string>? ProfilesRootChanged;

    public string ProfilesRootDirectory => _profilesRootDirectory;

    public static string GetSuggestedDefaultDirectory()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = AppContext.BaseDirectory;
        }

        return Path.GetFullPath(Path.Combine(baseDir, "ManagerProfile", "profiles"));
    }

    public void UpdateProfilesRoot(string newRootDirectory)
    {
        if (string.IsNullOrWhiteSpace(newRootDirectory))
        {
            throw new ArgumentException("Thư mục lưu Profile không được để trống.", nameof(newRootDirectory));
        }

        var full = Path.GetFullPath(newRootDirectory.Trim());
        _profilesRootDirectory = full;
        ProfilesRootChanged?.Invoke(this, full);
    }

    public static bool ValidateWritableDirectory(string? path, bool createIfMissing, out string? normalizedPath, out string? error)
    {
        normalizedPath = null;
        error = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            error = "Vui lòng chọn hoặc nhập đường dẫn thư mục lưu Profile.";
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path.Trim());
        }
        catch (Exception ex)
        {
            error = $"Đường dẫn không hợp lệ: {ex.Message}";
            return false;
        }

        try
        {
            if (!Directory.Exists(full))
            {
                if (!createIfMissing)
                {
                    error = $"Thư mục không tồn tại: '{full}'.";
                    return false;
                }

                Directory.CreateDirectory(full);
            }

            var probeFile = Path.Combine(full, $".mp-write-probe-{Guid.NewGuid():N}");
            using (var fs = new FileStream(probeFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.WriteByte(0x4F);
            }

            File.Delete(probeFile);
            normalizedPath = full;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Không thể ghi vào thư mục '{full}': {ex.Message}";
            return false;
        }
    }

    public static async Task<(bool IsConfiguredAndValid, string? ConfiguredPath, string? IssueMessage)> LoadAndCheckConfiguredAsync(
        IAppSettingsRepository settingsRepository,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);

        var configuredFlag = await settingsRepository
            .GetAsync(IProfileStoragePathProvider.ProfilesRootConfiguredSettingKey, cancellationToken)
            .ConfigureAwait(false);
        var rootPath = await settingsRepository
            .GetAsync(IProfileStoragePathProvider.ProfilesRootSettingKey, cancellationToken)
            .ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(rootPath))
        {
            rootPath = await settingsRepository
                .GetAsync(IProfileStoragePathProvider.LegacyProfilesDirSettingKey, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!string.Equals(configuredFlag, "true", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(rootPath))
        {
            return (false, null, "Chưa thiết lập thư mục lưu Profile.");
        }

        if (!ValidateWritableDirectory(rootPath, createIfMissing: false, out var normalized, out var error))
        {
            return (false, rootPath, error);
        }

        return (true, normalized, null);
    }

    private static string ResolveDefaultIfEmpty(string? path) =>
        string.IsNullOrWhiteSpace(path) ? GetSuggestedDefaultDirectory() : Path.GetFullPath(path.Trim());
}
