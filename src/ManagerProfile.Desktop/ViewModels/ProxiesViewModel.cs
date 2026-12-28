using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Proxies;
using ManagerProfile.Desktop.Services;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class ProxyRowViewModel : ObservableObject
{
    private readonly Func<ProxyRowViewModel, Task>? _rotateAction;

    public ProxyRowViewModel(
        ProxyServer entity,
        int usageCount,
        Func<ProxyRowViewModel, Task>? rotateAction = null)
    {
        Entity = entity;
        _rotateAction = rotateAction;
        _usageCount = usageCount;
        _status = entity.Status;
        _latencyMs = entity.LatencyMs;
        _countryCode = entity.CountryCode ?? string.Empty;
        _timezone = entity.Timezone ?? string.Empty;
        _exitIp = entity.LastIp ?? string.Empty;
        _rotateIpUrl = entity.RotateIpUrl ?? string.Empty;
        _lastRotatedAtUtc = entity.LastRotatedAtUtc;
        RotateIpCommand = new AsyncRelayCommand(ExecuteRotateAsync, () => CanRotate);
    }

    public ProxyServer Entity { get; }
    public Guid Id => Entity.Id;
    public string ProxyTypeLabel => Entity.ProxyType.ToString().ToUpperInvariant();
    public string Endpoint => Entity.ProxyType == ProxyType.Direct ? "Trực tiếp" : $"{Entity.Host}:{Entity.Port}";
    public string AuthSummary => !string.IsNullOrEmpty(Entity.Username) ? "Có xác thực" : "Không";
    public IAsyncRelayCommand RotateIpCommand { get; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isChecking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRotate))]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    private bool _isRotating;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRotateUrl))]
    [NotifyPropertyChangedFor(nameof(CanRotate))]
    private string _rotateIpUrl;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastRotatedDisplay))]
    private DateTimeOffset? _lastRotatedAtUtc;

    public bool HasRotateUrl => !string.IsNullOrWhiteSpace(RotateIpUrl);
    public bool CanRotate => HasRotateUrl && !IsRotating && !IsChecking;
    public string LastRotatedDisplay => LastRotatedAtUtc.HasValue
        ? LastRotatedAtUtc.Value.ToLocalTime().ToString("dd/MM HH:mm:ss")
        : "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOnline))]
    [NotifyPropertyChangedFor(nameof(IsOffline))]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    private ProxyStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LatencyDisplay))]
    private int? _latencyMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationSummary))]
    private string _countryCode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationSummary))]
    private string _timezone;

    [ObservableProperty]
    private string _exitIp;

    [ObservableProperty]
    private int _usageCount;

    public bool IsOnline => Status == ProxyStatus.Online;
    public bool IsOffline => Status == ProxyStatus.Offline;
    public string StatusLabel => IsRotating
        ? "Đang đổi IP..."
        : IsChecking
            ? "Đang kiểm tra..."
            : Status switch
            {
                ProxyStatus.Online => "Hoạt động",
                ProxyStatus.Offline => "Không hoạt động",
                _ => "Chưa rõ",
            };

    public string LatencyDisplay => LatencyMs.HasValue ? $"{LatencyMs.Value} ms" : "—";

    public string LocationSummary
    {
        get
        {
            if (string.IsNullOrWhiteSpace(CountryCode) && string.IsNullOrWhiteSpace(Timezone))
            {
                return "—";
            }

            return string.IsNullOrWhiteSpace(Timezone)
                ? CountryCode
                : $"{CountryCode} • {Timezone}";
        }
    }

    public void SyncFromEntity()
    {
        Status = Entity.Status;
        LatencyMs = Entity.LatencyMs;
        CountryCode = Entity.CountryCode ?? string.Empty;
        Timezone = Entity.Timezone ?? string.Empty;
        ExitIp = Entity.LastIp ?? string.Empty;
        RotateIpUrl = Entity.RotateIpUrl ?? string.Empty;
        LastRotatedAtUtc = Entity.LastRotatedAtUtc;
        RotateIpCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsCheckingChanged(bool value)
    {
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(CanRotate));
        RotateIpCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsRotatingChanged(bool value) => RotateIpCommand.NotifyCanExecuteChanged();

    partial void OnRotateIpUrlChanged(string value) => RotateIpCommand.NotifyCanExecuteChanged();

    private Task ExecuteRotateAsync() =>
        _rotateAction is not null ? _rotateAction(this) : Task.CompletedTask;
}

