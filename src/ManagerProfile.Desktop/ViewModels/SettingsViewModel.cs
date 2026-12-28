using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Api;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.Services;
using ManagerProfile.Infrastructure.Browsers;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class BrowserPathItemViewModel : ViewModelBase
{
    public BrowserPathItemViewModel(BrowserEngineType engineType, string displayName)
    {
        EngineType = engineType;
        DisplayName = displayName;
    }

    public BrowserEngineType EngineType { get; }
    public string DisplayName { get; }

    [ObservableProperty]
    private string _executablePath = string.Empty;

    [ObservableProperty]
    private bool _isFound;

    [ObservableProperty]
    private bool _isManual;

    [ObservableProperty]
    private string _statusText = "Chưa phát hiện";

    public string DisplayPathText =>
        string.IsNullOrWhiteSpace(ExecutablePath) ? "Chưa tìm thấy trên máy" : ExecutablePath;

    partial void OnExecutablePathChanged(string value) => OnPropertyChanged(nameof(DisplayPathText));
}

public sealed partial class SettingsViewModel : ViewModelBase
{
    public const string ApiPortKey = "api.port";
    public const string ApiKeyKey = LocalApiOptions.ApiKeySettingKey;
    public const string ApiRequireAuthKey = LocalApiOptions.RequireAuthSettingKey;
    public const string ProxyKillSwitchEnabledKey = ProxySafetySettings.KillSwitchEnabledSettingKey;
    public const string TrashRetentionDaysKey = TrashSettings.RetentionDaysSettingKey;
    public const string UpdateAutoCheckEnabledKey = UpdateSettings.AutoCheckEnabledSettingKey;
    public const string UpdateFeedUrlKey = UpdateSettings.FeedUrlSettingKey;
    public const string UpdateIncludePrereleaseKey = UpdateSettings.IncludePrereleaseSettingKey;
    public const string UpdateAutoApplyAfterDownloadKey = UpdateSettings.AutoApplyAfterDownloadSettingKey;
    public const string ThemeKey = "ui.theme";
    public const string ProfilesDirKey = "storage.profiles_dir";
    public const string CoresDirKey = "storage.cores_dir";

    private readonly IAppSettingsRepository _settingsRepository;
    private readonly ICloudSyncService? _cloudSyncService;
    private readonly IProfileCacheCleanerService? _cacheCleaner;
    private readonly IDiagnosticsService? _diagnosticsService;
    private readonly IAppUpdateService? _updateService;
    private readonly Func<string>? _apiStatusProvider;
    private readonly Action<AppUpdateCheckResult>? _onUpdateCheckCompleted;
    private readonly string _defaultProfilesDir;
    private readonly string _defaultCoresDir;
    private readonly Action<bool>? _onThemeChanged;
    private readonly Action<Action> _dispatchToUi;
    private readonly Func<Task<string?>>? _profilesFolderPicker;
    private readonly Func<Task<string?>>? _coresFolderPicker;
    private readonly Action<string>? _onCoresDirectoryChanged;
    private readonly Action<bool, string?>? _onApiAuthChanged;
    private readonly Func<string, Task<bool>>? _clipboardWriter;
    private readonly Action<string>? _openFolderAction;
    private readonly IBrowserDetector? _browserDetector;
    private readonly Func<BrowserEngineType, Task<string?>>? _browserExecutablePicker;

