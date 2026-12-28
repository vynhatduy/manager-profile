using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class DependencyDownloadViewModel : ViewModelBase
{
    private CancellationTokenSource? _activeCts;
    private Action? _openInstallerFolderAction;
    private Action? _retryInstallerAction;
    private Action? _openSettingsAction;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    [NotifyPropertyChangedFor(nameof(DescriptionText))]
    private string _engineDisplayName = string.Empty;

    [ObservableProperty]
    private string _stepText = "Đang kiểm tra trình duyệt...";

    [ObservableProperty]
    private string _bytesSummary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentDisplay))]
    private double _progressPercent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentDisplay))]
    private bool _isIndeterminate = true;

    [ObservableProperty]
    private bool _canCancel = true;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    [NotifyPropertyChangedFor(nameof(DescriptionText))]
    private bool _isStepChecking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    [NotifyPropertyChangedFor(nameof(DescriptionText))]
    private bool _isStepDownloading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    [NotifyPropertyChangedFor(nameof(DescriptionText))]
    private bool _isStepVerifying;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    [NotifyPropertyChangedFor(nameof(DescriptionText))]
    private bool _isStepExtracting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    [NotifyPropertyChangedFor(nameof(DescriptionText))]
    private bool _isStepInstalling;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    [NotifyPropertyChangedFor(nameof(DescriptionText))]
    private bool _isStepLaunching;

    [ObservableProperty]
    private bool _isStepCompleted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    [NotifyPropertyChangedFor(nameof(DescriptionText))]
    [NotifyPropertyChangedFor(nameof(ShowProgressContent))]
    [NotifyPropertyChangedFor(nameof(CanOpenInstallerFolder))]
    [NotifyPropertyChangedFor(nameof(CanRetryInstaller))]
    [NotifyPropertyChangedFor(nameof(CanOpenSettings))]
    private bool _hasManualInstallPrompt;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenInstallerFolder))]
    private string _installerFilePath = string.Empty;

    public bool ShowProgressContent => !HasManualInstallPrompt;
    public bool CanOpenInstallerFolder => HasManualInstallPrompt && !string.IsNullOrWhiteSpace(InstallerFilePath);
    public bool CanRetryInstaller => HasManualInstallPrompt && _retryInstallerAction is not null;
    public bool CanOpenSettings => HasManualInstallPrompt && _openSettingsAction is not null;

    public string HeaderTitle
    {
        get
        {
            if (HasManualInstallPrompt)
            {
                return string.IsNullOrWhiteSpace(EngineDisplayName)
                    ? "Cần hoàn tất cài đặt trình duyệt"
                    : $"Cần hoàn tất cài đặt {EngineDisplayName}";
            }

            if (IsStepInstalling)
            {
                return "Đang cài đặt trình duyệt...";
            }

            if (IsStepExtracting)
            {
                return "Đang giải nén gói trình duyệt...";
            }

            if (IsStepChecking)
            {
                return "Đang kiểm tra trình duyệt...";
            }

            return "Đang mở trình duyệt...";
        }
    }

    public string PercentDisplay =>
        IsIndeterminate
            ? "Đang chuẩn bị..."
            : $"{Math.Clamp((int)Math.Round(ProgressPercent), 0, 100)}%";

    public string DescriptionText
    {
        get
        {
            var name = string.IsNullOrWhiteSpace(EngineDisplayName) ? "trình duyệt" : EngineDisplayName;
            if (HasManualInstallPrompt)
            {
                return $"File bộ cài {name} vẫn được giữ nguyên trong bộ nhớ đệm để bạn không phải tải lại.";
            }

            if (IsStepInstalling)
            {
                return $"Đang cài đặt {name}. Nếu Windows hiển thị hộp thoại cấp quyền (UAC), vui lòng nhấn Yes để tiếp tục.";
            }

            if (IsStepExtracting)
            {
                return $"Đang giải nén gói tài nguyên {name} vào thư mục lõi đã cấu hình...";
            }

            if (IsStepChecking)
            {
                return $"Đang kiểm tra {name} trên máy và thư mục lõi đã cấu hình...";
            }

            if (IsStepLaunching)
            {
                return $"Đang mở hồ sơ bằng {name}...";
            }

            return string.IsNullOrWhiteSpace(EngineDisplayName)
                ? "Đang chuẩn bị gói tài nguyên trình duyệt cho lần mở đầu tiên..."
                : $"Đang tải gói tài nguyên {EngineDisplayName} cho lần mở đầu tiên; hồ sơ sẽ tự mở khi gói sẵn sàng...";
        }
    }

    public CancellationToken Begin(string engineDisplayName, CancellationTokenSource? externalCts = null)
    {
        CancellationToken token;
        if (externalCts is not null)
        {
            try
            {
                token = externalCts.Token;
            }
            catch (ObjectDisposedException)
            {
                return CancellationToken.None;
            }

            _activeCts = externalCts;
        }
        else
        {
            _activeCts?.Dispose();
            _activeCts = new CancellationTokenSource();
            token = _activeCts.Token;
        }

        _openInstallerFolderAction = null;
        _retryInstallerAction = null;
        _openSettingsAction = null;
        HasManualInstallPrompt = false;
        InstallerFilePath = string.Empty;
        EngineDisplayName = engineDisplayName;
        StepText = $"Đang kiểm tra {engineDisplayName}...";
        BytesSummary = string.Empty;
        ProgressPercent = 0;
        IsIndeterminate = true;
        CanCancel = true;
        ErrorMessage = string.Empty;
        SetStageFlags(BrowserDependencyStage.Checking);
        IsOpen = true;
        return token;
    }

    public void ReportProgress(BrowserDependencyProgress progress)
    {
        SetStageFlags(progress.Stage);

        if (progress.Stage is BrowserDependencyStage.Checking
            or BrowserDependencyStage.VerifyingChecksum
            or BrowserDependencyStage.Extracting
            or BrowserDependencyStage.Installing
            or BrowserDependencyStage.Registering
            or BrowserDependencyStage.Launching)
        {
            BytesSummary = string.Empty;
            ProgressPercent = 0;
            IsIndeterminate = true;
            StepText = progress.Stage switch
            {
                BrowserDependencyStage.Checking => string.IsNullOrWhiteSpace(progress.Message)
                    ? "Đang kiểm tra trình duyệt..."
                    : progress.Message,
                BrowserDependencyStage.Extracting => "Đang giải nén gói trình duyệt...",
                BrowserDependencyStage.Installing => string.IsNullOrWhiteSpace(progress.Message)
                    ? "Đang cài đặt trình duyệt... (vui lòng xác nhận hộp thoại UAC nếu Windows hỏi)"
                    : progress.Message,
                BrowserDependencyStage.Launching => "Đang mở trình duyệt...",
                BrowserDependencyStage.VerifyingChecksum => "Đang xác minh mã kiểm tra SHA-256...",
                BrowserDependencyStage.Registering => "Đang đăng ký gói trình duyệt...",
                _ => progress.Message,
            };
            return;
        }

        if (progress.TotalBytes.HasValue && progress.TotalBytes.Value > 0)
        {
            var pct = progress.Percent ?? Math.Clamp(progress.BytesReceived * 100d / progress.TotalBytes.Value, 0d, 100d);
            var roundedPct = Math.Clamp((int)Math.Round(pct), 0, 100);
            BytesSummary = $"{FormatMb(progress.BytesReceived)} / {FormatMb(progress.TotalBytes.Value)} MB";
            ProgressPercent = pct;
            IsIndeterminate = false;
            StepText = progress.Stage == BrowserDependencyStage.Downloading
                ? $"Đang tải xuống... ({roundedPct}% — {BytesSummary})"
                : progress.Message;
        }
        else if (progress.BytesReceived > 0)
        {
            BytesSummary = $"{FormatMb(progress.BytesReceived)} MB";
            IsIndeterminate = true;
            StepText = progress.Stage == BrowserDependencyStage.Downloading
                ? $"Đang tải xuống... ({BytesSummary})"
                : progress.Message;
        }
        else if (progress.Percent.HasValue)
        {
            ProgressPercent = progress.Percent.Value;
            IsIndeterminate = false;
            StepText = progress.Message;
        }
        else
        {
            IsIndeterminate = true;
            StepText = progress.Message;
        }
    }

    public void ShowManualInstallPrompt(
        string engineDisplayName,
        string installerFilePath,
        string message,
        Action? onOpenInstallerFolder = null,
        Action? onRetryInstaller = null,
        Action? onOpenSettings = null)
    {
        _activeCts = null;
        _openInstallerFolderAction = onOpenInstallerFolder;
        _retryInstallerAction = onRetryInstaller;
        _openSettingsAction = onOpenSettings;
        EngineDisplayName = engineDisplayName;
        InstallerFilePath = installerFilePath;
        ErrorMessage = message;
        StepText = "Cần hoàn tất cài đặt thủ công";
        BytesSummary = string.Empty;
        ProgressPercent = 100;
        IsIndeterminate = false;
        CanCancel = false;
        SetStageFlags(BrowserDependencyStage.RequiresManualInstall);
        HasManualInstallPrompt = true;
        OnPropertyChanged(nameof(CanOpenInstallerFolder));
        OnPropertyChanged(nameof(CanRetryInstaller));
        OnPropertyChanged(nameof(CanOpenSettings));
        IsOpen = true;
    }

    public void Close(bool ownsCts = true)
    {
        IsOpen = false;
        CanCancel = false;
        HasManualInstallPrompt = false;
        InstallerFilePath = string.Empty;
        ErrorMessage = string.Empty;
        _openInstallerFolderAction = null;
        _retryInstallerAction = null;
        _openSettingsAction = null;
        OnPropertyChanged(nameof(CanOpenInstallerFolder));
        OnPropertyChanged(nameof(CanRetryInstaller));
        OnPropertyChanged(nameof(CanOpenSettings));
        if (ownsCts)
        {
            _activeCts?.Dispose();
        }

        _activeCts = null;
    }

    [RelayCommand]
    public void OpenInstallerFolder()
    {
        try
        {
            _openInstallerFolderAction?.Invoke();
        }
        catch
        {
            // Safe no-op on headless environments.
        }
    }

    [RelayCommand]
    public void RetryInstaller()
    {
        var retry = _retryInstallerAction;
        Close(ownsCts: false);
        retry?.Invoke();
    }

    [RelayCommand]
    public void OpenSettings()
    {
        var openSettings = _openSettingsAction;
        Close(ownsCts: false);
        openSettings?.Invoke();
    }

    [RelayCommand]
    public void DismissManualInstall() => Close(ownsCts: false);

    [RelayCommand]
    public void Cancel()
    {
        if (HasManualInstallPrompt)
        {
            Close(ownsCts: false);
            return;
        }

        CanCancel = false;
        StepText = "Đang hủy và dọn sạch tệp tạm...";
        try
        {
            _activeCts?.Cancel();
        }
        catch
        {
            // Ignore if already disposed.
        }
    }

    private void SetStageFlags(BrowserDependencyStage stage)
    {
        IsStepChecking = stage == BrowserDependencyStage.Checking;
        IsStepDownloading = stage == BrowserDependencyStage.Downloading;
        IsStepVerifying = stage == BrowserDependencyStage.VerifyingChecksum;
        IsStepExtracting = stage is BrowserDependencyStage.Extracting or BrowserDependencyStage.Registering;
        IsStepInstalling = stage == BrowserDependencyStage.Installing;
        IsStepLaunching = stage == BrowserDependencyStage.Launching;
        IsStepCompleted = stage == BrowserDependencyStage.Completed;
    }

    private static string FormatMb(long bytes) => $"{bytes / (1024d * 1024d):0.0}";
}