public sealed partial class ProxiesViewModel : ViewModelBase
{
    private readonly IProxyRepository _proxyRepository;
    private readonly IGroupRepository _groupRepository;
    private readonly IProfileRepository _profileRepository;
    private readonly IProxyCheckerService _proxyChecker;
    private readonly IProxyAutoAssignService? _proxyAutoAssign;
    private readonly int _maxConcurrency;
    private readonly Action<Action> _dispatchToUi;

    public ProxiesViewModel(
        IProxyRepository proxyRepository,
        IGroupRepository groupRepository,
        IProfileRepository profileRepository,
        IProxyCheckerService proxyChecker,
        int maxConcurrency = 5,
        Action<Action>? dispatchToUi = null,
        IProxyAutoAssignService? proxyAutoAssign = null)
    {
        ArgumentNullException.ThrowIfNull(proxyRepository);
        ArgumentNullException.ThrowIfNull(groupRepository);
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(proxyChecker);

        _proxyRepository = proxyRepository;
        _groupRepository = groupRepository;
        _profileRepository = profileRepository;
        _proxyChecker = proxyChecker;
        _proxyAutoAssign = proxyAutoAssign;
        _maxConcurrency = Math.Max(1, maxConcurrency);
        _dispatchToUi = dispatchToUi ?? (action => action());

        AssignModes =
        [
            new("Round-Robin (1-1)", ProxyAssignMode.RoundRobin),
            new("Dùng chung (một Proxy)", ProxyAssignMode.Shared),
        ];
        _selectedAssignMode = AssignModes[0];

        AutoAssignStrategies =
        [
            new("Chưa dùng (1-1)", ProxyAssignStrategy.UnusedOnly),
            new("Cân bằng ít dùng nhất", ProxyAssignStrategy.LeastUsedBalanced),
        ];
        _selectedAutoAssignStrategy = AutoAssignStrategies[0];
    }

    public ObservableCollection<ProxyRowViewModel> Proxies { get; } = [];
    public ObservableCollection<FilterOption<Guid>> TargetGroups { get; } = [];
    public IReadOnlyList<FilterOption<ProxyAssignMode>> AssignModes { get; }
    public IReadOnlyList<FilterOption<ProxyAssignStrategy>> AutoAssignStrategies { get; }
    public bool HasAutoAssignService => _proxyAutoAssign is not null;

    [ObservableProperty]
    private string _bulkImportText = string.Empty;

    [ObservableProperty]
    private string _importErrorDetails = string.Empty;

    [ObservableProperty]
    private FilterOption<Guid>? _selectedTargetGroup;

    [ObservableProperty]
    private FilterOption<ProxyAssignMode> _selectedAssignMode;

