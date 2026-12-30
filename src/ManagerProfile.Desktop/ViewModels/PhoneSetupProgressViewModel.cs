using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.ViewModels;

public enum SetupStepVisualState
{
    Pending = 0,
    Active = 1,
    Done = 2,
    Failed = 3,
}

public sealed partial class PhoneSetupProgressViewModel : ViewModelBase
{
    private CancellationTokenSource? _activeCts;
    private Action? _retryAction;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private Guid? _activePhoneId;

    [ObservableProperty]
    private string _phoneName = string.Empty;

    [ObservableProperty]
    private string _imageName = string.Empty;

    [ObservableProperty]
    private RedroidSetupStage _currentStage = RedroidSetupStage.CheckingDocker;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MetricsSummary))]
    private double _progressPercent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MetricsSummary))]
    private bool _isIndeterminate = true;

    [ObservableProperty]
    private long? _downloadedBytes;

    [ObservableProperty]
    private long? _totalBytes;

    [ObservableProperty]
    private string _statusMessage = "Đang kiểm tra môi trường...";

    [ObservableProperty]
    private string _detailText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    [NotifyPropertyChangedFor(nameof(ShowProgressSection))]
    [NotifyPropertyChangedFor(nameof(CanRetry))]
    private bool _hasError;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    private bool _requiresReloginOrRestart;

    [ObservableProperty]
    private bool _canCancel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CancelButtonText))]
    private bool _isCancelling;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep1Pending))]
    [NotifyPropertyChangedFor(nameof(IsStep1Active))]
    [NotifyPropertyChangedFor(nameof(IsStep1Done))]
    [NotifyPropertyChangedFor(nameof(IsStep1Failed))]
    private SetupStepVisualState _step1State = SetupStepVisualState.Pending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep2Pending))]
    [NotifyPropertyChangedFor(nameof(IsStep2Active))]
    [NotifyPropertyChangedFor(nameof(IsStep2Done))]
    [NotifyPropertyChangedFor(nameof(IsStep2Failed))]
    private SetupStepVisualState _step2State = SetupStepVisualState.Pending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep3Pending))]
    [NotifyPropertyChangedFor(nameof(IsStep3Active))]
    [NotifyPropertyChangedFor(nameof(IsStep3Done))]
    [NotifyPropertyChangedFor(nameof(IsStep3Failed))]
    private SetupStepVisualState _step3State = SetupStepVisualState.Pending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep4Pending))]
    [NotifyPropertyChangedFor(nameof(IsStep4Active))]
    [NotifyPropertyChangedFor(nameof(IsStep4Done))]
    [NotifyPropertyChangedFor(nameof(IsStep4Failed))]
    private SetupStepVisualState _step4State = SetupStepVisualState.Pending;

    public bool IsStep1Pending => Step1State == SetupStepVisualState.Pending;
    public bool IsStep1Active => Step1State == SetupStepVisualState.Active;
    public bool IsStep1Done => Step1State == SetupStepVisualState.Done;
    public bool IsStep1Failed => Step1State == SetupStepVisualState.Failed;

    public bool IsStep2Pending => Step2State == SetupStepVisualState.Pending;
    public bool IsStep2Active => Step2State == SetupStepVisualState.Active;
    public bool IsStep2Done => Step2State == SetupStepVisualState.Done;
    public bool IsStep2Failed => Step2State == SetupStepVisualState.Failed;

    public bool IsStep3Pending => Step3State == SetupStepVisualState.Pending;
    public bool IsStep3Active => Step3State == SetupStepVisualState.Active;
    public bool IsStep3Done => Step3State == SetupStepVisualState.Done;
    public bool IsStep3Failed => Step3State == SetupStepVisualState.Failed;

    public bool IsStep4Pending => Step4State == SetupStepVisualState.Pending;
    public bool IsStep4Active => Step4State == SetupStepVisualState.Active;
    public bool IsStep4Done => Step4State == SetupStepVisualState.Done;
    public bool IsStep4Failed => Step4State == SetupStepVisualState.Failed;

    public bool ShowProgressSection => !HasError;
    public bool CanRetry => HasError && _retryAction is not null;
    public string CancelButtonText => IsCancelling ? "Đang hủy..." : "Hủy";

    public string HeaderTitle
    {
        get
        {
            if (RequiresReloginOrRestart)
            {
                return "Cần đăng xuất & đăng nhập lại";
            }

            if (HasError)
            {
                return "Không thể thiết lập môi trường Android";
            }

            return "Đang thiết lập môi trường Android";
        }
    }

    public string MetricsSummary
    {
        get
        {
            if (IsIndeterminate)
            {
                return DownloadedBytes is > 0
                    ? $"{FormatMb(DownloadedBytes.Value)} MB"
                    : "Đang xử lý...";
            }

            var pct = Math.Clamp((int)Math.Round(ProgressPercent), 0, 100);
            if (DownloadedBytes.HasValue && TotalBytes is > 0)
            {
                return $"{pct}% • {FormatMb(DownloadedBytes.Value)} / {FormatMb(TotalBytes.Value)} MB";
            }

            return $"{pct}%";
        }
    }

    public void Begin(
        Guid phoneId,
        string phoneName,
        string imageName,
        CancellationTokenSource cts,
        Action? onRetry = null)
    {
        ArgumentNullException.ThrowIfNull(cts);

        _activeCts = cts;
        _retryAction = onRetry;
        ActivePhoneId = phoneId;
        PhoneName = phoneName;
        ImageName = imageName;
        CurrentStage = RedroidSetupStage.CheckingDocker;
        ProgressPercent = 0;
        IsIndeterminate = true;
        DownloadedBytes = null;
        TotalBytes = null;
        StatusMessage = "Đang kiểm tra Docker trên máy...";
        DetailText = string.Empty;
        HasError = false;
        ErrorMessage = string.Empty;
        RequiresReloginOrRestart = false;
        CanCancel = true;
        IsCancelling = false;
        Step1State = SetupStepVisualState.Active;
        Step2State = SetupStepVisualState.Pending;
        Step3State = SetupStepVisualState.Pending;
        Step4State = SetupStepVisualState.Pending;
        OnPropertyChanged(nameof(MetricsSummary));
        OnPropertyChanged(nameof(CanRetry));
        IsOpen = true;
    }

    public void Report(RedroidSetupProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        CurrentStage = progress.Stage;

        if (!string.IsNullOrWhiteSpace(progress.Message))
        {
            StatusMessage = progress.Message;
        }

        if (progress.Detail is not null)
        {
            DetailText = progress.Detail;
        }

        DownloadedBytes = progress.DownloadedBytes;
        TotalBytes = progress.TotalBytes;

        if (progress.Percentage.HasValue)
        {
            ProgressPercent = Math.Clamp(progress.Percentage.Value, 0d, 100d);
            IsIndeterminate = false;
        }
        else
        {
            IsIndeterminate = true;
            if (progress.Stage is not RedroidSetupStage.PullingImage and not RedroidSetupStage.DownloadingDocker)
            {
                ProgressPercent = 0;
            }
        }

        ApplyStepStates(progress.Stage);
        OnPropertyChanged(nameof(MetricsSummary));
    }

    public void ShowFailure(string message, bool requiresReloginOrRestart = false, string? detail = null)
    {
        _activeCts = null;
        CanCancel = false;
        IsCancelling = false;
        RequiresReloginOrRestart = requiresReloginOrRestart;
        ErrorMessage = string.IsNullOrWhiteSpace(message)
            ? "Đã xảy ra lỗi khi thiết lập môi trường Android."
            : message;
        if (!string.IsNullOrWhiteSpace(detail))
        {
            DetailText = detail;
        }

        MarkActiveStepFailed();
        HasError = true;
        OnPropertyChanged(nameof(CanRetry));
        IsOpen = true;
    }

    public void DetachCancellationToken()
    {
        _activeCts = null;
        CanCancel = false;
    }

    public void Close(bool clearRetry = true)
    {
        IsOpen = false;
        _activeCts = null;
        ActivePhoneId = null;
        CanCancel = false;
        IsCancelling = false;
        HasError = false;
        ErrorMessage = string.Empty;
        RequiresReloginOrRestart = false;
        if (clearRetry)
        {
            _retryAction = null;
            OnPropertyChanged(nameof(CanRetry));
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        if (HasError)
        {
            Close();
            return;
        }

        if (!CanCancel)
        {
            return;
        }

        CanCancel = false;
        IsCancelling = true;
        StatusMessage = "Đang hủy và dọn tài nguyên...";
        try
        {
            _activeCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    [RelayCommand]
    public void Retry()
    {
        var retry = _retryAction;
        Close(clearRetry: true);
        retry?.Invoke();
    }

    [RelayCommand]
    public void Dismiss() => Close(clearRetry: true);

    private void ApplyStepStates(RedroidSetupStage stage)
    {
        switch (stage)
        {
            case RedroidSetupStage.CheckingDocker:
            case RedroidSetupStage.DownloadingDocker:
            case RedroidSetupStage.InstallingDocker:
            case RedroidSetupStage.StartingDockerDaemon:
                Step1State = SetupStepVisualState.Active;
                Step2State = SetupStepVisualState.Pending;
                Step3State = SetupStepVisualState.Pending;
                Step4State = SetupStepVisualState.Pending;
                break;

            case RedroidSetupStage.ConfiguringEnvironment:
                Step1State = SetupStepVisualState.Done;
                Step2State = SetupStepVisualState.Active;
                Step3State = SetupStepVisualState.Pending;
                Step4State = SetupStepVisualState.Pending;
                break;

            case RedroidSetupStage.CheckingImage:
            case RedroidSetupStage.PullingImage:
                Step1State = SetupStepVisualState.Done;
                Step2State = SetupStepVisualState.Done;
                Step3State = SetupStepVisualState.Active;
                Step4State = SetupStepVisualState.Pending;
                break;

            case RedroidSetupStage.StartingContainer:
            case RedroidSetupStage.WaitingForBoot:
                Step1State = SetupStepVisualState.Done;
                Step2State = SetupStepVisualState.Done;
                Step3State = SetupStepVisualState.Done;
                Step4State = SetupStepVisualState.Active;
                break;

            case RedroidSetupStage.Ready:
                Step1State = SetupStepVisualState.Done;
                Step2State = SetupStepVisualState.Done;
                Step3State = SetupStepVisualState.Done;
                Step4State = SetupStepVisualState.Done;
                ProgressPercent = 100;
                IsIndeterminate = false;
                break;

            case RedroidSetupStage.Failed:
                MarkActiveStepFailed();
                break;
        }
    }

    private void MarkActiveStepFailed()
    {
        if (Step4State == SetupStepVisualState.Active)
        {
            Step4State = SetupStepVisualState.Failed;
        }
        else if (Step3State == SetupStepVisualState.Active)
        {
            Step3State = SetupStepVisualState.Failed;
        }
        else if (Step2State == SetupStepVisualState.Active)
        {
            Step2State = SetupStepVisualState.Failed;
        }
        else
        {
            Step1State = SetupStepVisualState.Failed;
        }
    }

    private static string FormatMb(long bytes) => $"{bytes / 1_048_576d:0.0}";
}
