using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class DependencyDownloadViewModel : ViewModelBase
{
    private CancellationTokenSource? _activeCts;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DescriptionText))]
    private string _engineDisplayName = string.Empty;

    [ObservableProperty]
    private string _stepText = "Đang kiểm tra...";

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
    private bool _isStepChecking;

    [ObservableProperty]
    private bool _isStepDownloading;

    [ObservableProperty]
    private bool _isStepVerifying;

    [ObservableProperty]
    private bool _isStepExtracting;

    [ObservableProperty]
    private bool _isStepCompleted;

    public string PercentDisplay =>
        IsIndeterminate
            ? "Đang chuẩn bị..."
            : $"{Math.Clamp((int)Math.Round(ProgressPercent), 0, 100)}%";

    public string DescriptionText =>
        string.IsNullOrWhiteSpace(EngineDisplayName)
            ? "Đang chuẩn bị gói tài nguyên trình duyệt cho lần mở đầu tiên..."
            : $"Đang tải gói tài nguyên {EngineDisplayName} cho lần mở đầu tiên; hồ sơ sẽ tự mở khi gói sẵn sàng...";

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
            or BrowserDependencyStage.Registering
            or BrowserDependencyStage.Launching)
        {
            BytesSummary = string.Empty;
            ProgressPercent = 0;
            IsIndeterminate = true;
            StepText = progress.Stage switch
            {
                BrowserDependencyStage.Extracting => "Đang giải nén gói trình duyệt...",
                BrowserDependencyStage.Launching => "Đang khởi chạy trình duyệt...",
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

    public void Close(bool ownsCts = true)
    {
        IsOpen = false;
        CanCancel = false;
        if (ownsCts)
        {
            _activeCts?.Dispose();
        }

        _activeCts = null;
    }

    [RelayCommand]
    public void Cancel()
    {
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
        IsStepCompleted = stage == BrowserDependencyStage.Completed;
    }

    private static string FormatMb(long bytes) => $"{bytes / (1024d * 1024d):0.0}";
}
