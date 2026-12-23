using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.Services;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class WindowSyncViewModel : ViewModelBase, IDisposable
{
    private readonly IWindowSynchronizer _synchronizer;
    private readonly IBrowserLauncher _browserLauncher;
    private readonly Func<IReadOnlyList<ProfileRowViewModel>> _runningRowsProvider;
    private readonly Action<Action> _dispatchToUi;

    private List<ProfileRowViewModel> _lastRunningRows = [];
    private bool _disposed;

    public WindowSyncViewModel(
        IWindowSynchronizer synchronizer,
        IBrowserLauncher browserLauncher,
        Func<IReadOnlyList<ProfileRowViewModel>> runningRowsProvider,
        Action<Action>? dispatchToUi = null)
    {
        ArgumentNullException.ThrowIfNull(synchronizer);
        ArgumentNullException.ThrowIfNull(browserLauncher);
        ArgumentNullException.ThrowIfNull(runningRowsProvider);

        _synchronizer = synchronizer;
        _browserLauncher = browserLauncher;
        _runningRowsProvider = runningRowsProvider;
        _dispatchToUi = dispatchToUi ?? (action => action());

        _isActive = synchronizer.IsActive;
        _synchronizer.StatusChanged += OnSyncStatusChanged;
    }

    public ObservableCollection<FilterOption<Guid>> MasterOptions { get; } = [];
    public ObservableCollection<SelectableGuidItem> SlaveOptions { get; } = [];

    public bool IsPlatformSupported => _synchronizer.IsPlatformSupported;
    public bool ShowPlatformNote => !string.IsNullOrWhiteSpace(_synchronizer.PlatformNote);
    public string PlatformNote => _synchronizer.PlatformNote ?? string.Empty;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionButtonText))]
    [NotifyPropertyChangedFor(nameof(CanStartOrStop))]
    private bool _isActive;

    [ObservableProperty]
    private FilterOption<Guid>? _selectedMasterOption;

    [ObservableProperty]
    private bool _syncClicks = true;

    [ObservableProperty]
    private bool _syncMouseMove;

    [ObservableProperty]
    private bool _syncScroll = true;

    [ObservableProperty]
    private bool _syncKeyboard = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JitterError))]
    [NotifyPropertyChangedFor(nameof(HasJitterError))]
    [NotifyPropertyChangedFor(nameof(CanStartOrStop))]
    private int _jitterMinMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JitterError))]
    [NotifyPropertyChangedFor(nameof(HasJitterError))]
    [NotifyPropertyChangedFor(nameof(CanStartOrStop))]
    private int _jitterMaxMs;

    [ObservableProperty]
    private string _statusMessage = "Đang chờ";

    [ObservableProperty]
    private string _validationError = string.Empty;

    public string ActionButtonText => IsActive ? "Dừng đồng bộ" : "Bắt đầu đồng bộ";
    public string JitterError => InputValidationHelper.ValidateJitterRange(JitterMinMs, JitterMaxMs);
    public bool HasJitterError => !string.IsNullOrEmpty(JitterError);
    public bool CanStartOrStop => IsActive || !HasJitterError;

    partial void OnSelectedMasterOptionChanged(FilterOption<Guid>? value) => RebuildSlaveOptions();

    [RelayCommand]
    public void Open()
    {
        RefreshCandidates();
        ValidationError = string.Empty;
        IsOpen = true;
    }

    [RelayCommand]
    public void Close() => IsOpen = false;

    public void RefreshCandidates()
    {
        var running = _runningRowsProvider();
        var prevMasterId = SelectedMasterOption?.Value ?? _synchronizer.MasterProfileId;

        _lastRunningRows = running.ToList();
        MasterOptions.Clear();
        foreach (var row in running)
        {
            MasterOptions.Add(new FilterOption<Guid>($"{row.Name} ({row.EngineShortLabel})", row.Id));
        }

        SelectedMasterOption = MasterOptions.FirstOrDefault(m => m.Value == prevMasterId)
            ?? MasterOptions.FirstOrDefault();

        RebuildSlaveOptions();
    }

    [RelayCommand]
    public async Task ToggleSyncAsync()
    {
        if (IsActive)
        {
            await StopSyncAsync().ConfigureAwait(false);
        }
        else
        {
            await StartSyncAsync().ConfigureAwait(false);
        }
    }

    [RelayCommand]
    public async Task StartSyncAsync()
    {
        ValidationError = string.Empty;
        if (SelectedMasterOption is null)
        {
            ValidationError = "Hãy chọn hồ sơ Master đang mở.";
            return;
        }

        var jitterError = InputValidationHelper.ValidateJitterRange(JitterMinMs, JitterMaxMs);
        if (!string.IsNullOrEmpty(jitterError))
        {
            ValidationError = jitterError;
            return;
        }

        var masterId = SelectedMasterOption.Value;
        var masterSession = _browserLauncher.GetSession(masterId);
        if (masterSession is null)
        {
            ValidationError = "Hồ sơ Master đã chọn không còn đang mở.";
            return;
        }

        var snapshots = _browserLauncher.GetProcessSnapshots().ToDictionary(s => s.ProfileId);
        var masterTarget = new WindowTarget(
            masterId,
            masterSession.ProcessId,
            snapshots.TryGetValue(masterId, out var ms) ? ms.ProcessGroupId : null);

        var slaveIds = SlaveOptions.Where(s => s.IsSelected && s.Value != masterId).Select(s => s.Value).ToArray();
        var slaveTargets = new List<WindowTarget>(slaveIds.Length);
        foreach (var slaveId in slaveIds)
        {
            var slaveSession = _browserLauncher.GetSession(slaveId);
            if (slaveSession is null)
            {
                continue;
            }

            var pgid = snapshots.TryGetValue(slaveId, out var ss) ? ss.ProcessGroupId : null;
            slaveTargets.Add(new WindowTarget(slaveId, slaveSession.ProcessId, pgid));
        }

        if (slaveTargets.Count == 0)
        {
            ValidationError = "Hãy chọn ít nhất một hồ sơ Slave đang mở.";
            return;
        }

        var config = new WindowSyncSessionConfig(
            masterTarget,
            slaveTargets,
            new WindowSyncOptions
            {
                SyncClicks = SyncClicks,
                SyncMouseMove = SyncMouseMove,
                SyncScroll = SyncScroll,
                SyncKeyboard = SyncKeyboard,
                JitterMinMs = JitterMinMs,
                JitterMaxMs = JitterMaxMs,
            });

        var result = await _synchronizer.StartAsync(config).ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            if (result.Success)
            {
                IsActive = true;
                StatusMessage = result.Message ?? "Đang đồng bộ.";
            }
            else
            {
                ValidationError = result.Message ?? "Không bắt đầu được đồng bộ cửa sổ.";
            }
        });
    }

    [RelayCommand]
    public async Task StopSyncAsync()
    {
        await _synchronizer.StopAsync().ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            IsActive = false;
            StatusMessage = "Đã dừng.";
        });
    }

    private void RebuildSlaveOptions()
    {
        var prevSelected = SlaveOptions.Where(s => s.IsSelected).Select(s => s.Value).ToHashSet();
        var masterId = SelectedMasterOption?.Value;

        SlaveOptions.Clear();
        foreach (var row in _lastRunningRows)
        {
            if (masterId.HasValue && row.Id == masterId.Value)
            {
                continue;
            }

            SlaveOptions.Add(new SelectableGuidItem(
                row.Id,
                $"{row.Name} ({row.EngineShortLabel})",
                prevSelected.Contains(row.Id)));
        }
    }

    private void OnSyncStatusChanged(object? sender, WindowSyncStatusChangedEventArgs e)
    {
        _dispatchToUi(() =>
        {
            IsActive = e.IsActive;
            StatusMessage = e.Message ?? (e.IsActive ? $"Đang đồng bộ {e.SlaveCount} cửa sổ phụ." : $"Đang chờ");
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _synchronizer.StatusChanged -= OnSyncStatusChanged;
    }
}
