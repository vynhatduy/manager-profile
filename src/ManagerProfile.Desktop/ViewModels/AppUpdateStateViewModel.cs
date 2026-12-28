using System.Globalization;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Versioning;
using ManagerProfile.Desktop.Services;

namespace ManagerProfile.Desktop.ViewModels;

/// <summary>
/// Single source of truth for application update check, download, SHA-256 verification,
/// bottom progress bar state, and safe restart/apply orchestration shared by
/// <see cref="MainWindowViewModel"/> and <see cref="SettingsViewModel"/>.
/// </summary>
public sealed partial class AppUpdateStateViewModel : ViewModelBase
{
    private const double BytesPerMegabyte = 1024d * 1024d;

    private readonly IAppUpdateService? _updateService;
    private readonly Action<Action> _dispatchToUi;
    private readonly Action<string>? _openUrlAction;
    private readonly Action<string>? _openFolderAction;
    private readonly Action? _requestAppShutdownAction;
    private readonly Func<(int RunningProfiles, int RunningPhones)>? _runningWorkloadCountProvider;

    private AppUpdateInfo? _availableUpdateInfo;
    private CancellationTokenSource? _downloadCts;
    private string _dismissedBannerVersion = string.Empty;
    private int _downloadActive;
    private int _restartActive;

