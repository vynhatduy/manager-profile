using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Api;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class SettingsViewModel : ViewModelBase
{
    public const string ApiPortKey = "api.port";
    public const string ThemeKey = "ui.theme";
    public const string ProfilesDirKey = "storage.profiles_dir";
    public const string CoresDirKey = "storage.cores_dir";
    public const string TilingModeKey = "tiling.mode";
    public const string TilingRowsKey = "tiling.rows";
    public const string TilingColumnsKey = "tiling.columns";
    public const string TilingPaddingKey = "tiling.padding";
    public const string TilingGapKey = "tiling.gap";
    public const string TilingCascadeOffsetXKey = "tiling.cascade_offset_x";
    public const string TilingCascadeOffsetYKey = "tiling.cascade_offset_y";

    private readonly IAppSettingsRepository _settingsRepository;
    private readonly ICloudSyncService? _cloudSyncService;
    private readonly string _defaultProfilesDir;
    private readonly string _defaultCoresDir;
    private readonly Action<bool>? _onThemeChanged;
    private readonly Action<WindowLayoutOptions>? _onTilingOptionsChanged;
    private readonly Action<Action> _dispatchToUi;
    private readonly Func<Task<string?>>? _profilesFolderPicker;
    private readonly Func<Task<string?>>? _coresFolderPicker;

    public SettingsViewModel(
        IAppSettingsRepository settingsRepository,
        string defaultProfilesDir,
        string defaultCoresDir,
        Action<bool>? onThemeChanged = null,
        Action<WindowLayoutOptions>? onTilingOptionsChanged = null,
        Action<Action>? dispatchToUi = null,
        ICloudSyncService? cloudSyncService = null,
        Func<Task<string?>>? profilesFolderPicker = null,
        Func<Task<string?>>? coresFolderPicker = null)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);

        _settingsRepository = settingsRepository;
        _cloudSyncService = cloudSyncService;
        _defaultProfilesDir = defaultProfilesDir;
        _defaultCoresDir = defaultCoresDir;
        _onThemeChanged = onThemeChanged;
        _onTilingOptionsChanged = onTilingOptionsChanged;
        _dispatchToUi = dispatchToUi ?? (action => action());
        _profilesFolderPicker = profilesFolderPicker;
        _coresFolderPicker = coresFolderPicker;

        ThemeOptions =
        [
            new("Sáng", "Light"),
            new("Tối", "Dark"),
        ];
        TilingModeOptions =
        [
            new("Lưới tự động", WindowLayoutMode.AutoGrid),
            new("Lưới tùy chỉnh (N×M)", WindowLayoutMode.CustomGrid),
            new("Xếp chồng (Cascade)", WindowLayoutMode.Cascade),
        ];
        CloudProviderOptions =
        [
            new("S3 / Cloudflare R2 / MinIO", CloudStorageProviderKind.S3Compatible),
            new("SFTP / VPS", CloudStorageProviderKind.Sftp),
        ];

        _selectedThemeOption = ThemeOptions[0];
        _selectedTilingModeOption = TilingModeOptions[0];
        _selectedCloudProviderOption = CloudProviderOptions[0];
        _profilesDirectory = defaultProfilesDir;
        _coresDirectory = defaultCoresDir;
    }

    public IReadOnlyList<FilterOption<string>> ThemeOptions { get; }
    public IReadOnlyList<FilterOption<WindowLayoutMode>> TilingModeOptions { get; }
    public IReadOnlyList<FilterOption<CloudStorageProviderKind>> CloudProviderOptions { get; }
    public bool HasCloudSync => _cloudSyncService is not null;

    [ObservableProperty]
    private int _apiPort = LocalApiDefaults.DefaultPort;

    [ObservableProperty]
    private FilterOption<string> _selectedThemeOption;

    [ObservableProperty]
    private string _profilesDirectory;

    [ObservableProperty]
    private string _coresDirectory;

    [ObservableProperty]
    private FilterOption<WindowLayoutMode> _selectedTilingModeOption;

    [ObservableProperty]
    private int _tilingRows = 2;

    [ObservableProperty]
    private int _tilingColumns = 2;

    [ObservableProperty]
    private int _tilingPadding = 8;

    [ObservableProperty]
    private int _tilingGap = 8;

    [ObservableProperty]
    private int _cascadeOffsetX = 36;

    [ObservableProperty]
    private int _cascadeOffsetY = 32;

    [ObservableProperty]
    private string _validationError = string.Empty;

    [ObservableProperty]
    private string _feedbackMessage = string.Empty;

    [RelayCommand]
    public async Task BrowseProfilesDirectoryAsync()
    {
        if (_profilesFolderPicker is null)
        {
            return;
        }

        try
        {
            var picked = await _profilesFolderPicker().ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                _dispatchToUi(() =>
                {
                    ProfilesDirectory = picked;
                    FeedbackMessage = $"Đã chọn thư mục hồ sơ: {picked}";
                });
            }
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ValidationError = $"Không thể mở hộp thoại chọn thư mục: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task BrowseCoresDirectoryAsync()
    {
        if (_coresFolderPicker is null)
        {
            return;
        }

        try
        {
            var picked = await _coresFolderPicker().ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                _dispatchToUi(() =>
                {
                    CoresDirectory = picked;
                    FeedbackMessage = $"Đã chọn thư mục gói tài nguyên: {picked}";
                });
            }
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ValidationError = $"Không thể mở hộp thoại chọn thư mục: {ex.Message}");
        }
    }

    // Cloud Sync settings
    [ObservableProperty]
    private bool _cloudEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCloudS3Selected))]
    [NotifyPropertyChangedFor(nameof(IsCloudSftpSelected))]
    private FilterOption<CloudStorageProviderKind> _selectedCloudProviderOption;

    [ObservableProperty]
    private string _cloudMachineId = string.Empty;

    [ObservableProperty]
    private int _cloudLockLeaseSeconds = CloudSyncSettings.DefaultLockLeaseSeconds;

    [ObservableProperty]
    private string _s3Endpoint = string.Empty;

    [ObservableProperty]
    private string _s3Region = "auto";

    [ObservableProperty]
    private string _s3Bucket = string.Empty;

    [ObservableProperty]
    private string _s3KeyPrefix = string.Empty;

    [ObservableProperty]
    private string _s3AccessKeyId = string.Empty;

    [ObservableProperty]
    private string _s3SecretAccessKey = string.Empty;

    [ObservableProperty]
    private bool _s3UsePathStyle = true;

    [ObservableProperty]
    private string _sftpHost = string.Empty;

    [ObservableProperty]
    private int _sftpPort = CloudSyncSettings.DefaultSftpPort;

    [ObservableProperty]
    private string _sftpUsername = string.Empty;

    [ObservableProperty]
    private string _sftpPassword = string.Empty;

    [ObservableProperty]
    private string _sftpPrivateKeyPath = string.Empty;

    [ObservableProperty]
    private string _sftpPrivateKeyPassphrase = string.Empty;

    [ObservableProperty]
    private string _sftpBasePath = "/manager-profile";

    [ObservableProperty]
    private bool _isTestingCloudConnection;

    [ObservableProperty]
    private bool _cloudTestSuccess;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCloudTestMessage))]
    private string _cloudTestMessage = string.Empty;

    public bool IsCloudS3Selected => SelectedCloudProviderOption.Value == CloudStorageProviderKind.S3Compatible;
    public bool IsCloudSftpSelected => SelectedCloudProviderOption.Value == CloudStorageProviderKind.Sftp;
    public bool HasCloudTestMessage => !string.IsNullOrWhiteSpace(CloudTestMessage);

    public CloudSyncSettings BuildCloudSyncSettings() => new()
    {
        Enabled = CloudEnabled,
        ProviderKind = SelectedCloudProviderOption.Value,
        MachineId = CloudMachineId?.Trim() ?? string.Empty,
        LockLeaseSeconds = CloudLockLeaseSeconds,
        S3Endpoint = S3Endpoint?.Trim() ?? string.Empty,
        S3Region = string.IsNullOrWhiteSpace(S3Region) ? "auto" : S3Region.Trim(),
        S3Bucket = S3Bucket?.Trim() ?? string.Empty,
        S3KeyPrefix = S3KeyPrefix?.Trim() ?? string.Empty,
        S3AccessKeyId = S3AccessKeyId?.Trim() ?? string.Empty,
        S3SecretAccessKey = S3SecretAccessKey ?? string.Empty,
        S3UsePathStyle = S3UsePathStyle,
        SftpHost = SftpHost?.Trim() ?? string.Empty,
        SftpPort = SftpPort,
        SftpUsername = SftpUsername?.Trim() ?? string.Empty,
        SftpPassword = SftpPassword ?? string.Empty,
        SftpPrivateKeyPath = SftpPrivateKeyPath?.Trim() ?? string.Empty,
        SftpPrivateKeyPassphrase = SftpPrivateKeyPassphrase ?? string.Empty,
        SftpBasePath = string.IsNullOrWhiteSpace(SftpBasePath) ? "/manager-profile" : SftpBasePath.Trim(),
    };

    public WindowLayoutOptions BuildTilingOptions() => new()
    {
        Mode = SelectedTilingModeOption.Value,
        Rows = Math.Max(1, TilingRows),
        Columns = Math.Max(1, TilingColumns),
        Padding = Math.Max(0, TilingPadding),
        Gap = Math.Max(0, TilingGap),
        CascadeOffsetX = Math.Max(0, CascadeOffsetX),
        CascadeOffsetY = Math.Max(0, CascadeOffsetY),
    };

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var apiPortRaw = await _settingsRepository.GetAsync(ApiPortKey, cancellationToken).ConfigureAwait(false);
        var themeRaw = await _settingsRepository.GetAsync(ThemeKey, cancellationToken).ConfigureAwait(false);
        var profilesRaw = await _settingsRepository.GetAsync(ProfilesDirKey, cancellationToken).ConfigureAwait(false);
        var coresRaw = await _settingsRepository.GetAsync(CoresDirKey, cancellationToken).ConfigureAwait(false);
        var modeRaw = await _settingsRepository.GetAsync(TilingModeKey, cancellationToken).ConfigureAwait(false);
        var rowsRaw = await _settingsRepository.GetAsync(TilingRowsKey, cancellationToken).ConfigureAwait(false);
        var colsRaw = await _settingsRepository.GetAsync(TilingColumnsKey, cancellationToken).ConfigureAwait(false);
        var padRaw = await _settingsRepository.GetAsync(TilingPaddingKey, cancellationToken).ConfigureAwait(false);
        var gapRaw = await _settingsRepository.GetAsync(TilingGapKey, cancellationToken).ConfigureAwait(false);
        var offXRaw = await _settingsRepository.GetAsync(TilingCascadeOffsetXKey, cancellationToken).ConfigureAwait(false);
        var offYRaw = await _settingsRepository.GetAsync(TilingCascadeOffsetYKey, cancellationToken).ConfigureAwait(false);
        CloudSyncSettings? cloudSettings = null;
        if (_cloudSyncService is not null)
        {
            cloudSettings = await _cloudSyncService.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        }

        _dispatchToUi(() =>
        {
            ApiPort = int.TryParse(apiPortRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535
                ? port
                : LocalApiDefaults.DefaultPort;
            // Light is the default; only an explicitly saved "Dark" selects dark mode.
            SelectedThemeOption = string.Equals(themeRaw, "Dark", StringComparison.OrdinalIgnoreCase)
                ? ThemeOptions[1]
                : ThemeOptions[0];
            ProfilesDirectory = string.IsNullOrWhiteSpace(profilesRaw) ? _defaultProfilesDir : profilesRaw.Trim();
            CoresDirectory = string.IsNullOrWhiteSpace(coresRaw) ? _defaultCoresDir : coresRaw.Trim();

            if (Enum.TryParse<WindowLayoutMode>(modeRaw, ignoreCase: true, out var mode) && Enum.IsDefined(mode))
            {
                SelectedTilingModeOption = TilingModeOptions.FirstOrDefault(o => o.Value == mode) ?? TilingModeOptions[0];
            }

            TilingRows = ParseIntOrDefault(rowsRaw, 2, min: 1);
            TilingColumns = ParseIntOrDefault(colsRaw, 2, min: 1);
            TilingPadding = ParseIntOrDefault(padRaw, 8, min: 0);
            TilingGap = ParseIntOrDefault(gapRaw, 8, min: 0);
            CascadeOffsetX = ParseIntOrDefault(offXRaw, 36, min: 0);
            CascadeOffsetY = ParseIntOrDefault(offYRaw, 32, min: 0);
            if (cloudSettings is not null)
            {
                ApplyCloudSettings(cloudSettings);
            }

            ValidationError = string.Empty;

            _onTilingOptionsChanged?.Invoke(BuildTilingOptions());
        });
    }

    [RelayCommand]
    public async Task TestCloudConnectionAsync()
    {
        if (_cloudSyncService is null)
        {
            CloudTestSuccess = false;
            CloudTestMessage = "Dịch vụ Cloud Sync chưa được cấu hình.";
            return;
        }

        _dispatchToUi(() =>
        {
            IsTestingCloudConnection = true;
            CloudTestMessage = "Đang kiểm tra kết nối...";
        });

        try
        {
            var result = await _cloudSyncService.TestConnectionAsync(BuildCloudSyncSettings()).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                CloudTestSuccess = result.Success;
                CloudTestMessage = result.Message;
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                CloudTestSuccess = false;
                CloudTestMessage = $"Kiểm tra kết nối thất bại: {ex.Message}";
            });
        }
        finally
        {
            _dispatchToUi(() => IsTestingCloudConnection = false);
        }
    }

    private void ApplyCloudSettings(CloudSyncSettings s)
    {
        CloudEnabled = s.Enabled;
        SelectedCloudProviderOption = CloudProviderOptions.FirstOrDefault(o => o.Value == s.ProviderKind) ?? CloudProviderOptions[0];
        CloudMachineId = s.MachineId;
        CloudLockLeaseSeconds = s.LockLeaseSeconds;
        S3Endpoint = s.S3Endpoint;
        S3Region = s.S3Region;
        S3Bucket = s.S3Bucket;
        S3KeyPrefix = s.S3KeyPrefix;
        S3AccessKeyId = s.S3AccessKeyId;
        S3SecretAccessKey = s.S3SecretAccessKey;
        S3UsePathStyle = s.S3UsePathStyle;
        SftpHost = s.SftpHost;
        SftpPort = s.SftpPort;
        SftpUsername = s.SftpUsername;
        SftpPassword = s.SftpPassword;
        SftpPrivateKeyPath = s.SftpPrivateKeyPath;
        SftpPrivateKeyPassphrase = s.SftpPrivateKeyPassphrase;
        SftpBasePath = s.SftpBasePath;
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        ValidationError = string.Empty;
        if (ApiPort < 1 || ApiPort > 65535)
        {
            ValidationError = "Cổng Local API phải nằm trong khoảng 1–65535.";
            return;
        }

        if (string.IsNullOrWhiteSpace(ProfilesDirectory))
        {
            ValidationError = "Thư mục hồ sơ không được để trống.";
            return;
        }

        if (string.IsNullOrWhiteSpace(CoresDirectory))
        {
            ValidationError = "Thư mục gói tài nguyên trình duyệt không được để trống.";
            return;
        }

        if (TilingRows < 1 || TilingColumns < 1)
        {
            ValidationError = "Số hàng và số cột lưới phải ít nhất là 1.";
            return;
        }

        if (TilingPadding < 0 || TilingGap < 0 || CascadeOffsetX < 0 || CascadeOffsetY < 0)
        {
            ValidationError = "Đệm ngoài, khoảng cách lưới và độ lệch xếp chồng không được âm.";
            return;
        }

        CloudSyncSettings? cloudSettingsToSave = null;
        if (_cloudSyncService is not null)
        {
            cloudSettingsToSave = BuildCloudSyncSettings();
            if (cloudSettingsToSave.Enabled)
            {
                var cloudErrors = cloudSettingsToSave.Validate(requireEnabled: false);
                if (cloudErrors.Count > 0)
                {
                    ValidationError = string.Join(" ", cloudErrors);
                    return;
                }
            }
        }

        var normalizedTheme = string.Equals(SelectedThemeOption.Value, "Dark", StringComparison.OrdinalIgnoreCase) ? "Dark" : "Light";
        await _settingsRepository.SetAsync(ApiPortKey, ApiPort.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(ThemeKey, normalizedTheme).ConfigureAwait(false);
        await _settingsRepository.SetAsync(ProfilesDirKey, ProfilesDirectory.Trim()).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CoresDirKey, CoresDirectory.Trim()).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingModeKey, SelectedTilingModeOption.Value.ToString()).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingRowsKey, TilingRows.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingColumnsKey, TilingColumns.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingPaddingKey, TilingPadding.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingGapKey, TilingGap.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingCascadeOffsetXKey, CascadeOffsetX.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingCascadeOffsetYKey, CascadeOffsetY.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        if (_cloudSyncService is not null && cloudSettingsToSave is not null)
        {
            await _cloudSyncService.SaveSettingsAsync(cloudSettingsToSave).ConfigureAwait(false);
        }

        var options = BuildTilingOptions();
        _dispatchToUi(() =>
        {
            _onThemeChanged?.Invoke(normalizedTheme == "Dark");
            _onTilingOptionsChanged?.Invoke(options);
            FeedbackMessage = "Đã lưu cài đặt. Giao diện, xếp cửa sổ và Cloud Sync áp dụng ngay; khởi động lại app để đổi cổng API hoặc thư mục lưu trữ.";
        });
    }

    private static int ParseIntOrDefault(string? raw, int fallback, int min) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= min
            ? parsed
            : fallback;
}