    public SettingsViewModel(
        IAppSettingsRepository settingsRepository,
        string defaultProfilesDir,
        string defaultCoresDir,
        Action<bool>? onThemeChanged = null,
        Action<Action>? dispatchToUi = null,
        ICloudSyncService? cloudSyncService = null,
        Func<Task<string?>>? profilesFolderPicker = null,
        Func<Task<string?>>? coresFolderPicker = null,
        Action<string>? onCoresDirectoryChanged = null,
        Action<bool, string?>? onApiAuthChanged = null,
        Func<string, Task<bool>>? clipboardWriter = null,
        IProfileCacheCleanerService? cacheCleaner = null,
        IDiagnosticsService? diagnosticsService = null,
        IAppUpdateService? updateService = null,
        Func<string>? apiStatusProvider = null,
        Action<string>? openUrlAction = null,
        Action<AppUpdateCheckResult>? onUpdateCheckCompleted = null,
        Action<string>? openFolderAction = null,
        Action? requestAppShutdownAction = null,
        Func<(int RunningProfiles, int RunningPhones)>? runningWorkloadCountProvider = null,
        AppUpdateStateViewModel? updateState = null,
        IBrowserDetector? browserDetector = null,
        Func<BrowserEngineType, Task<string?>>? browserExecutablePicker = null)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);

        _settingsRepository = settingsRepository;
        _cloudSyncService = cloudSyncService;
        _cacheCleaner = cacheCleaner;
        _diagnosticsService = diagnosticsService;
        _updateService = updateService;
        _apiStatusProvider = apiStatusProvider;
        _onUpdateCheckCompleted = onUpdateCheckCompleted;
        _defaultProfilesDir = defaultProfilesDir;
        _defaultCoresDir = defaultCoresDir;
        _onThemeChanged = onThemeChanged;
        _dispatchToUi = dispatchToUi ?? (action => action());
        _profilesFolderPicker = profilesFolderPicker;
        _coresFolderPicker = coresFolderPicker;
        _onCoresDirectoryChanged = onCoresDirectoryChanged;
        _onApiAuthChanged = onApiAuthChanged;
        _clipboardWriter = clipboardWriter;
        _openFolderAction = openFolderAction;
        _browserDetector = browserDetector;
        _browserExecutablePicker = browserExecutablePicker;
        BrowserPaths = new ObservableCollection<BrowserPathItemViewModel>(
            BrowserDetector.SystemEngines.Select(engine =>
                new BrowserPathItemViewModel(engine, BrowserCoreAvailabilityMessages.GetEngineDisplayName(engine))));
        UpdateState = updateState ?? new AppUpdateStateViewModel(
            updateService,
            _dispatchToUi,
            openUrlAction,
            openFolderAction,
            requestAppShutdownAction,
            runningWorkloadCountProvider);
        UpdateState.PropertyChanged += OnUpdateStatePropertyChanged;
        if (_onUpdateCheckCompleted is not null)
        {
            UpdateState.CheckCompleted += (_, result) => _onUpdateCheckCompleted(result);
        }

        ThemeOptions =
        [
            new("Sáng", "Light"),
            new("Tối", "Dark"),
        ];
        CloudProviderOptions =
        [
            new("S3 / Cloudflare R2 / MinIO", CloudStorageProviderKind.S3Compatible),
            new("SFTP / VPS", CloudStorageProviderKind.Sftp),
        ];

        _selectedThemeOption = ThemeOptions[0];
        _selectedCloudProviderOption = CloudProviderOptions[0];
        _profilesDirectory = defaultProfilesDir;
        _coresDirectory = defaultCoresDir;
    }

    public IReadOnlyList<FilterOption<string>> ThemeOptions { get; }
    public IReadOnlyList<FilterOption<CloudStorageProviderKind>> CloudProviderOptions { get; }
    public ObservableCollection<BrowserPathItemViewModel> BrowserPaths { get; }
    public bool HasCloudSync => _cloudSyncService is not null;
    public bool HasBrowserDetector => _browserDetector is not null;
    public bool HasOpenFolderAction => _openFolderAction is not null;

    [ObservableProperty]
    private bool _isScanningBrowsers;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneralSelected))]
    [NotifyPropertyChangedFor(nameof(IsCloudSyncSelected))]
    [NotifyPropertyChangedFor(nameof(IsMaintenanceSelected))]
    [NotifyPropertyChangedFor(nameof(IsUpdatesSelected))]
    [NotifyPropertyChangedFor(nameof(IsDiagnosticsSelected))]
    private SettingsSection _selectedSection = SettingsSection.General;

    public bool IsGeneralSelected => SelectedSection == SettingsSection.General;
    public bool IsCloudSyncSelected => SelectedSection == SettingsSection.CloudSync;
    public bool IsMaintenanceSelected => SelectedSection == SettingsSection.Maintenance;
    public bool IsUpdatesSelected => SelectedSection == SettingsSection.Updates;
    public bool IsDiagnosticsSelected => SelectedSection == SettingsSection.Diagnostics;

    [RelayCommand]
    public void SelectSection(SettingsSection section) => SelectedSection = section;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApiPortError))]
    [NotifyPropertyChangedFor(nameof(HasApiPortError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private int _apiPort = LocalApiDefaults.DefaultPort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApiKeyError))]
    [NotifyPropertyChangedFor(nameof(HasApiKeyError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _apiRequireAuth;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApiKeyError))]
    [NotifyPropertyChangedFor(nameof(HasApiKeyError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private string _apiKey = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApiKeyPasswordChar))]
    [NotifyPropertyChangedFor(nameof(ApiKeyToggleLabel))]
    private bool _isApiKeyVisible;

    [ObservableProperty]
    private bool _proxyKillSwitchEnabled = true;

    [ObservableProperty]
    private int _trashRetentionDays = TrashSettings.DefaultRetentionDays;

    [ObservableProperty]
    private bool _isCleaningCache;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCacheCleanFeedback))]
    private string _cacheCleanFeedback = string.Empty;

    public bool HasCacheCleaner => _cacheCleaner is not null;
    public bool HasCacheCleanFeedback => !string.IsNullOrWhiteSpace(CacheCleanFeedback);
    public bool HasDiagnosticsService => _diagnosticsService is not null;
    public bool HasUpdateService => _updateService is not null || UpdateState.HasUpdateService;
    public AppUpdateStateViewModel UpdateState { get; }

    // Diagnostics & Updates Settings
    [ObservableProperty]
    private bool _autoCheckUpdatesEnabled = true;

    [ObservableProperty]
    private bool _includePrereleaseUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateFeedUrlError))]
    [NotifyPropertyChangedFor(nameof(HasUpdateFeedUrlError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private string _updateFeedUrl = UpdateSettings.DefaultFeedUrl;

    [ObservableProperty]
    private bool _isBusyDiagnostics;

    [ObservableProperty]
    private string _diagnosticsSummaryText = "Chưa tải báo cáo môi trường.";

    [ObservableProperty]
    private string _staleLockSummaryText = string.Empty;

    [ObservableProperty]
    private string _crashLogText = string.Empty;

    private string _lastFullDiagnosticsReport = string.Empty;

    // Synchronized pass-throughs backed by UpdateState (Single Source of Truth)
    public bool AutoApplyAfterDownload
    {
        get => UpdateState.AutoApplyAfterDownload;
        set
        {
            if (UpdateState.AutoApplyAfterDownload != value)
            {
                UpdateState.AutoApplyAfterDownload = value;
                OnPropertyChanged();
            }
        }
    }

    public string CurrentAppVersion => UpdateState.CurrentAppVersion;
    public string LatestAppVersion => UpdateState.LatestAppVersion;
    public string LastCheckedDisplayText => UpdateState.LastCheckedDisplayText;
    public bool HasUpdateAvailable => UpdateState.HasUpdateAvailable;
    public string UpdateReleaseUrl => UpdateState.UpdateReleaseUrl;
    public string UpdateReleaseNotes => UpdateState.UpdateReleaseNotes;
    public string UpdatePublishedAtText => UpdateState.UpdatePublishedAtText;
    public string UpdateAssetName => UpdateState.UpdateAssetName;
    public string UpdateAssetSizeText => UpdateState.UpdateAssetSizeText;
    public string UpdateStatusMessage => UpdateState.UpdateStatusMessage;
    public string UpdateActionFeedback => UpdateState.ActionFeedback;
    public bool IsCheckingUpdates => UpdateState.IsCheckingUpdates;
    public bool IsDownloadingUpdate => UpdateState.IsDownloadInProgress;
    public double DownloadProgressPercent => UpdateState.DownloadProgressPercent;
    public string DownloadSpeedText => UpdateState.DownloadSpeedText;
    public string DownloadStageText => UpdateState.DownloadStageText;
    public bool HasDownloadedUpdate => UpdateState.HasDownloadedUpdate;
    public string DownloadedFilePath => UpdateState.DownloadedFilePath;
    public string VerifiedSha256 => UpdateState.VerifiedSha256;
    public bool IsPendingRestartConfirm => UpdateState.IsPendingRestartConfirm;
    public string RestartWarningText => UpdateState.RestartWarningText;
    public bool HasUpdateReleaseUrl => UpdateState.HasUpdateReleaseUrl;
    public bool HasUpdateReleaseNotes => UpdateState.HasUpdateReleaseNotes;
    public bool HasUpdateActionFeedback => UpdateState.HasActionFeedback;
    public bool HasDownloadProgress => UpdateState.HasDownloadProgress;
    public string DownloadPercentLabel => UpdateState.DownloadPercentLabel;
    public bool CanStartDownload => UpdateState.CanStartDownload;
    public bool CanOpenDownloadFolder => UpdateState.CanOpenDownloadFolder;
    public bool CanSkipCurrentUpdate => UpdateState.CanSkipCurrentUpdate;

    public string UpdateFeedUrlError
    {
        get
        {
            var trimmed = UpdateFeedUrl?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(trimmed))
            {
                return string.Empty;
            }

            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return "URL nguồn cập nhật phải là địa chỉ HTTP/HTTPS hợp lệ.";
            }

            return string.Empty;
        }
    }

    public bool HasUpdateFeedUrlError => !string.IsNullOrEmpty(UpdateFeedUrlError);

    public void ApplyUpdateCheckResult(AppUpdateCheckResult result) =>
        UpdateState.ApplyCheckResult(result);

    [RelayCommand]
    public Task CheckForUpdatesAsync() => UpdateState.CheckForUpdatesAsync();

    [RelayCommand]
    public Task DownloadUpdateAsync() => UpdateState.DownloadUpdateAsync();

    [RelayCommand]
    public void CancelDownloadUpdate() => UpdateState.CancelDownloadUpdate();

    [RelayCommand]
    public Task ApplyUpdateAndRestartAsync() => UpdateState.ApplyUpdateAndRestartAsync();

    [RelayCommand]
    public void CancelRestartConfirm() => UpdateState.CancelRestartConfirm();

    [RelayCommand]
    public void OpenUpdateDownloadFolder() => UpdateState.OpenDownloadFolder();

    [RelayCommand]
    public Task SkipUpdateVersionAsync() => UpdateState.SkipCurrentVersionAsync();

    [RelayCommand]
    public void OpenUpdateDownload() => UpdateState.OpenReleasePage();

    private void OnUpdateStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppUpdateStateViewModel.CurrentAppVersion): OnPropertyChanged(nameof(CurrentAppVersion)); break;
            case nameof(AppUpdateStateViewModel.AutoApplyAfterDownload): OnPropertyChanged(nameof(AutoApplyAfterDownload)); break;
            case nameof(AppUpdateStateViewModel.LatestAppVersion): OnPropertyChanged(nameof(LatestAppVersion)); break;
            case nameof(AppUpdateStateViewModel.LastCheckedDisplayText): OnPropertyChanged(nameof(LastCheckedDisplayText)); break;
            case nameof(AppUpdateStateViewModel.HasUpdateAvailable): OnPropertyChanged(nameof(HasUpdateAvailable)); break;
            case nameof(AppUpdateStateViewModel.UpdateReleaseUrl): OnPropertyChanged(nameof(UpdateReleaseUrl)); break;
            case nameof(AppUpdateStateViewModel.UpdateReleaseNotes): OnPropertyChanged(nameof(UpdateReleaseNotes)); break;
            case nameof(AppUpdateStateViewModel.UpdatePublishedAtText): OnPropertyChanged(nameof(UpdatePublishedAtText)); break;
            case nameof(AppUpdateStateViewModel.UpdateAssetName): OnPropertyChanged(nameof(UpdateAssetName)); break;
            case nameof(AppUpdateStateViewModel.UpdateAssetSizeText): OnPropertyChanged(nameof(UpdateAssetSizeText)); break;
            case nameof(AppUpdateStateViewModel.UpdateStatusMessage): OnPropertyChanged(nameof(UpdateStatusMessage)); break;
            case nameof(AppUpdateStateViewModel.ActionFeedback): OnPropertyChanged(nameof(UpdateActionFeedback)); break;
            case nameof(AppUpdateStateViewModel.IsCheckingUpdates): OnPropertyChanged(nameof(IsCheckingUpdates)); break;
            case nameof(AppUpdateStateViewModel.IsDownloadInProgress): OnPropertyChanged(nameof(IsDownloadingUpdate)); break;
            case nameof(AppUpdateStateViewModel.DownloadProgressPercent): OnPropertyChanged(nameof(DownloadProgressPercent)); break;
            case nameof(AppUpdateStateViewModel.DownloadSpeedText): OnPropertyChanged(nameof(DownloadSpeedText)); break;
            case nameof(AppUpdateStateViewModel.DownloadStageText): OnPropertyChanged(nameof(DownloadStageText)); break;
            case nameof(AppUpdateStateViewModel.HasDownloadedUpdate): OnPropertyChanged(nameof(HasDownloadedUpdate)); break;
            case nameof(AppUpdateStateViewModel.DownloadedFilePath): OnPropertyChanged(nameof(DownloadedFilePath)); break;
            case nameof(AppUpdateStateViewModel.VerifiedSha256): OnPropertyChanged(nameof(VerifiedSha256)); break;
            case nameof(AppUpdateStateViewModel.IsPendingRestartConfirm): OnPropertyChanged(nameof(IsPendingRestartConfirm)); break;
            case nameof(AppUpdateStateViewModel.RestartWarningText): OnPropertyChanged(nameof(RestartWarningText)); break;
            case nameof(AppUpdateStateViewModel.HasUpdateReleaseUrl): OnPropertyChanged(nameof(HasUpdateReleaseUrl)); break;
            case nameof(AppUpdateStateViewModel.HasUpdateReleaseNotes): OnPropertyChanged(nameof(HasUpdateReleaseNotes)); break;
            case nameof(AppUpdateStateViewModel.HasActionFeedback): OnPropertyChanged(nameof(HasUpdateActionFeedback)); break;
            case nameof(AppUpdateStateViewModel.HasDownloadProgress): OnPropertyChanged(nameof(HasDownloadProgress)); break;
            case nameof(AppUpdateStateViewModel.DownloadPercentLabel): OnPropertyChanged(nameof(DownloadPercentLabel)); break;
            case nameof(AppUpdateStateViewModel.CanStartDownload): OnPropertyChanged(nameof(CanStartDownload)); break;
            case nameof(AppUpdateStateViewModel.CanOpenDownloadFolder): OnPropertyChanged(nameof(CanOpenDownloadFolder)); break;
            case nameof(AppUpdateStateViewModel.CanSkipCurrentUpdate): OnPropertyChanged(nameof(CanSkipCurrentUpdate)); break;
        }
    }

    [RelayCommand]
    public async Task RefreshDiagnosticsAsync()
    {
        if (_diagnosticsService is null || IsBusyDiagnostics)
        {
            return;
        }

        _dispatchToUi(() => IsBusyDiagnostics = true);
        try
        {
            var report = await _diagnosticsService.BuildReportAsync(
                CurrentAppVersion,
                _apiStatusProvider?.Invoke() ?? "—",
                CoresDirectory,
                maxLogLines: 150).ConfigureAwait(false);
            var lockScan = await _diagnosticsService.ScanStaleLocksAsync().ConfigureAwait(false);

            var diskText = report.ProfilesDiskFreeBytes.HasValue
                ? StorageSizeFormatter.FormatBytes(report.ProfilesDiskFreeBytes.Value)
                : "Không xác định";
            var summary =
                $"Phiên bản: v{report.AppVersion} • OS: {report.OsDescription} ({report.Architecture})\n" +
                $"Local API: {report.ApiStatus} • Hồ sơ: {report.RunningProfilesCount}/{report.TotalProfilesCount} đang chạy\n" +
                $"Thư mục hồ sơ: {report.ProfilesRootDirectory} (trống: {diskText})\n" +
                $"Thư mục lõi: {report.CoresDirectory}\n" +
                $"Tệp log crash: {report.CrashLogPath} ({StorageSizeFormatter.FormatBytes(report.CrashLogSizeBytes)})";

            _lastFullDiagnosticsReport = string.IsNullOrWhiteSpace(report.RecentLogsText)
                ? summary
                : $"{summary}\n\n--- Crash / App Logs ---\n{report.RecentLogsText}";

            _dispatchToUi(() =>
            {
                DiagnosticsSummaryText = summary;
                StaleLockSummaryText = lockScan.LockFiles.Count == 0
                    ? $"Không phát hiện khóa treo trên {lockScan.ScannedProfilesCount} hồ sơ đã dừng (bỏ qua {lockScan.SkippedRunningCount} đang chạy)."
                    : $"Phát hiện {lockScan.LockFiles.Count} khóa treo (SingletonLock/Socket/Cookie/lockfile) trên {lockScan.ScannedProfilesCount} hồ sơ đã dừng.";
                CrashLogText = string.IsNullOrWhiteSpace(report.RecentLogsText)
                    ? "(Chưa có log lỗi nào trong crash.log)"
                    : report.RecentLogsText;
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => DiagnosticsSummaryText = $"Không tạo được báo cáo chẩn đoán: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsBusyDiagnostics = false);
        }
    }

    [RelayCommand]
    public async Task ScanAndCleanStaleLocksAsync()
    {
        if (_diagnosticsService is null || IsBusyDiagnostics)
        {
            return;
        }

        _dispatchToUi(() => IsBusyDiagnostics = true);
        try
        {
            var result = await _diagnosticsService.CleanStaleLocksAsync().ConfigureAwait(false);
            var skipNote = result.SkippedRunningCount > 0
                ? $" (bỏ qua {result.SkippedRunningCount} hồ sơ đang chạy)"
                : string.Empty;
            var failNote = result.FailedCount > 0 ? $" · {result.FailedCount} lỗi" : string.Empty;
            _dispatchToUi(() =>
                StaleLockSummaryText = $"Đã dọn {result.DeletedCount} tệp khóa bị treo{skipNote}{failNote}.");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => StaleLockSummaryText = $"Dọn khóa bị treo thất bại: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsBusyDiagnostics = false);
        }
    }

    [RelayCommand]
    public async Task CopyDiagnosticsReportAsync()
    {
        if (string.IsNullOrWhiteSpace(_lastFullDiagnosticsReport))
        {
            await RefreshDiagnosticsAsync().ConfigureAwait(false);
        }

        if (_clipboardWriter is null)
        {
            FeedbackMessage = "Không truy cập được khay nhớ tạm trên môi trường hiện tại.";
            return;
        }

        var ok = await _clipboardWriter(_lastFullDiagnosticsReport).ConfigureAwait(false);
        _dispatchToUi(() => FeedbackMessage = ok
            ? "Đã sao chép báo cáo chẩn đoán vào khay nhớ tạm."
            : "Không sao chép tự động được báo cáo chẩn đoán.");
    }

    [RelayCommand]
    public async Task ClearCrashLogsAsync()
    {
        if (_diagnosticsService is null || IsBusyDiagnostics)
        {
            return;
        }

        var deleted = await _diagnosticsService.ClearOldLogsAsync().ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            CrashLogText = "(Đã xóa log cũ)";
            StaleLockSummaryText = $"Đã xóa {deleted} tệp log sự cố.";
        });
    }

    [RelayCommand]
    public async Task CleanAllCachesAsync()
    {
        if (_cacheCleaner is null || IsCleaningCache)
        {
            return;
        }

        _dispatchToUi(() =>
        {
            IsCleaningCache = true;
            CacheCleanFeedback = "Đang quét và dọn bộ nhớ đệm...";
        });

        try
        {
            var result = await _cacheCleaner.CleanProfilesAsync(profileIds: null).ConfigureAwait(false);
            var freedText = StorageSizeFormatter.FormatBytes(result.FreedBytes);
            var skipNote = result.SkippedRunningCount > 0
                ? $" (bỏ qua {result.SkippedRunningCount} hồ sơ đang chạy)"
                : string.Empty;
            _dispatchToUi(() =>
                CacheCleanFeedback = $"Đã dọn Cache {result.CleanedProfilesCount} hồ sơ: xóa {result.DeletedFilesCount} tệp, giải phóng {freedText}{skipNote}.");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => CacheCleanFeedback = $"Dọn Cache thất bại: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsCleaningCache = false);
        }
    }

    public char ApiKeyPasswordChar => IsApiKeyVisible ? '\0' : '•';
    public string ApiKeyToggleLabel => IsApiKeyVisible ? "Ẩn" : "Hiện";

    public string ApiKeyError =>
        ApiRequireAuth && string.IsNullOrWhiteSpace(ApiKey)
            ? "Vui lòng nhập hoặc tạo API Key trước khi bật xác thực X-API-Key."
            : string.Empty;

    public bool HasApiKeyError => !string.IsNullOrEmpty(ApiKeyError);

    [RelayCommand]
    public void ToggleApiKeyVisibility() => IsApiKeyVisible = !IsApiKeyVisible;

    [RelayCommand]
    public void GenerateApiKey()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        var generated = Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        ApiKey = generated;
        IsApiKeyVisible = true;
        FeedbackMessage = "Đã tạo khóa API ngẫu nhiên 256-bit. Nhấn 'Lưu cài đặt' để áp dụng.";
    }

    [RelayCommand]
    public async Task CopyApiKeyAsync()
    {
        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            FeedbackMessage = "Chưa có API Key để sao chép.";
            return;
        }

        if (_clipboardWriter is null)
        {
            FeedbackMessage = "Không truy cập được khay nhớ tạm trên môi trường hiện tại.";
            return;
        }

        try
        {
            var ok = await _clipboardWriter(ApiKey).ConfigureAwait(false);
            _dispatchToUi(() => FeedbackMessage = ok
                ? "Đã sao chép X-API-Key vào khay nhớ tạm."
                : "Không sao chép tự động được API Key.");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Lỗi sao chép API Key: {ex.Message}");
        }
    }

    [ObservableProperty]
    private FilterOption<string> _selectedThemeOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfilesDirectoryError))]
    [NotifyPropertyChangedFor(nameof(HasProfilesDirectoryError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private string _profilesDirectory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoresDirectoryError))]
    [NotifyPropertyChangedFor(nameof(HasCoresDirectoryError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private string _coresDirectory;

    [ObservableProperty]
    private string _validationError = string.Empty;

    [ObservableProperty]
    private string _feedbackMessage = string.Empty;

    public string ApiPortError => InputValidationHelper.ValidateApiPort(ApiPort);
    public bool HasApiPortError => !string.IsNullOrEmpty(ApiPortError);

    public string ProfilesDirectoryError => InputValidationHelper.ValidateRequiredText(
        ProfilesDirectory, "Thư mục hồ sơ không được để trống.");
    public bool HasProfilesDirectoryError => !string.IsNullOrEmpty(ProfilesDirectoryError);

    public string CoresDirectoryError => InputValidationHelper.ValidateRequiredText(
        CoresDirectory, "Thư mục gói tài nguyên trình duyệt không được để trống.");
    public bool HasCoresDirectoryError => !string.IsNullOrEmpty(CoresDirectoryError);

    public string S3EndpointError => InputValidationHelper.ValidateCloudSettingsEndpoint(
        CloudEnabled && HasCloudSync, SelectedCloudProviderOption.Value, S3Endpoint);
    public bool HasS3EndpointError => !string.IsNullOrEmpty(S3EndpointError);

    public string SftpPortError => InputValidationHelper.ValidateCloudSftpPort(
        CloudEnabled && HasCloudSync, SelectedCloudProviderOption.Value, SftpPort);
    public bool HasSftpPortError => !string.IsNullOrEmpty(SftpPortError);

    public string CloudEncryptionPassphraseError =>
        CloudEnabled && HasCloudSync && CloudEnableClientEncryption && string.IsNullOrWhiteSpace(CloudEncryptionPassphrase)
            ? "Vui lòng nhập Passphrase E2E khi bật mã hóa đầu-cuối Cloud Sync."
            : string.Empty;
    public bool HasCloudEncryptionPassphraseError => !string.IsNullOrEmpty(CloudEncryptionPassphraseError);

    public bool CanSave =>
        !HasApiPortError &&
        !HasApiKeyError &&
        !HasProfilesDirectoryError &&
        !HasCoresDirectoryError &&
        !HasUpdateFeedUrlError &&
        !HasS3EndpointError &&
        !HasSftpPortError &&
        !HasCloudEncryptionPassphraseError;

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
    public void OpenCoresDirectory()
    {
        if (_openFolderAction is null || string.IsNullOrWhiteSpace(CoresDirectory))
        {
            return;
        }

        try
        {
            _openFolderAction(CoresDirectory.Trim());
        }
        catch (Exception ex)
        {
            ValidationError = $"Không thể mở thư mục lõi: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task RefreshBrowserDetectionAsync()
    {
        if (_browserDetector is null || IsScanningBrowsers)
        {
            return;
        }

        _dispatchToUi(() => IsScanningBrowsers = true);
        try
        {
            await _browserDetector.SyncSystemBrowsersAsync().ConfigureAwait(false);
            var detections = await _browserDetector.DetectAllAsync().ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                ApplyBrowserDetections(detections);
                var foundCount = detections.Count(d => d.IsFound);
                FeedbackMessage = $"Đã quét lại trình duyệt: tìm thấy {foundCount}/{detections.Count}.";
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ValidationError = $"Không thể quét lại trình duyệt: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsScanningBrowsers = false);
        }
    }

    [RelayCommand]
    public async Task BrowseBrowserExecutableAsync(BrowserEngineType engineType)
    {
        if (_browserDetector is null || _browserExecutablePicker is null)
        {
            return;
        }

        try
        {
            var picked = await _browserExecutablePicker(engineType).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(picked))
            {
                return;
            }

            await _browserDetector.SetManualPathAsync(engineType, picked).ConfigureAwait(false);
            await _browserDetector.SyncSystemBrowsersAsync().ConfigureAwait(false);
            var detections = await _browserDetector.DetectAllAsync().ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                ValidationError = string.Empty;
                ApplyBrowserDetections(detections);
                FeedbackMessage = $"Đã đặt đường dẫn thủ công cho {BrowserCoreAvailabilityMessages.GetEngineDisplayName(engineType)}: {picked}";
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ValidationError = $"Không thể cập nhật đường dẫn trình duyệt: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ClearBrowserManualPathAsync(BrowserEngineType engineType)
    {
        if (_browserDetector is null)
        {
            return;
        }

        try
        {
            await _browserDetector.ClearManualPathAsync(engineType).ConfigureAwait(false);
            await _browserDetector.SyncSystemBrowsersAsync().ConfigureAwait(false);
            var detections = await _browserDetector.DetectAllAsync().ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                ValidationError = string.Empty;
                ApplyBrowserDetections(detections);
                FeedbackMessage = $"Đã chuyển {BrowserCoreAvailabilityMessages.GetEngineDisplayName(engineType)} về tự động nhận diện.";
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ValidationError = $"Không thể xóa đường dẫn thủ công: {ex.Message}");
        }
    }

    private void ApplyBrowserDetections(IReadOnlyList<BrowserDetectionResult> detections)
    {
        foreach (var detection in detections)
        {
            var item = BrowserPaths.FirstOrDefault(b => b.EngineType == detection.EngineType);
            if (item is null)
            {
                continue;
            }

            item.IsFound = detection.IsFound;
            item.IsManual = detection.IsCustomPath;
            item.ExecutablePath = detection.ExecutablePath ?? string.Empty;
            if (detection.IsFound)
            {
                var sourceLabel = detection.IsCustomPath
                    ? "Thủ công"
                    : string.Equals(detection.Source, "CoresDir", StringComparison.Ordinal)
                        ? "Thư mục lõi"
                        : "Tự động";
                var verSuffix = string.IsNullOrWhiteSpace(detection.Version) ? string.Empty : $" · v{detection.Version}";
                item.StatusText = $"{sourceLabel}{verSuffix}";
            }
            else
            {
                item.StatusText = detection.IsCustomPath ? "Đường dẫn không tồn tại" : "Chưa phát hiện";
            }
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
    [NotifyPropertyChangedFor(nameof(S3EndpointError))]
    [NotifyPropertyChangedFor(nameof(HasS3EndpointError))]
    [NotifyPropertyChangedFor(nameof(SftpPortError))]
    [NotifyPropertyChangedFor(nameof(HasSftpPortError))]
    [NotifyPropertyChangedFor(nameof(CloudEncryptionPassphraseError))]
    [NotifyPropertyChangedFor(nameof(HasCloudEncryptionPassphraseError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _cloudEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CloudEncryptionPassphraseError))]
    [NotifyPropertyChangedFor(nameof(HasCloudEncryptionPassphraseError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _cloudEnableClientEncryption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CloudEncryptionPassphraseError))]
    [NotifyPropertyChangedFor(nameof(HasCloudEncryptionPassphraseError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private string _cloudEncryptionPassphrase = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCloudS3Selected))]
    [NotifyPropertyChangedFor(nameof(IsCloudSftpSelected))]
    [NotifyPropertyChangedFor(nameof(S3EndpointError))]
    [NotifyPropertyChangedFor(nameof(HasS3EndpointError))]
    [NotifyPropertyChangedFor(nameof(SftpPortError))]
    [NotifyPropertyChangedFor(nameof(HasSftpPortError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private FilterOption<CloudStorageProviderKind> _selectedCloudProviderOption;

    [ObservableProperty]
    private string _cloudMachineId = string.Empty;

    [ObservableProperty]
    private int _cloudLockLeaseSeconds = CloudSyncSettings.DefaultLockLeaseSeconds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(S3EndpointError))]
    [NotifyPropertyChangedFor(nameof(HasS3EndpointError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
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
    [NotifyPropertyChangedFor(nameof(SftpPortError))]
    [NotifyPropertyChangedFor(nameof(HasSftpPortError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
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
        EnableClientEncryption = CloudEnableClientEncryption,
        EncryptionPassphrase = CloudEncryptionPassphrase ?? string.Empty,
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

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var apiPortRaw = await _settingsRepository.GetAsync(ApiPortKey, cancellationToken).ConfigureAwait(false);
        var apiRequireAuthRaw = await _settingsRepository.GetAsync(ApiRequireAuthKey, cancellationToken).ConfigureAwait(false);
        var apiKeyRaw = await _settingsRepository.GetAsync(ApiKeyKey, cancellationToken).ConfigureAwait(false);
        var killSwitchRaw = await _settingsRepository.GetAsync(ProxyKillSwitchEnabledKey, cancellationToken).ConfigureAwait(false);
        var trashRetentionRaw = await _settingsRepository.GetAsync(TrashRetentionDaysKey, cancellationToken).ConfigureAwait(false);
        var updateAutoCheckRaw = await _settingsRepository.GetAsync(UpdateAutoCheckEnabledKey, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(updateAutoCheckRaw))
        {
            updateAutoCheckRaw = await _settingsRepository.GetAsync(UpdateSettings.LegacyAutoCheckEnabledSettingKey, cancellationToken).ConfigureAwait(false);
        }

        var updateIncludePrereleaseRaw = await _settingsRepository.GetAsync(UpdateIncludePrereleaseKey, cancellationToken).ConfigureAwait(false);
        var updateAutoApplyRaw = await _settingsRepository.GetAsync(UpdateAutoApplyAfterDownloadKey, cancellationToken).ConfigureAwait(false);
        var updateFeedUrlRaw = await _settingsRepository.GetAsync(UpdateFeedUrlKey, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(updateFeedUrlRaw))
        {
            var legacyRepoRaw = await _settingsRepository.GetAsync(UpdateSettings.LegacyGitHubRepoSettingKey, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(legacyRepoRaw))
            {
                updateFeedUrlRaw = $"https://api.github.com/repos/{legacyRepoRaw.Trim()}/releases/latest";
            }
        }

        var lastCheckedRaw = await _settingsRepository.GetAsync(UpdateSettings.LastCheckedUtcSettingKey, cancellationToken).ConfigureAwait(false);
        var themeRaw = await _settingsRepository.GetAsync(ThemeKey, cancellationToken).ConfigureAwait(false);
        var profilesRaw = await _settingsRepository.GetAsync(ProfilesDirKey, cancellationToken).ConfigureAwait(false);
        var coresRaw = await _settingsRepository.GetAsync(CoresDirKey, cancellationToken).ConfigureAwait(false);
        CloudSyncSettings? cloudSettings = null;
        if (_cloudSyncService is not null)
        {
            cloudSettings = await _cloudSyncService.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<BrowserDetectionResult>? browserDetections = null;
        if (_browserDetector is not null)
        {
            try
            {
                browserDetections = await _browserDetector.DetectAllAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Non-fatal in Settings view load.
            }
        }

        _dispatchToUi(() =>
        {
            ApiPort = int.TryParse(apiPortRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) &&
                      port is >= InputValidationHelper.MinApiPort and <= InputValidationHelper.MaxPort
                ? port
                : LocalApiDefaults.DefaultPort;
            ApiRequireAuth = string.Equals(apiRequireAuthRaw, "true", StringComparison.OrdinalIgnoreCase);
            ApiKey = apiKeyRaw ?? string.Empty;
            ProxyKillSwitchEnabled = !string.Equals(killSwitchRaw, "false", StringComparison.OrdinalIgnoreCase);
            TrashRetentionDays = TrashSettings.ParseRetentionDays(trashRetentionRaw);
            AutoCheckUpdatesEnabled = !string.Equals(updateAutoCheckRaw, "false", StringComparison.OrdinalIgnoreCase);
            IncludePrereleaseUpdates = string.Equals(updateIncludePrereleaseRaw, "true", StringComparison.OrdinalIgnoreCase);
            AutoApplyAfterDownload = !string.Equals(updateAutoApplyRaw, "false", StringComparison.OrdinalIgnoreCase);
            UpdateFeedUrl = string.IsNullOrWhiteSpace(updateFeedUrlRaw) ? UpdateSettings.DefaultFeedUrl : updateFeedUrlRaw.Trim();
            if (!string.IsNullOrWhiteSpace(lastCheckedRaw) &&
                DateTimeOffset.TryParse(lastCheckedRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedLastChecked))
            {
                UpdateState.ApplyLastCheckedTimestamp(parsedLastChecked.ToUniversalTime());
            }
            // Light is the default; only an explicitly saved "Dark" selects dark mode.
            SelectedThemeOption = string.Equals(themeRaw, "Dark", StringComparison.OrdinalIgnoreCase)
                ? ThemeOptions[1]
                : ThemeOptions[0];
            ProfilesDirectory = string.IsNullOrWhiteSpace(profilesRaw) ? _defaultProfilesDir : profilesRaw.Trim();
            CoresDirectory = string.IsNullOrWhiteSpace(coresRaw) ? _defaultCoresDir : coresRaw.Trim();

            if (cloudSettings is not null)
            {
                ApplyCloudSettings(cloudSettings);
            }

            if (browserDetections is not null)
            {
                ApplyBrowserDetections(browserDetections);
            }

            ValidationError = string.Empty;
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
        CloudLockLeaseSeconds = Math.Clamp(s.LockLeaseSeconds, CloudSyncSettings.MinLockLeaseSeconds, CloudSyncSettings.MaxLockLeaseSeconds);
        CloudEnableClientEncryption = s.EnableClientEncryption;
        CloudEncryptionPassphrase = s.EncryptionPassphrase;
        S3Endpoint = s.S3Endpoint;
        S3Region = s.S3Region;
        S3Bucket = s.S3Bucket;
        S3KeyPrefix = s.S3KeyPrefix;
        S3AccessKeyId = s.S3AccessKeyId;
        S3SecretAccessKey = s.S3SecretAccessKey;
        S3UsePathStyle = s.S3UsePathStyle;
        SftpHost = s.SftpHost;
        SftpPort = Math.Clamp(s.SftpPort, InputValidationHelper.MinProxyPort, InputValidationHelper.MaxPort);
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
        var apiPortError = InputValidationHelper.ValidateApiPort(ApiPort);
        if (!string.IsNullOrEmpty(apiPortError))
        {
            ValidationError = apiPortError;
            return;
        }

        if (!string.IsNullOrEmpty(ApiKeyError))
        {
            ValidationError = ApiKeyError;
            return;
        }

        if (!string.IsNullOrEmpty(ProfilesDirectoryError))
        {
            ValidationError = ProfilesDirectoryError;
            return;
        }

        if (!string.IsNullOrEmpty(CoresDirectoryError))
        {
            ValidationError = CoresDirectoryError;
            return;
        }

        if (!string.IsNullOrEmpty(UpdateFeedUrlError))
        {
            ValidationError = UpdateFeedUrlError;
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
        var trimmedCoresDir = CoresDirectory.Trim();
        var trimmedApiKey = ApiKey?.Trim() ?? string.Empty;

        var clampedRetention = Math.Clamp(TrashRetentionDays, 0, TrashSettings.MaxRetentionDays);
        TrashRetentionDays = clampedRetention;

        await _settingsRepository.SetAsync(ApiPortKey, ApiPort.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(ApiRequireAuthKey, ApiRequireAuth ? "true" : "false").ConfigureAwait(false);
        await _settingsRepository.SetAsync(ApiKeyKey, trimmedApiKey).ConfigureAwait(false);
        await _settingsRepository.SetAsync(ProxyKillSwitchEnabledKey, ProxyKillSwitchEnabled ? "true" : "false").ConfigureAwait(false);
        await _settingsRepository.SetAsync(TrashRetentionDaysKey, clampedRetention.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(UpdateAutoCheckEnabledKey, AutoCheckUpdatesEnabled ? "true" : "false").ConfigureAwait(false);
        await _settingsRepository.SetAsync(UpdateIncludePrereleaseKey, IncludePrereleaseUpdates ? "true" : "false").ConfigureAwait(false);
        await _settingsRepository.SetAsync(UpdateAutoApplyAfterDownloadKey, AutoApplyAfterDownload ? "true" : "false").ConfigureAwait(false);
        await _settingsRepository.SetAsync(UpdateFeedUrlKey, string.IsNullOrWhiteSpace(UpdateFeedUrl) ? UpdateSettings.DefaultFeedUrl : UpdateFeedUrl.Trim()).ConfigureAwait(false);
        await _settingsRepository.SetAsync(ThemeKey, normalizedTheme).ConfigureAwait(false);
        await _settingsRepository.SetAsync(ProfilesDirKey, ProfilesDirectory.Trim()).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CoresDirKey, trimmedCoresDir).ConfigureAwait(false);
        if (_cloudSyncService is not null && cloudSettingsToSave is not null)
        {
            await _cloudSyncService.SaveSettingsAsync(cloudSettingsToSave).ConfigureAwait(false);
        }

        _onCoresDirectoryChanged?.Invoke(trimmedCoresDir);
        _onApiAuthChanged?.Invoke(ApiRequireAuth, trimmedApiKey);

        _dispatchToUi(() =>
        {
            _onThemeChanged?.Invoke(normalizedTheme == "Dark");
            FeedbackMessage = "Đã lưu cài đặt. Giao diện, xác thực X-API-Key, Proxy Kill-Switch, thư mục gói trình duyệt và Cloud Sync áp dụng ngay; khởi động lại app để đổi cổng API hoặc thư mục hồ sơ (hoặc nếu đang có phiên tải gói).";
        });
    }
}