    public AppUpdateStateViewModel(
        IAppUpdateService? updateService = null,
        Action<Action>? dispatchToUi = null,
        Action<string>? openUrlAction = null,
        Action<string>? openFolderAction = null,
        Action? requestAppShutdownAction = null,
        Func<(int RunningProfiles, int RunningPhones)>? runningWorkloadCountProvider = null)
    {
        _updateService = updateService;
        _dispatchToUi = dispatchToUi ?? (action => action());
        _openUrlAction = openUrlAction;
        _openFolderAction = openFolderAction;
        _requestAppShutdownAction = requestAppShutdownAction;
        _runningWorkloadCountProvider = runningWorkloadCountProvider;

        var version = updateService?.GetCurrentVersion()
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)
            ?? "1.0.0";
        var normalized = AppVersionComparer.Normalize(version);
        _currentAppVersion = string.IsNullOrWhiteSpace(normalized) ? "1.0.0" : normalized;
    }

    public bool HasUpdateService => _updateService is not null;
    public event EventHandler<AppUpdateCheckResult>? CheckCompleted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BannerMessage))]
    [NotifyPropertyChangedFor(nameof(CurrentVersionBadge))]
    private string _currentAppVersion = "1.0.0";

    public string CurrentVersionBadge => $"v{CurrentAppVersion}";

    [ObservableProperty]
    private bool _autoApplyAfterDownload = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarBadgeText))]
    [NotifyPropertyChangedFor(nameof(BannerMessage))]
    [NotifyPropertyChangedFor(nameof(BottomBarMessage))]
    private string _latestAppVersion = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarBadgeText))]
    [NotifyPropertyChangedFor(nameof(BannerMessage))]
    private string _availableUpdateVersion = string.Empty;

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
    [NotifyPropertyChangedFor(nameof(HasActionFeedback))]
    [NotifyPropertyChangedFor(nameof(BottomBarMessage))]
    private string _actionFeedback = string.Empty;

    [ObservableProperty]
    private bool _isBannerVisible;

    [ObservableProperty]
    private bool _isBottomBarVisible;

    [ObservableProperty]
    private bool _isCheckingUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDownloading))]
    [NotifyPropertyChangedFor(nameof(IsVerifyingChecksum))]
    [NotifyPropertyChangedFor(nameof(IsDownloadInProgress))]
    [NotifyPropertyChangedFor(nameof(CanCancelDownload))]
    [NotifyPropertyChangedFor(nameof(CanStartDownload))]
    [NotifyPropertyChangedFor(nameof(IsReadyToRestart))]
    [NotifyPropertyChangedFor(nameof(CanAutoApply))]
    [NotifyPropertyChangedFor(nameof(SidebarBadgeText))]
    [NotifyPropertyChangedFor(nameof(ShowReadySection))]
    [NotifyPropertyChangedFor(nameof(IsFailedOrCancelled))]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    [NotifyPropertyChangedFor(nameof(ShowBottomProgressBar))]
    [NotifyPropertyChangedFor(nameof(ShowDownloadMetrics))]
    [NotifyPropertyChangedFor(nameof(DownloadPercentLabel))]
    [NotifyPropertyChangedFor(nameof(DownloadMetricsText))]
    [NotifyPropertyChangedFor(nameof(DownloadStageText))]
    [NotifyPropertyChangedFor(nameof(BottomBarMessage))]
    [NotifyPropertyChangedFor(nameof(BottomBarIconPath))]
    [NotifyPropertyChangedFor(nameof(IsBottomSuccess))]
    [NotifyPropertyChangedFor(nameof(IsBottomError))]
    [NotifyPropertyChangedFor(nameof(IsBottomInfo))]
    [NotifyPropertyChangedFor(nameof(CanClickRestart))]
    [NotifyPropertyChangedFor(nameof(HasDownloadProgress))]
    private AppUpdateDownloadStage? _currentStage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadMetricsText))]
    private long _bytesDownloaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    [NotifyPropertyChangedFor(nameof(DownloadMetricsText))]
    [NotifyPropertyChangedFor(nameof(DownloadPercentLabel))]
    private long _totalBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownloadProgress))]
    [NotifyPropertyChangedFor(nameof(DownloadPercentLabel))]
    [NotifyPropertyChangedFor(nameof(DownloadMetricsText))]
    private double _downloadProgressPercent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadSpeedText))]
    [NotifyPropertyChangedFor(nameof(DownloadMetricsText))]
    private double _bytesPerSecond;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownloadProgress))]
    [NotifyPropertyChangedFor(nameof(IsReadyToRestart))]
    [NotifyPropertyChangedFor(nameof(CanAutoApply))]
    [NotifyPropertyChangedFor(nameof(SidebarBadgeText))]
    [NotifyPropertyChangedFor(nameof(ShowReadySection))]
    [NotifyPropertyChangedFor(nameof(CanClickRestart))]
    [NotifyPropertyChangedFor(nameof(CanStartDownload))]
    private bool _hasDownloadedUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenDownloadFolder))]
    private string _downloadedFilePath = string.Empty;

    [ObservableProperty]
    private string _verifiedSha256 = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReadyToRestart))]
    [NotifyPropertyChangedFor(nameof(CanAutoApply))]
    [NotifyPropertyChangedFor(nameof(SidebarBadgeText))]
    [NotifyPropertyChangedFor(nameof(CanClickRestart))]
    [NotifyPropertyChangedFor(nameof(BottomBarMessage))]
    private bool _requiresManualInstall;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RestartButtonText))]
    [NotifyPropertyChangedFor(nameof(CanClickRestart))]
    private bool _isRestarting;

    [ObservableProperty]
    private bool _isPendingRestartConfirm;

    [ObservableProperty]
    private string _restartWarningText = string.Empty;

    public bool HasUpdateReleaseUrl => !string.IsNullOrWhiteSpace(UpdateReleaseUrl);
    public bool HasUpdateReleaseNotes => !string.IsNullOrWhiteSpace(UpdateReleaseNotes);
    public bool HasActionFeedback => !string.IsNullOrWhiteSpace(ActionFeedback);
    public bool CanOpenDownloadFolder => !string.IsNullOrWhiteSpace(DownloadedFilePath);
    public bool CanSkipCurrentUpdate => HasUpdateAvailable && !string.IsNullOrWhiteSpace(_availableUpdateInfo?.LatestVersion);

    public bool IsDownloading => CurrentStage == AppUpdateDownloadStage.Downloading;
    public bool IsVerifyingChecksum => CurrentStage == AppUpdateDownloadStage.VerifyingChecksum;
    public bool IsDownloadInProgress => IsDownloading || IsVerifyingChecksum;
    public bool CanCancelDownload => IsDownloading && !IsVerifyingChecksum;
    public bool IsReadyToRestart => CurrentStage == AppUpdateDownloadStage.Ready && HasDownloadedUpdate && !RequiresManualInstall;
    public bool CanAutoApply => IsReadyToRestart;
    public bool ShowReadySection => CurrentStage == AppUpdateDownloadStage.Ready && HasDownloadedUpdate;
    public bool IsFailedOrCancelled => CurrentStage is AppUpdateDownloadStage.Failed or AppUpdateDownloadStage.Cancelled;
    public bool IsProgressIndeterminate => IsVerifyingChecksum || (IsDownloading && TotalBytes <= 0);
    public bool ShowBottomProgressBar => IsDownloading || IsVerifyingChecksum || IsReadyToRestart;
    public bool ShowDownloadMetrics => IsDownloading || IsVerifyingChecksum || IsReadyToRestart;
    public bool HasDownloadProgress => IsDownloadInProgress || HasDownloadedUpdate || DownloadProgressPercent > 0;
    public bool CanStartDownload => HasUpdateAvailable && !IsDownloadInProgress && !HasDownloadedUpdate && !string.IsNullOrWhiteSpace(_availableUpdateInfo?.DownloadUrl);
    public bool CanClickRestart => IsReadyToRestart && !IsRestarting;

    public bool IsBottomSuccess => CurrentStage == AppUpdateDownloadStage.Ready && !RequiresManualInstall;
    public bool IsBottomError => CurrentStage == AppUpdateDownloadStage.Failed;
    public bool IsBottomInfo => !IsBottomSuccess && !IsBottomError;

    public string RestartButtonText => IsRestarting ? "Đang khởi động lại..." : "Khởi động lại & Cập nhật";

    public string SidebarBadgeText
    {
        get
        {
            var version = string.IsNullOrWhiteSpace(AvailableUpdateVersion) ? LatestAppVersion : AvailableUpdateVersion;
            if (IsReadyToRestart && !string.IsNullOrWhiteSpace(version) && version != "—")
            {
                return $"Khởi động lại v{version}";
            }

            return string.IsNullOrWhiteSpace(AvailableUpdateVersion)
                ? "Có bản cập nhật mới"
                : $"Có bản mới v{AvailableUpdateVersion}";
        }
    }

    public string BannerMessage => string.IsNullOrWhiteSpace(AvailableUpdateVersion)
        ? "Đã có phiên bản mới ManagerProfile"
        : $"Đã có phiên bản mới ManagerProfile v{AvailableUpdateVersion} (hiện tại v{CurrentAppVersion})";

    public string DownloadPercentLabel =>
        IsProgressIndeterminate ? "..." : $"{DownloadProgressPercent:0.#}%";

    public string DownloadSpeedText =>
        IsDownloading && BytesPerSecond > 0 ? FormatSpeed(BytesPerSecond) : string.Empty;

    public string DownloadMetricsText
    {
        get
        {
            if (IsReadyToRestart)
            {
                return "100%";
            }

            if (IsVerifyingChecksum)
            {
                return "SHA-256...";
            }

            if (!IsDownloading)
            {
                return string.Empty;
            }

            var downloadedMb = FormatMegabytes(BytesDownloaded);
            var speedPart = BytesPerSecond > 0 ? $" • {FormatSpeed(BytesPerSecond)}" : string.Empty;
            if (TotalBytes > 0)
            {
                var totalMb = FormatMegabytes(TotalBytes);
                return $"{DownloadProgressPercent:0.#}% • {downloadedMb} / {totalMb} MB{speedPart}";
            }

            return $"{downloadedMb} MB{speedPart}";
        }
    }

    public string DownloadStageText => CurrentStage switch
    {
        AppUpdateDownloadStage.Downloading when TotalBytes > 0 =>
            $"Đang tải bản cập nhật ({FormatMegabytes(BytesDownloaded)} / {FormatMegabytes(TotalBytes)} MB)...",
        AppUpdateDownloadStage.Downloading =>
            $"Đang tải bản cập nhật ({FormatMegabytes(BytesDownloaded)} MB)...",
        AppUpdateDownloadStage.VerifyingChecksum =>
            "Đang xác minh toàn vẹn SHA-256...",
        AppUpdateDownloadStage.Ready when RequiresManualInstall =>
            "Đã sẵn sàng gói cập nhật (thay thế thủ công).",
        AppUpdateDownloadStage.Ready =>
            "Đã tải và xác minh SHA-256 — sẵn sàng khởi động lại.",
        AppUpdateDownloadStage.Cancelled =>
            "Đã hủy tải bản cập nhật.",
        AppUpdateDownloadStage.Failed =>
            "Tải hoặc xác minh bản cập nhật thất bại.",
        _ => string.Empty,
    };

    public string BottomBarMessage
    {
        get
        {
            var version = string.IsNullOrWhiteSpace(AvailableUpdateVersion) ? LatestAppVersion : AvailableUpdateVersion;
            return CurrentStage switch
            {
                AppUpdateDownloadStage.Downloading => $"Đang tải bản cập nhật v{version}...",
                AppUpdateDownloadStage.VerifyingChecksum => $"Đang xác minh toàn vẹn SHA-256 cho v{version}...",
                AppUpdateDownloadStage.Ready when RequiresManualInstall =>
                    !string.IsNullOrWhiteSpace(ActionFeedback)
                        ? ActionFeedback
                        : $"Đã giải nén bản cập nhật v{version}. Hãy mở thư mục tải về để thay thế thủ công.",
                AppUpdateDownloadStage.Ready =>
                    $"Đã tải xong ManagerProfile v{version} — sẵn sàng khởi động lại để cập nhật",
                AppUpdateDownloadStage.Cancelled =>
                    !string.IsNullOrWhiteSpace(ActionFeedback)
                        ? ActionFeedback
                        : "Đã hủy tải bản cập nhật và dọn sạch tệp tạm.",
                AppUpdateDownloadStage.Failed =>
                    !string.IsNullOrWhiteSpace(ActionFeedback)
                        ? ActionFeedback
                        : "Tải hoặc xác minh bản cập nhật thất bại.",
                _ => string.Empty,
            };
        }
    }

    public string BottomBarIconPath => CurrentStage switch
    {
        AppUpdateDownloadStage.Ready => AppIconCatalog.CheckCircle,
        AppUpdateDownloadStage.Failed or AppUpdateDownloadStage.Cancelled => AppIconCatalog.Warning,
        _ => AppIconCatalog.Download,
    };

    public void ApplyLastCheckedTimestamp(DateTimeOffset checkedAtUtc) =>
        _dispatchToUi(() => LastCheckedDisplayText = FormatCheckedTimestamp(checkedAtUtc));

    public void ApplyCheckResult(AppUpdateCheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _dispatchToUi(() =>
        {
            LastCheckedDisplayText = FormatCheckedTimestamp(result.CheckedAtUtc);
            if (!result.Succeeded)
            {
                if (!IsDownloadInProgress && !HasDownloadedUpdate)
                {
                    HasUpdateAvailable = false;
                    AvailableUpdateVersion = string.Empty;
                    IsBannerVisible = false;
                    _availableUpdateInfo = null;
                }

                UpdateStatusMessage = result.ErrorMessage ?? "Không kiểm tra được cập nhật.";
                OnPropertyChanged(nameof(CanStartDownload));
                OnPropertyChanged(nameof(CanSkipCurrentUpdate));
                return;
            }

            var info = result.UpdateInfo;
            if (info is null)
            {
                if (!IsDownloadInProgress && !HasDownloadedUpdate)
                {
                    HasUpdateAvailable = false;
                    AvailableUpdateVersion = string.Empty;
                    IsBannerVisible = false;
                    _availableUpdateInfo = null;
                }

                UpdateStatusMessage = "Không nhận được thông tin phiên bản mới.";
                OnPropertyChanged(nameof(CanStartDownload));
                OnPropertyChanged(nameof(CanSkipCurrentUpdate));
                return;
            }

            var normalizedCurrent = AppVersionComparer.Normalize(info.CurrentVersion);
            if (!string.IsNullOrWhiteSpace(normalizedCurrent))
            {
                CurrentAppVersion = normalizedCurrent;
            }

            var normalizedLatest = AppVersionComparer.Normalize(info.LatestVersion);
            var displayLatest = string.IsNullOrWhiteSpace(normalizedLatest)
                ? info.LatestVersion.TrimStart('v', 'V')
                : normalizedLatest;
            LatestAppVersion = displayLatest;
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
                AvailableUpdateVersion = displayLatest;
                HasUpdateAvailable = true;
                UpdateStatusMessage = $"Đã có phiên bản mới v{displayLatest} (hiện tại v{CurrentAppVersion}).";

                if (versionChanged && !IsDownloadInProgress)
                {
                    CurrentStage = null;
                    HasDownloadedUpdate = false;
                    DownloadedFilePath = string.Empty;
                    VerifiedSha256 = string.Empty;
                    BytesDownloaded = 0;
                    TotalBytes = Math.Max(0, info.AssetSizeBytes);
                    DownloadProgressPercent = 0;
                    BytesPerSecond = 0;
                    RequiresManualInstall = false;
                    ActionFeedback = string.Empty;
                    IsPendingRestartConfirm = false;
                    RestartWarningText = string.Empty;
                    IsRestarting = false;
                    Volatile.Write(ref _restartActive, 0);
                }

                // Do not re-open the top banner once download/ready bar is active or the version was dismissed.
                var hideTopBanner = IsDownloadInProgress ||
                                    HasDownloadedUpdate ||
                                    AppVersionComparer.IsSameVersion(_dismissedBannerVersion, displayLatest);
                IsBannerVisible = !hideTopBanner;
            }
            else if (info.IsUpdateAvailable && result.IsSkipped)
            {
                _availableUpdateInfo = info;
                AvailableUpdateVersion = string.Empty;
                HasUpdateAvailable = false;
                IsBannerVisible = false;
                UpdateStatusMessage = $"Phiên bản v{displayLatest} đã được bỏ qua trước đó.";
            }
            else
            {
                _availableUpdateInfo = null;
                AvailableUpdateVersion = string.Empty;
                HasUpdateAvailable = false;
                IsBannerVisible = false;
                if (!IsDownloadInProgress)
                {
                    CurrentStage = null;
                    HasDownloadedUpdate = false;
                    DownloadedFilePath = string.Empty;
                    VerifiedSha256 = string.Empty;
                    RequiresManualInstall = false;
                    IsBottomBarVisible = false;
                }

                UpdateStatusMessage = $"Bạn đang dùng phiên bản mới nhất (v{CurrentAppVersion}).";
            }

            OnPropertyChanged(nameof(CanStartDownload));
            OnPropertyChanged(nameof(CanSkipCurrentUpdate));
        });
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
            ActionFeedback = string.Empty;
            UpdateStatusMessage = "Đang kiểm tra bản phát hành mới trên GitHub...";
        });

        try
        {
            var result = await _updateService.CheckForUpdateAsync(ignoreSkippedVersion: true).ConfigureAwait(false);
            ApplyCheckResult(result);
            CheckCompleted?.Invoke(this, result);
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
    public Task StartDownloadFromBannerAsync()
    {
        if (_availableUpdateInfo is null)
        {
            return Task.CompletedTask;
        }

        _dispatchToUi(() =>
        {
            _dismissedBannerVersion = AvailableUpdateVersion;
            IsBannerVisible = false;
            IsBottomBarVisible = true;
        });

        return DownloadUpdateAsync();
    }

    [RelayCommand]
    public Task RetryDownloadAsync() => DownloadUpdateAsync();

    [RelayCommand]
    public async Task DownloadUpdateAsync()
    {
        var info = _availableUpdateInfo;
        if (_updateService is null || info is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(info.DownloadUrl))
        {
            _dispatchToUi(() =>
            {
                CurrentStage = AppUpdateDownloadStage.Failed;
                ActionFeedback = "Bản phát hành không có gói cài đặt phù hợp với hệ điều hành hiện tại.";
                IsBottomBarVisible = true;
            });
            return;
        }

        // Atomic single-flight guard: prevents duplicate downloads from Banner + SettingsView.
        if (Interlocked.CompareExchange(ref _downloadActive, 1, 0) != 0)
        {
            _dispatchToUi(() => IsBottomBarVisible = true);
            return;
        }

        if (HasDownloadedUpdate && !string.IsNullOrWhiteSpace(DownloadedFilePath))
        {
            Volatile.Write(ref _downloadActive, 0);
            _dispatchToUi(() =>
            {
                CurrentStage = AppUpdateDownloadStage.Ready;
                IsBannerVisible = false;
                IsBottomBarVisible = true;
            });
            return;
        }

        var cts = new CancellationTokenSource();
        _downloadCts = cts;
        var autoApplyAfterComplete = false;

        _dispatchToUi(() =>
        {
            _dismissedBannerVersion = AvailableUpdateVersion;
            IsBannerVisible = false;
            IsBottomBarVisible = true;
            CurrentStage = AppUpdateDownloadStage.Downloading;
            HasDownloadedUpdate = false;
            DownloadedFilePath = string.Empty;
            VerifiedSha256 = string.Empty;
            RequiresManualInstall = false;
            BytesDownloaded = 0;
            TotalBytes = Math.Max(0, info.AssetSizeBytes);
            DownloadProgressPercent = 0;
            BytesPerSecond = 0;
            ActionFeedback = string.Empty;
            IsPendingRestartConfirm = false;
            RestartWarningText = string.Empty;
        });

        try
        {
            var progress = new InlineProgress<AppUpdateDownloadProgress>(p =>
            {
                _dispatchToUi(() =>
                {
                    CurrentStage = p.Stage;
                    BytesDownloaded = Math.Max(0, p.BytesDownloaded);
                    TotalBytes = Math.Max(0, p.TotalBytes);
                    DownloadProgressPercent = p.Stage == AppUpdateDownloadStage.Ready
                        ? 100d
                        : Math.Clamp(p.Percentage, 0d, 100d);
                    BytesPerSecond = p.Stage == AppUpdateDownloadStage.Downloading
                        ? Math.Max(0d, p.BytesPerSecond)
                        : 0d;
                });
            });

            var result = await _updateService.DownloadUpdateAsync(info, progress, cts.Token).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                if (result.WasCancelled)
                {
                    CurrentStage = AppUpdateDownloadStage.Cancelled;
                    HasDownloadedUpdate = false;
                    BytesPerSecond = 0;
                    ActionFeedback = "Đã hủy tải bản cập nhật và dọn sạch tệp tạm.";
                    IsBottomBarVisible = true;
                    return;
                }

                if (!result.Succeeded || string.IsNullOrWhiteSpace(result.DownloadedFilePath))
                {
                    CurrentStage = AppUpdateDownloadStage.Failed;
                    HasDownloadedUpdate = false;
                    BytesPerSecond = 0;
                    ActionFeedback = result.ErrorMessage ?? "Không thể tải gói cập nhật.";
                    IsBottomBarVisible = true;
                    return;
                }

                DownloadedFilePath = result.DownloadedFilePath;
                VerifiedSha256 = result.VerifiedSha256 ?? string.Empty;
                HasDownloadedUpdate = true;
                DownloadProgressPercent = 100d;
                BytesPerSecond = 0;
                RequiresManualInstall = false;
                CurrentStage = AppUpdateDownloadStage.Ready;
                IsBottomBarVisible = true;
                var hashSummary = string.IsNullOrWhiteSpace(VerifiedSha256)
                    ? string.Empty
                    : $" (SHA-256: {VerifiedSha256[..Math.Min(12, VerifiedSha256.Length)]}…)";
                ActionFeedback = $"Đã tải xong '{Path.GetFileName(DownloadedFilePath)}'{hashSummary}.";
            });

            autoApplyAfterComplete = result.Succeeded && !result.WasCancelled && AutoApplyAfterDownload;
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                CurrentStage = AppUpdateDownloadStage.Failed;
                HasDownloadedUpdate = false;
                BytesPerSecond = 0;
                ActionFeedback = $"Lỗi tải bản cập nhật: {ex.Message}";
                IsBottomBarVisible = true;
            });
        }
        finally
        {
            if (ReferenceEquals(_downloadCts, cts))
            {
                _downloadCts = null;
            }

            cts.Dispose();
            Volatile.Write(ref _downloadActive, 0);
        }

        if (autoApplyAfterComplete)
        {
            await ApplyUpdateAndRestartAsync().ConfigureAwait(false);
        }
    }

    [RelayCommand]
    public void CancelDownloadUpdate()
    {
        if (!CanCancelDownload)
        {
            return;
        }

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

        if (Volatile.Read(ref _restartActive) != 0)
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
                RestartWarningText = $"Hiện đang có {workloadText} đang chạy. Khi khởi động lại để cập nhật, toàn bộ phiên này sẽ được dừng sạch. Bấm 'Xác nhận dừng & Cập nhật' để tiếp tục.";
                IsPendingRestartConfirm = true;
                IsBottomBarVisible = true;
            });
            return;
        }

        if (Interlocked.CompareExchange(ref _restartActive, 1, 0) != 0)
        {
            return;
        }

        _dispatchToUi(() =>
        {
            IsPendingRestartConfirm = false;
            RestartWarningText = string.Empty;
            IsRestarting = true;
            ActionFeedback = "Đang chuẩn bị áp dụng bản cập nhật...";
        });

        try
        {
            var applyResult = await _updateService.PrepareAndLaunchUpdateAsync(info, DownloadedFilePath).ConfigureAwait(false);
            if (applyResult.Succeeded && applyResult.RequiresAppShutdown)
            {
                _dispatchToUi(() => ActionFeedback = applyResult.ActionSummary);
                _requestAppShutdownAction?.Invoke();
                return;
            }

            Volatile.Write(ref _restartActive, 0);
            _dispatchToUi(() =>
            {
                IsRestarting = false;
                if (applyResult.Succeeded)
                {
                    RequiresManualInstall = true;
                    ActionFeedback = applyResult.ActionSummary;
                    IsBottomBarVisible = true;
                }
                else
                {
                    ActionFeedback = applyResult.ErrorMessage ?? "Không thể áp dụng bản cập nhật.";
                    IsBottomBarVisible = true;
                }
            });
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _restartActive, 0);
            _dispatchToUi(() =>
            {
                IsRestarting = false;
                ActionFeedback = $"Lỗi áp dụng cập nhật: {ex.Message}";
                IsBottomBarVisible = true;
            });
        }
    }

    [RelayCommand]
    public void CancelRestartConfirm()
    {
        IsPendingRestartConfirm = false;
        RestartWarningText = string.Empty;
    }

    [RelayCommand]
    public void DeferBottomBar()
    {
        IsPendingRestartConfirm = false;
        RestartWarningText = string.Empty;
        IsBottomBarVisible = false;
    }

    [RelayCommand]
    public void DismissBottomBar()
    {
        IsPendingRestartConfirm = false;
        RestartWarningText = string.Empty;
        IsBottomBarVisible = false;
    }

    [RelayCommand]
    public void DismissBanner()
    {
        _dismissedBannerVersion = AvailableUpdateVersion;
        IsBannerVisible = false;
    }

    [RelayCommand]
    public async Task SkipCurrentVersionAsync()
    {
        var version = !string.IsNullOrWhiteSpace(AvailableUpdateVersion)
            ? AvailableUpdateVersion
            : _availableUpdateInfo?.LatestVersion;
        if (string.IsNullOrWhiteSpace(version))
        {
            return;
        }

        if (_updateService is not null)
        {
            try
            {
                await _updateService.SkipVersionAsync(version).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _dispatchToUi(() => ActionFeedback = $"Không thể lưu phiên bản bỏ qua: {ex.Message}");
                return;
            }
        }

        _dispatchToUi(() =>
        {
            HasUpdateAvailable = false;
            AvailableUpdateVersion = string.Empty;
            IsBannerVisible = false;
            IsPendingRestartConfirm = false;
            RestartWarningText = string.Empty;
            if (!IsDownloadInProgress)
            {
                IsBottomBarVisible = false;
            }

            UpdateStatusMessage = $"Đã bỏ qua phiên bản v{AppVersionComparer.Normalize(version)}.";
            OnPropertyChanged(nameof(CanStartDownload));
            OnPropertyChanged(nameof(CanSkipCurrentUpdate));
        });
    }

    [RelayCommand]
    public void OpenDownloadFolder()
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
    public void OpenReleasePage()
    {
        if (!string.IsNullOrWhiteSpace(UpdateReleaseUrl))
        {
            _openUrlAction?.Invoke(UpdateReleaseUrl);
        }
    }

    private static string FormatCheckedTimestamp(DateTimeOffset checkedAtUtc) =>
        checkedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);

    private static string FormatMegabytes(long bytes)
    {
        var mb = Math.Max(0, bytes) / BytesPerMegabyte;
        return mb < 1d ? mb.ToString("0.00", CultureInfo.InvariantCulture) : mb.ToString("0.0", CultureInfo.InvariantCulture);
    }

    private static string FormatSpeed(double bytesPerSecond)
    {
        var mbPerSec = bytesPerSecond / BytesPerMegabyte;
        if (mbPerSec >= 0.1d)
        {
            return $"{mbPerSec.ToString("0.00", CultureInfo.InvariantCulture)} MB/s";
        }

        return $"{(bytesPerSecond / 1024d).ToString("0.0", CultureInfo.InvariantCulture)} KB/s";
    }

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