    [ObservableProperty]
    private FilterOption<ProxyAssignStrategy> _selectedAutoAssignStrategy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoProxies))]
    private int _totalCount;

    public bool HasNoProxies => TotalCount == 0;

    [ObservableProperty]
    private int _onlineCount;

    [ObservableProperty]
    private int _offlineCount;

    [ObservableProperty]
    private int _unknownCount;

    [ObservableProperty]
    private bool _isCheckingBatch;

    [ObservableProperty]
    private double _checkProgressPercent;

    [ObservableProperty]
    private string _checkProgressText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedProxy))]
    [NotifyPropertyChangedFor(nameof(SelectedProxyLabel))]
    [NotifyPropertyChangedFor(nameof(CanSaveRotateUrl))]
    private ProxyRowViewModel? _selectedProxy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditRotateIpUrlError))]
    [NotifyPropertyChangedFor(nameof(HasEditRotateIpUrlError))]
    [NotifyPropertyChangedFor(nameof(CanSaveRotateUrl))]
    private string _editRotateIpUrl = string.Empty;

    public bool HasSelectedProxy => SelectedProxy is not null;
    public string SelectedProxyLabel => SelectedProxy is null
        ? "Chọn một dòng proxy để cấu hình Link đổi IP"
        : $"Đang chọn: {SelectedProxy.Endpoint}";
    public string EditRotateIpUrlError => InputValidationHelper.ValidateHttpUrl(EditRotateIpUrl, "Link đổi IP", required: false);
    public bool HasEditRotateIpUrlError => !string.IsNullOrEmpty(EditRotateIpUrlError);
    public bool CanSaveRotateUrl => SelectedProxy is not null && !HasEditRotateIpUrlError;

    partial void OnSelectedProxyChanged(ProxyRowViewModel? value)
    {
        EditRotateIpUrl = value?.RotateIpUrl ?? string.Empty;
    }

    [ObservableProperty]
    private string _feedbackMessage = string.Empty;

    [RelayCommand]
    public async Task LoadAsync()
    {
        try
        {
            var proxies = await _proxyRepository.GetAllAsync().ConfigureAwait(false);
            var groups = await _groupRepository.GetAllAsync().ConfigureAwait(false);
            var profiles = await _profileRepository.GetAllAsync().ConfigureAwait(false);

            var usage = profiles
                .Where(p => p.ProxyId.HasValue)
                .GroupBy(p => p.ProxyId!.Value)
                .ToDictionary(g => g.Key, g => g.Count());

            _dispatchToUi(() =>
            {
                var prevSelected = Proxies.Where(r => r.IsSelected).Select(r => r.Id).ToHashSet();
                var prevActiveId = SelectedProxy?.Id;
                var prevGroupId = SelectedTargetGroup?.Value;

                Proxies.Clear();
                foreach (var p in proxies)
                {
                    Proxies.Add(new ProxyRowViewModel(p, usage.GetValueOrDefault(p.Id), RotateProxyAsync)
                    {
                        IsSelected = prevSelected.Contains(p.Id),
                    });
                }

                SelectedProxy = prevActiveId.HasValue
                    ? Proxies.FirstOrDefault(r => r.Id == prevActiveId.Value)
                    : null;

                TargetGroups.Clear();
                foreach (var g in groups)
                {
                    TargetGroups.Add(new(g.Name, g.Id));
                }

                SelectedTargetGroup = TargetGroups.FirstOrDefault(g => g.Value == prevGroupId) ?? TargetGroups.FirstOrDefault();
                RecalculateCounts();
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Không tải được kho Proxy: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ImportBulkAsync()
    {
        var result = ProxyBulkParser.Parse(BulkImportText);
        if (result.ValidProxies.Count == 0 && result.Errors.Count == 0)
        {
            FeedbackMessage = "Hãy dán ít nhất một Proxy để nhập.";
            return;
        }

        foreach (var proxy in result.ValidProxies)
        {
            await _proxyRepository.CreateAsync(proxy).ConfigureAwait(false);
        }

        _dispatchToUi(() =>
        {
            ImportErrorDetails = result.Errors.Count == 0
                ? string.Empty
                : string.Join(Environment.NewLine, result.Errors.Take(8).Select(e => $"Dòng {e.LineNumber}: {e.Reason}"));
            FeedbackMessage = $"Đã nhập {result.ValidProxies.Count} Proxy. {result.Errors.Count} dòng không hợp lệ.";
            if (result.Errors.Count == 0)
            {
                BulkImportText = string.Empty;
            }
        });

        await LoadAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    public Task CheckAllAsync() => CheckBatchAsync(Proxies.ToArray());

    [RelayCommand]
    public Task CheckSelectedAsync()
    {
        var selected = Proxies.Where(p => p.IsSelected).ToArray();
        if (selected.Length == 0)
        {
            FeedbackMessage = "Hãy chọn ít nhất một Proxy để kiểm tra.";
            return Task.CompletedTask;
        }

        return CheckBatchAsync(selected);
    }

    private async Task CheckBatchAsync(IReadOnlyList<ProxyRowViewModel> targets)
    {
        if (targets.Count == 0 || IsCheckingBatch)
        {
            return;
        }

        _dispatchToUi(() =>
        {
            IsCheckingBatch = true;
            CheckProgressPercent = 0;
            CheckProgressText = $"Đang kiểm tra 0/{targets.Count}...";
        });

        var completed = 0;
        var live = 0;
        using var gate = new SemaphoreSlim(_maxConcurrency, _maxConcurrency);

        var tasks = targets.Select(async row =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                _dispatchToUi(() => row.IsChecking = true);
                var result = await _proxyChecker.CheckAndUpdateAsync(row.Entity).ConfigureAwait(false);
                if (result.IsOnline)
                {
                    Interlocked.Increment(ref live);
                }

                var done = Interlocked.Increment(ref completed);
                _dispatchToUi(() =>
                {
                    row.SyncFromEntity();
                    row.IsChecking = false;
                    CheckProgressPercent = done * 100.0 / targets.Count;
                    CheckProgressText = $"Đã kiểm tra {done}/{targets.Count} ({Volatile.Read(ref live)} hoạt động)";
                    RecalculateCounts();
                });
            }
            catch
            {
                var done = Interlocked.Increment(ref completed);
                _dispatchToUi(() =>
                {
                    row.IsChecking = false;
                    CheckProgressPercent = done * 100.0 / targets.Count;
                    CheckProgressText = $"Đã kiểm tra {done}/{targets.Count}";
                });
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
            _dispatchToUi(() => FeedbackMessage = $"Kiểm tra xong: {live}/{targets.Count} Proxy đang hoạt động.");
        }
        finally
        {
            _dispatchToUi(() => IsCheckingBatch = false);
        }
    }

    [RelayCommand]
    public async Task AssignSelectedToGroupAsync()
    {
        if (SelectedTargetGroup is null)
        {
            FeedbackMessage = "Hãy chọn nhóm đích trước.";
            return;
        }

        var selectedProxies = Proxies.Where(p => p.IsSelected).ToArray();
        if (selectedProxies.Length == 0)
        {
            FeedbackMessage = "Hãy chọn ít nhất một Proxy để gán.";
            return;
        }

        var profiles = await _profileRepository.GetByGroupAsync(SelectedTargetGroup.Value).ConfigureAwait(false);
        if (profiles.Count == 0)
        {
            FeedbackMessage = $"Nhóm '{SelectedTargetGroup.Label}' chưa có hồ sơ.";
            return;
        }

        for (var i = 0; i < profiles.Count; i++)
        {
            var chosen = SelectedAssignMode.Value == ProxyAssignMode.RoundRobin
                ? selectedProxies[i % selectedProxies.Length]
                : selectedProxies[0];

            profiles[i].ProxyId = chosen.Id;
            await _profileRepository.UpdateAsync(profiles[i]).ConfigureAwait(false);
        }

        await LoadAsync().ConfigureAwait(false);
        _dispatchToUi(() =>
            FeedbackMessage = $"Đã gán Proxy cho {profiles.Count} hồ sơ trong '{SelectedTargetGroup.Label}' ({SelectedAssignMode.Label}).");
    }

    [RelayCommand]
    public async Task AutoAssignAsync()
    {
        if (_proxyAutoAssign is null)
        {
            FeedbackMessage = "Dịch vụ gắn Proxy tự động chưa được cấu hình.";
            return;
        }

        try
        {
            var result = await _proxyAutoAssign.AutoAssignAsync(new ProxyAutoAssignRequest(
                ProfileIds: null,
                Strategy: SelectedAutoAssignStrategy.Value,
                OverwriteExistingProxy: false)).ConfigureAwait(false);

            await LoadAsync().ConfigureAwait(false);
            _dispatchToUi(() =>
                FeedbackMessage = $"Gắn Proxy tự động ({SelectedAutoAssignStrategy.Label}): đã gắn {result.AssignedCount}, bỏ qua đã có {result.SkippedAlreadyHasProxyCount}, thiếu Proxy {result.UnassignedDueToNoProxyCount}.");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Lỗi gắn Proxy tự động: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task DeleteSelectedAsync()
    {
        var targets = Proxies.Where(p => p.IsSelected).ToArray();
        if (targets.Length == 0)
        {
            FeedbackMessage = "Hãy chọn ít nhất một Proxy để xóa.";
            return;
        }

        foreach (var row in targets)
        {
            await _proxyRepository.DeleteAsync(row.Id).ConfigureAwait(false);
        }

        await LoadAsync().ConfigureAwait(false);
        _dispatchToUi(() => FeedbackMessage = $"Đã xóa {targets.Length} Proxy.");
    }

    [RelayCommand]
    public async Task SaveRotateIpUrlAsync()
    {
        if (SelectedProxy is null)
        {
            FeedbackMessage = "Hãy chọn một dòng Proxy để lưu Link đổi IP.";
            return;
        }

        var error = InputValidationHelper.ValidateHttpUrl(EditRotateIpUrl, "Link đổi IP", required: false);
        if (!string.IsNullOrEmpty(error))
        {
            FeedbackMessage = error;
            return;
        }

        var normalized = string.IsNullOrWhiteSpace(EditRotateIpUrl) ? null : EditRotateIpUrl.Trim();
        SelectedProxy.Entity.RotateIpUrl = normalized;
        await _proxyRepository.UpdateAsync(SelectedProxy.Entity).ConfigureAwait(false);

        _dispatchToUi(() =>
        {
            SelectedProxy.SyncFromEntity();
            FeedbackMessage = normalized is null
                ? $"Đã xóa Link đổi IP cho {SelectedProxy.Endpoint}."
                : $"Đã lưu Link đổi IP cho {SelectedProxy.Endpoint}.";
        });
    }

    public async Task RotateProxyAsync(ProxyRowViewModel row)
    {
        if (row is null || !row.HasRotateUrl || row.IsRotating)
        {
            return;
        }

        _dispatchToUi(() => row.IsRotating = true);
        try
        {
            var result = await _proxyChecker.RotateIpAsync(row.Id).ConfigureAwait(false);
            var refreshed = await _proxyRepository.GetByIdAsync(row.Id).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                if (refreshed is not null)
                {
                    row.Entity.Status = refreshed.Status;
                    row.Entity.LatencyMs = refreshed.LatencyMs;
                    row.Entity.LastIp = refreshed.LastIp;
                    row.Entity.CountryCode = refreshed.CountryCode;
                    row.Entity.Timezone = refreshed.Timezone;
                    row.Entity.Locale = refreshed.Locale;
                    row.Entity.LastCheckedAt = refreshed.LastCheckedAt;
                    row.Entity.LastRotatedAtUtc = refreshed.LastRotatedAtUtc;
                    row.SyncFromEntity();
                }

                RecalculateCounts();
                FeedbackMessage = result.Success
                    ? $"Đã đổi IP {row.Endpoint}: {result.CheckResult?.ExitIp ?? "—"} ({result.CheckResult?.CountryCode ?? "N/A"}, {result.CheckResult?.LatencyMs ?? 0} ms)."
                    : result.ErrorMessage ?? $"Đổi IP thất bại cho {row.Endpoint}.";
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Lỗi đổi IP {row.Endpoint}: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => row.IsRotating = false);
        }
    }

    private void RecalculateCounts()
    {
        TotalCount = Proxies.Count;
        OnlineCount = Proxies.Count(p => p.Status == ProxyStatus.Online);
        OfflineCount = Proxies.Count(p => p.Status == ProxyStatus.Offline);
        UnknownCount = Proxies.Count(p => p.Status == ProxyStatus.Unknown);
    }
}
