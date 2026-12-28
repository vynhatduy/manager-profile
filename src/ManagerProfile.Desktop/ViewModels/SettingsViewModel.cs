using System.Globalization;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Api;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Versioning;
using ManagerProfile.Desktop.Services;

namespace ManagerProfile.Desktop.ViewModels;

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
    public const string ThemeKey = "ui.theme";
    public const string ProfilesDirKey = "storage.profiles_dir";
    public const string CoresDirKey = "storage.cores_dir";

    private readonly IAppSettingsRepository _settingsRepository;
    private readonly ICloudSyncService? _cloudSyncService;
    private readonly IProfileCacheCleanerService? _cacheCleaner;
    private readonly IDiagnosticsService? _diagnosticsService;
    private readonly IAppUpdateService? _updateService;
    private readonly Func<string>? _apiStatusProvider;
    private readonly Action<string>? _openUrlAction;
    private readonly Action<string>? _openFolderAction;
    private readonly Action? _requestAppShutdownAction;
    private readonly Func<(int RunningProfiles, int RunningPhones)>? _runningWorkloadCountProvider;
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
        Func<(int RunningProfiles, int RunningPhones)>? runningWorkloadCountProvider = null)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);

        _settingsRepository = settingsRepository;
        _cloudSyncService = cloudSyncService;
        _cacheCleaner = cacheCleaner;
        _diagnosticsService = diagnosticsService;
        _updateService = updateService;
        _apiStatusProvider = apiStatusProvider;
        _openUrlAction = openUrlAction;
        _openFolderAction = openFolderAction;
        _requestAppShutdownAction = requestAppShutdownAction;
        _runningWorkloadCountProvider = runningWorkloadCountProvider;
        _onUpdateCheckCompleted = onUpdateCheckCompleted;
        _currentAppVersion = updateService?.GetCurrentVersion() ?? "1.0.0";
        _defaultProfilesDir = defaultProfilesDir;
        _defaultCoresDir = defaultCoresDir;
        _onThemeChanged = onThemeChanged;
        _dispatchToUi = dispatchToUi ?? (action => action());
        _profilesFolderPicker = profilesFolderPicker;
        _coresFolderPicker = coresFolderPicker;
        _onCoresDirectoryChanged = onCoresDirectoryChanged;
        _onApiAuthChanged = onApiAuthChanged;
        _clipboardWriter = clipboardWriter;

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
    public bool HasCloudSync => _cloudSyncService is not null;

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
    public bool HasUpdateService => _updateService is not null;

    // Diagnostics & Updates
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
    private string _currentAppVersion = "1.0.0";

    [ObservableProperty]
    private string _latestAppVersion = "—";

    [ObservableProperty]
    private string _lastCheckedDisplayText = "Chưa từng kiểm tra";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartDownload))]
    [NotifyPropertyChangedFor(nameof(CanSkipCurrentUpdate))]
    private bool _hasUpdateAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateReleaseUrl))]
    private string _updateReleaseUrl = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateReleaseNotes))]
    private string _updateReleaseNotes = string.Empty;

    [ObservableProperty]
    private string _updatePublishedAtText = "—";

    [ObservableProperty]
    private string _updateAssetName = "—";

    [ObservableProperty]
    private string _updateAssetSizeText = "—";

    [ObservableProperty]
    private string _updateStatusMessage = "Chưa kiểm tra cập nhật.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateActionFeedback))]
    private string _updateActionFeedback = string.Empty;

    [ObservableProperty]
    private bool _isCheckingUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartDownload))]
    [NotifyPropertyChangedFor(nameof(HasDownloadProgress))]
    private bool _isDownloadingUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownloadProgress))]
    [NotifyPropertyChangedFor(nameof(DownloadPercentLabel))]
    private double _downloadProgressPercent;

    [ObservableProperty]
    private string _downloadSpeedText = string.Empty;

    [ObservableProperty]
    private string _downloadStageText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownloadProgress))]
    private bool _hasDownloadedUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenDownloadFolder))]
    private string _downloadedFilePath = string.Empty;

    [ObservableProperty]
    private string _verifiedSha256 = string.Empty;

    [ObservableProperty]
    private bool _isPendingRestartConfirm;

    [ObservableProperty]
    private string _restartWarningText = string.Empty;

    [ObservableProperty]
    private bool _isBusyDiagnostics;

    [ObservableProperty]
    private string _diagnosticsSummaryText = "Chưa tải báo cáo môi trường.";

    [ObservableProperty]
    private string _staleLockSummaryText = string.Empty;

    [ObservableProperty]
    private string _crashLogText = string.Empty;

    private string _lastFullDiagnosticsReport = string.Empty;
    private AppUpdateInfo? _availableUpdateInfo;
    private CancellationTokenSource? _downloadCts;

    public bool HasUpdateReleaseUrl => !string.IsNullOrWhiteSpace(UpdateReleaseUrl);
    public bool HasUpdateReleaseNotes => !string.IsNullOrWhiteSpace(UpdateReleaseNotes);
    public bool HasUpdateActionFeedback => !string.IsNullOrWhiteSpace(UpdateActionFeedback);
    public bool HasDownloadProgress => IsDownloadingUpdate || HasDownloadedUpdate || DownloadProgressPercent > 0;
    public string DownloadPercentLabel => $"{DownloadProgressPercent:0.#}%";
    public bool CanStartDownload => HasUpdateAvailable && !IsDownloadingUpdate && !string.IsNullOrWhiteSpace(_availableUpdateInfo?.DownloadUrl);
    public bool CanOpenDownloadFolder => !string.IsNullOrWhiteSpace(DownloadedFilePath);
    public bool CanSkipCurrentUpdate => HasUpdateAvailable && !string.IsNullOrWhiteSpace(_availableUpdateInfo?.LatestVersion);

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

    public void ApplyUpdateCheckResult(AppUpdateCheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _dispatchToUi(() =>
        {
            LastCheckedDisplayText = FormatCheckedTimestamp(result.CheckedAtUtc);
            if (!result.Succeeded)
            {
                HasUpdateAvailable = false;
                _availableUpdateInfo = null;
                UpdateStatusMessage = result.ErrorMessage ?? "Không kiểm tra được cập nhật.";
                OnPropertyChanged(nameof(CanStartDownload));
                OnPropertyChanged(nameof(CanSkipCurrentUpdate));
                return;
            }

            var info = result.UpdateInfo;
            if (info is null)
            {
                HasUpdateAvailable = false;
                _availableUpdateInfo = null;
                UpdateStatusMessage = "Không nhận được thông tin phiên bản mới.";
                OnPropertyChanged(nameof(CanStartDownload));
                OnPropertyChanged(nameof(CanSkipCurrentUpdate));
                return;
            }

            CurrentAppVersion = info.CurrentVersion;
            LatestAppVersion = info.LatestVersion;
            UpdateReleaseUrl = info.ReleasePageUrl ?? string.Empty;
            UpdateReleaseNotes = info.ReleaseNotes ?? string.Empty;
            UpdatePublishedAtText = info.PublishedAtUtc.HasValue
                ? info.PublishedAtUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)
                : "—";
            UpdateAssetName = string.IsNullOrWhiteSpace(info.AssetName) ? "Chưa có gói phù hợp" : info.AssetName;
            UpdateAssetSizeText = info.AssetSizeBytes > 0
                ? StorageSizeFormatter.FormatBytes(info.AssetSizeBytes)
                : "—";

            if (info.IsUpdateAvailable && !result.IsSkipped)
            {
                var versionChanged = _availableUpdateInfo is null ||
                                     !AppVersionComparer.IsSameVersion(_availableUpdateInfo.LatestVersion, info.LatestVersion);
                _availableUpdateInfo = info;
                HasUpdateAvailable = true;
                UpdateStatusMessage = $"Đã có phiên bản mới v{info.LatestVersion} (hiện tại v{info.CurrentVersion}).";
                if (versionChanged)
                {
                    HasDownloadedUpdate = false;
                    DownloadedFilePath = string.Empty;
                    VerifiedSha256 = string.Empty;
                    DownloadProgressPercent = 0;
                    DownloadSpeedText = string.Empty;
                    DownloadStageText = string.Empty;
                    UpdateActionFeedback = string.Empty;
                    IsPendingRestartConfirm = false;
                    RestartWarningText = string.Empty;
                }
            }
            else if (info.IsUpdateAvailable && result.IsSkipped)
            {
                _availableUpdateInfo = info;
                HasUpdateAvailable = false;
                UpdateStatusMessage = $"Phiên bản v{info.LatestVersion} đã được bỏ qua trước đó.";
            }
            else
            {
                _availableUpdateInfo = null;
                HasUpdateAvailable = false;
                HasDownloadedUpdate = false;
                DownloadedFilePath = string.Empty;
                VerifiedSha256 = string.Empty;
                UpdateStatusMessage = $"Bạn đang dùng phiên bản mới nhất (v{info.CurrentVersion}).";
            }

            OnPropertyChanged(nameof(CanStartDownload));
            OnPropertyChanged(nameof(CanSkipCurrentUpdate));
        });
    }

    public void ClearSkippedUpdate(string version)
    {
        if (_availableUpdateInfo is null || !AppVersionComparer.IsSameVersion(_availableUpdateInfo.LatestVersion, version))
        {
            return;
        }

        _dispatchToUi(() =>
        {
            HasUpdateAvailable = false;
            IsPendingRestartConfirm = false;
            RestartWarningText = string.Empty;
            UpdateStatusMessage = $"Đã bỏ qua phiên bản v{AppVersionComparer.Normalize(version)}.";
            OnPropertyChanged(nameof(CanStartDownload));
            OnPropertyChanged(nameof(CanSkipCurrentUpdate));
        });
    }

    public async Task StartDownloadIfNeededAsync(AppUpdateInfo? info)
    {
        if (info is not null)
        {
            ApplyUpdateCheckResult(new AppUpdateCheckResult(
                Succeeded: true,
                UpdateInfo: info,
                IsSkipped: false,
                ErrorMessage: null,
                CheckedAtUtc: DateTimeOffset.UtcNow));
        }

        if (_availableUpdateInfo is null || IsDownloadingUpdate || HasDownloadedUpdate)
        {
            return;
        }

        await DownloadUpdateAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    public async Task CheckForUpdatesAsync()
    {
        if (_updateService is null || IsCheckingUpdates)
        {
            return;
        }

        _dispatchToUi(() =>
        {
            IsCheckingUpdates = true;
            UpdateActionFeedback = string.Empty;
            UpdateStatusMessage = "Đang kiểm tra bản phát hành mới trên GitHub...";
        });

        try
        {
            var result = await _updateService.CheckForUpdateAsync(ignoreSkippedVersion: true).ConfigureAwait(false);
            ApplyUpdateCheckResult(result);
            _onUpdateCheckCompleted?.Invoke(result);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => UpdateStatusMessage = $"Lỗi kiểm tra cập nhật: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsCheckingUpdates = false);
        }
    }

    [RelayCommand]
    public async Task DownloadUpdateAsync()
    {
        var info = _availableUpdateInfo;
        if (_updateService is null || info is null || IsDownloadingUpdate)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(info.DownloadUrl))
        {
            _dispatchToUi(() => UpdateActionFeedback = "Bản phát hành không có gói cài đặt phù hợp với hệ điều hành hiện tại.");
            return;
        }

        var cts = new CancellationTokenSource();
        _downloadCts = cts;

        _dispatchToUi(() =>
        {
            IsDownloadingUpdate = true;
            HasDownloadedUpdate = false;
            DownloadedFilePath = string.Empty;
            VerifiedSha256 = string.Empty;
            DownloadProgressPercent = 0;
            DownloadSpeedText = string.Empty;
            DownloadStageText = "Đang kết nối máy chủ tải xuống...";
            UpdateActionFeedback = string.Empty;
            IsPendingRestartConfirm = false;
            RestartWarningText = string.Empty;
        });

        try
        {
            var progress = new InlineProgress<AppUpdateDownloadProgress>(p =>
            {
                _dispatchToUi(() =>
                {
                    DownloadProgressPercent = Math.Clamp(p.Percentage, 0d, 100d);
                    DownloadSpeedText = p.Stage == AppUpdateDownloadStage.Downloading && p.BytesPerSecond > 0
                        ? FormatSpeed(p.BytesPerSecond)
                        : string.Empty;
                    DownloadStageText = p.Stage switch
                    {
                        AppUpdateDownloadStage.Downloading => $"Đang tải bản cập nhật ({StorageSizeFormatter.FormatBytes(p.BytesDownloaded)} / {StorageSizeFormatter.FormatBytes(p.TotalBytes)})...",
                        AppUpdateDownloadStage.VerifyingChecksum => "Đang xác minh toàn vẹn SHA-256...",
                        AppUpdateDownloadStage.Ready => "Đã tải và xác minh SHA-256 thành công.",
                        AppUpdateDownloadStage.Cancelled => "Đã hủy tải bản cập nhật.",
                        AppUpdateDownloadStage.Failed => "Tải hoặc xác minh bản cập nhật thất bại.",
                        _ => string.Empty,
                    };
                });
            });

            var result = await _updateService.DownloadUpdateAsync(info, progress, cts.Token).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                if (result.WasCancelled)
                {
                    HasDownloadedUpdate = false;
                    DownloadSpeedText = string.Empty;
                    DownloadStageText = "Đã hủy tải bản cập nhật.";
                    UpdateActionFeedback = "Đã hủy tải bản cập nhật và dọn sạch tệp tạm.";
                    return;
                }

                if (!result.Succeeded || string.IsNullOrWhiteSpace(result.DownloadedFilePath))
                {
                    HasDownloadedUpdate = false;
                    DownloadSpeedText = string.Empty;
                    DownloadStageText = "Tải bản cập nhật thất bại.";
                    UpdateActionFeedback = result.ErrorMessage ?? "Không thể tải gói cập nhật.";
                    return;
                }

                DownloadedFilePath = result.DownloadedFilePath;
                VerifiedSha256 = result.VerifiedSha256 ?? string.Empty;
                HasDownloadedUpdate = true;
                DownloadProgressPercent = 100d;
                DownloadSpeedText = string.Empty;
                DownloadStageText = "Sẵn sàng cài đặt & khởi động lại.";
                var hashSummary = string.IsNullOrWhiteSpace(VerifiedSha256)
                    ? string.Empty
                    : $" (SHA-256: {VerifiedSha256[..Math.Min(12, VerifiedSha256.Length)]}…)";
                UpdateActionFeedback = $"Đã tải xong '{Path.GetFileName(DownloadedFilePath)}'{hashSummary}.";
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                HasDownloadedUpdate = false;
                DownloadSpeedText = string.Empty;
                UpdateActionFeedback = $"Lỗi tải bản cập nhật: {ex.Message}";
            });
        }
        finally
        {
            if (ReferenceEquals(_downloadCts, cts))
            {
                _downloadCts = null;
            }

            cts.Dispose();
            _dispatchToUi(() => IsDownloadingUpdate = false);
        }
    }

    [RelayCommand]
    public void CancelDownloadUpdate()
    {
        try
        {
            _downloadCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    [RelayCommand]
    public async Task ApplyUpdateAndRestartAsync()
    {
        var info = _availableUpdateInfo;
        if (_updateService is null || info is null || string.IsNullOrWhiteSpace(DownloadedFilePath))
        {
            return;
        }

        var (runningProfiles, runningPhones) = _runningWorkloadCountProvider?.Invoke() ?? (0, 0);
        if ((runningProfiles > 0 || runningPhones > 0) && !IsPendingRestartConfirm)
        {
            var parts = new List<string>(2);
            if (runningProfiles > 0) parts.Add($"{runningProfiles} hồ sơ trình duyệt");
            if (runningPhones > 0) parts.Add($"{runningPhones} Cloud Phone");
            var workloadText = string.Join(" và ", parts);

            _dispatchToUi(() =>
            {
                RestartWarningText = $"Hiện đang có {workloadText} đang chạy. Khi cài đặt & khởi động lại, toàn bộ phiên này sẽ được dừng sạch để bảo vệ dữ liệu. Bấm 'Xác nhận dừng & Cập nhật' để tiếp tục.";
                IsPendingRestartConfirm = true;
            });
            return;
        }

        _dispatchToUi(() =>
        {
            IsPendingRestartConfirm = false;
            RestartWarningText = string.Empty;
            UpdateActionFeedback = "Đang chuẩn bị áp dụng bản cập nhật...";
        });

        try
        {
            var applyResult = await _updateService.PrepareAndLaunchUpdateAsync(info, DownloadedFilePath).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                UpdateActionFeedback = applyResult.Succeeded
                    ? applyResult.ActionSummary
                    : (applyResult.ErrorMessage ?? "Không thể áp dụng bản cập nhật.");
            });

            if (applyResult.Succeeded && applyResult.RequiresAppShutdown)
            {
                _requestAppShutdownAction?.Invoke();
            }
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => UpdateActionFeedback = $"Lỗi áp dụng cập nhật: {ex.Message}");
        }
    }

    [RelayCommand]
    public void CancelRestartConfirm()
    {
        IsPendingRestartConfirm = false;
        RestartWarningText = string.Empty;
    }

    [RelayCommand]
    public void OpenUpdateDownloadFolder()
    {
        if (string.IsNullOrWhiteSpace(DownloadedFilePath))
        {
            return;
        }

        var folder = Path.GetDirectoryName(DownloadedFilePath);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            _openFolderAction?.Invoke(folder);
        }
    }

    [RelayCommand]
    public async Task SkipUpdateVersionAsync()
    {
        var version = _availableUpdateInfo?.LatestVersion;
        if (_updateService is null || string.IsNullOrWhiteSpace(version))
        {
            return;
        }

        try
        {
            await _updateService.SkipVersionAsync(version).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => UpdateActionFeedback = $"Không thể lưu phiên bản bỏ qua: {ex.Message}");
            return;
        }

        var skippedResult = new AppUpdateCheckResult(
            Succeeded: true,
            UpdateInfo: _availableUpdateInfo,
            IsSkipped: true,
            ErrorMessage: null,
            CheckedAtUtc: DateTimeOffset.UtcNow);
        ClearSkippedUpdate(version);
        _onUpdateCheckCompleted?.Invoke(skippedResult);
    }

    [RelayCommand]
    public void OpenUpdateDownload()
    {
        if (!string.IsNullOrWhiteSpace(UpdateReleaseUrl))
        {
            _openUrlAction?.Invoke(UpdateReleaseUrl);
        }
    }

    private static string FormatCheckedTimestamp(DateTimeOffset checkedAtUtc) =>
        checkedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);

    private static string FormatSpeed(double bytesPerSecond)
    {
        const double Mb = 1024d * 1024d;
        const double Kb = 1024d;
        if (bytesPerSecond >= Mb) return $"{bytesPerSecond / Mb:0.00} MB/s";
        if (bytesPerSecond >= Kb) return $"{bytesPerSecond / Kb:0.0} KB/s";
        return $"{bytesPerSecond:0} B/s";
    }

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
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
            UpdateFeedUrl = string.IsNullOrWhiteSpace(updateFeedUrlRaw) ? UpdateSettings.DefaultFeedUrl : updateFeedUrlRaw.Trim();
            if (!string.IsNullOrWhiteSpace(lastCheckedRaw) &&
                DateTimeOffset.TryParse(lastCheckedRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedLastChecked))
            {
                LastCheckedDisplayText = FormatCheckedTimestamp(parsedLastChecked.ToUniversalTime());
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
