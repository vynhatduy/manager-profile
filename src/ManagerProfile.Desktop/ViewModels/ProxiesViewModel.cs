using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Proxies;
using ManagerProfile.Core.Vpn;
using ManagerProfile.Desktop.Services;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class ProxyRowViewModel : ObservableObject
{
    private readonly Func<ProxyRowViewModel, Task>? _rotateAction;
    private readonly Func<ProxyRowViewModel, Task>? _checkAction;
    private readonly Func<ProxyRowViewModel, Task>? _deleteAction;

    public ProxyRowViewModel(
        ProxyServer entity,
        int usageCount,
        Func<ProxyRowViewModel, Task>? rotateAction = null,
        Func<ProxyRowViewModel, Task>? checkAction = null,
        Func<ProxyRowViewModel, Task>? deleteAction = null)
    {
        Entity = entity;
        _rotateAction = rotateAction;
        _checkAction = checkAction;
        _deleteAction = deleteAction;
        _usageCount = usageCount;
        _status = entity.Status;
        _latencyMs = entity.LatencyMs;
        _countryCode = entity.CountryCode ?? string.Empty;
        _timezone = entity.Timezone ?? string.Empty;
        _exitIp = entity.LastIp ?? string.Empty;
        _rotateIpUrl = entity.RotateIpUrl ?? string.Empty;
        _lastRotatedAtUtc = entity.LastRotatedAtUtc;
        RotateIpCommand = new AsyncRelayCommand(ExecuteRotateAsync, () => CanRotate);
        CheckCommand = new AsyncRelayCommand(ExecuteCheckAsync, () => !IsChecking && !IsRotating);
        DeleteCommand = new AsyncRelayCommand(ExecuteDeleteAsync, () => !IsChecking && !IsRotating);
    }

    public ProxyServer Entity { get; }
    public Guid Id => Entity.Id;
    public string ProxyTypeLabel => Entity.ProxyType.ToString().ToUpperInvariant();
    public string Endpoint => Entity.ProxyType == ProxyType.Direct ? "Trực tiếp" : $"{Entity.Host}:{Entity.Port}";
    public string AuthSummary => !string.IsNullOrEmpty(Entity.Username) ? "Có xác thực" : "Không";
    public IAsyncRelayCommand RotateIpCommand { get; }
    public IAsyncRelayCommand CheckCommand { get; }
    public IAsyncRelayCommand DeleteCommand { get; }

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
        CheckCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsRotatingChanged(bool value)
    {
        RotateIpCommand.NotifyCanExecuteChanged();
        CheckCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    partial void OnRotateIpUrlChanged(string value) => RotateIpCommand.NotifyCanExecuteChanged();

    private Task ExecuteRotateAsync() =>
        _rotateAction is not null ? _rotateAction(this) : Task.CompletedTask;

    private Task ExecuteCheckAsync() =>
        _checkAction is not null ? _checkAction(this) : Task.CompletedTask;

    private Task ExecuteDeleteAsync() =>
        _deleteAction is not null ? _deleteAction(this) : Task.CompletedTask;
}

public sealed partial class ProxiesViewModel : ViewModelBase
{
    private readonly IProxyRepository _proxyRepository;
    private readonly IGroupRepository _groupRepository;
    private readonly IProfileRepository _profileRepository;
    private readonly IProxyCheckerService _proxyChecker;
    private readonly IProxyAutoAssignService? _proxyAutoAssign;
    private readonly IVpnProfileRepository? _vpnRepository;
    private readonly IVpnProviderRepository? _vpnProviderRepository;
    private readonly IVpnCheckerService? _vpnChecker;
    private readonly ICloudflareWarpProvisioner? _warpProvisioner;
    private readonly IVpnProviderSyncService? _vpnProviderSyncService;
    private readonly IVpnConfigParser _vpnParser;
    private readonly ISingBoxEngineManager? _singBoxEngineManager;
    private readonly Func<Task<string?>>? _vpnConfigFilePicker;
    private readonly Func<Task<string?>>? _protonFilePicker;
    private readonly Action<string>? _openUrlAction;
    private readonly int _maxConcurrency;
    private readonly Action<Action> _dispatchToUi;

    public ProxiesViewModel(
        IProxyRepository proxyRepository,
        IGroupRepository groupRepository,
        IProfileRepository profileRepository,
        IProxyCheckerService proxyChecker,
        int maxConcurrency = 5,
        Action<Action>? dispatchToUi = null,
        IProxyAutoAssignService? proxyAutoAssign = null,
        IVpnProfileRepository? vpnRepository = null,
        IVpnCheckerService? vpnChecker = null,
        IVpnConfigParser? vpnParser = null,
        Func<Task<string?>>? vpnConfigFilePicker = null,
        IVpnProviderRepository? vpnProviderRepository = null,
        ICloudflareWarpProvisioner? warpProvisioner = null,
        IVpnProviderSyncService? vpnProviderSyncService = null,
        Func<Task<string?>>? protonFilePicker = null,
        Action<string>? openUrlAction = null,
        ISingBoxEngineManager? singBoxEngineManager = null)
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
        _vpnRepository = vpnRepository;
        _vpnProviderRepository = vpnProviderRepository;
        _vpnChecker = vpnChecker;
        _warpProvisioner = warpProvisioner;
        _vpnProviderSyncService = vpnProviderSyncService;
        _vpnParser = vpnParser ?? VpnConfigParser.Instance;
        _singBoxEngineManager = singBoxEngineManager;
        _vpnConfigFilePicker = vpnConfigFilePicker;
        _protonFilePicker = protonFilePicker;
        _openUrlAction = openUrlAction;
        _maxConcurrency = Math.Max(1, maxConcurrency);
        _dispatchToUi = dispatchToUi ?? (action => action());

        VpnTemplateOptions = VpnConfigTemplates.All
            .Select(t => new FilterOption<VpnConfigTemplate>(t.Name, t))
            .ToArray();
        _selectedVpnTemplate = VpnTemplateOptions.FirstOrDefault();

        VpnProviderTypeOptions =
        [
            new("Subscription URL (3X-UI / Marzban / Hiddify)", VpnProviderType.SubscriptionUrl),
            new("Mullvad (Account Number)", VpnProviderType.Mullvad),
            new("Cloudflare WARP (Tùy chọn WARP+ License)", VpnProviderType.CloudflareWarp),
        ];
        _selectedVpnProviderType = VpnProviderTypeOptions[0];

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
    public ObservableCollection<VpnRowViewModel> Vpns { get; } = [];
    public ObservableCollection<VpnProviderRowViewModel> VpnProviders { get; } = [];
    public ObservableCollection<FilterOption<Guid>> TargetGroups { get; } = [];
    public IReadOnlyList<FilterOption<ProxyAssignMode>> AssignModes { get; }
    public IReadOnlyList<FilterOption<ProxyAssignStrategy>> AutoAssignStrategies { get; }
    public IReadOnlyList<FilterOption<VpnConfigTemplate>> VpnTemplateOptions { get; }
    public IReadOnlyList<FilterOption<VpnProviderType>> VpnProviderTypeOptions { get; }
    public bool HasAutoAssignService => _proxyAutoAssign is not null;
    public bool HasVpnService => _vpnRepository is not null;
    public bool HasWarpProvisioner => _warpProvisioner is not null;
    public bool HasVpnProviderService => _vpnProviderRepository is not null;
    public bool HasNoVpnProviders => VpnProviders.Count == 0;

    [ObservableProperty]
    private FilterOption<VpnConfigTemplate>? _selectedVpnTemplate;

    [ObservableProperty]
    private bool _isVpnProvidersPanelOpen;

    [ObservableProperty]
    private bool _isProvisioningWarp;

    [ObservableProperty]
    private string _newProviderName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProviderSubscriptionUrl))]
    [NotifyPropertyChangedFor(nameof(ProviderTokenLabel))]
    private FilterOption<VpnProviderType> _selectedVpnProviderType;

    public bool IsProviderSubscriptionUrl => SelectedVpnProviderType.Value == VpnProviderType.SubscriptionUrl;

    public string ProviderTokenLabel => SelectedVpnProviderType.Value switch
    {
        VpnProviderType.Mullvad => "Mullvad Account Number (16 số)",
        VpnProviderType.CloudflareWarp => "WARP+ License Key (tùy chọn)",
        _ => "Bearer Token / API Key (tùy chọn)",
    };

    [ObservableProperty]
    private string _newProviderSubscriptionUrl = string.Empty;

    [ObservableProperty]
    private string _newProviderToken = string.Empty;

    [ObservableProperty]
    private string _providerFeedbackMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProxiesTabActive))]
    [NotifyPropertyChangedFor(nameof(IsVpnsTabActive))]
    private ProxyVaultTab _activeTab = ProxyVaultTab.Proxies;

    public bool IsProxiesTabActive => ActiveTab == ProxyVaultTab.Proxies;
    public bool IsVpnsTabActive => ActiveTab == ProxyVaultTab.Vpns;

    [RelayCommand]
    public void SelectTab(ProxyVaultTab tab) => ActiveTab = tab;

    // VPN Vault state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoVpns))]
    private int _vpnTotalCount;

    public bool HasNoVpns => VpnTotalCount == 0;

    [ObservableProperty]
    private int _vpnLiveCount;

    [ObservableProperty]
    private int _vpnDeadCount;

    [ObservableProperty]
    private int _vpnUnknownCount;

    [ObservableProperty]
    private bool _isVpnEditorOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VpnEditorTitle))]
    private Guid? _editingVpnId;

    public string VpnEditorTitle => EditingVpnId.HasValue
        ? "Sửa cấu hình VPN"
        : "Thêm cấu hình VPN (WireGuard .conf hoặc VLESS / VMess / Trojan / SS)";

    [ObservableProperty]
    private string _vpnNameInput = string.Empty;

    [ObservableProperty]
    private string _vpnNotesInput = string.Empty;

    [ObservableProperty]
    private string _vpnRawInput = string.Empty;

    [ObservableProperty]
    private string _vpnImportErrorDetails = string.Empty;

    [ObservableProperty]
    private string _vpnFeedbackMessage = string.Empty;

    [ObservableProperty]
    private bool _isCheckingVpnBatch;

    [ObservableProperty]
    private double _vpnCheckProgressPercent;

    [ObservableProperty]
    private string _vpnCheckProgressText = string.Empty;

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
                    Proxies.Add(new ProxyRowViewModel(p, usage.GetValueOrDefault(p.Id), RotateProxyAsync, CheckSingleProxyAsync, DeleteSingleProxyAsync)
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

            if (_vpnRepository is not null)
            {
                await LoadVpnsAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Không tải được kho Proxy: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task LoadVpnsAsync()
    {
        if (_vpnRepository is null)
        {
            return;
        }

        try
        {
            var vpns = await _vpnRepository.GetAllAsync().ConfigureAwait(false);
            var usage = await _vpnRepository.GetUsageCountsAsync().ConfigureAwait(false);

            _dispatchToUi(() =>
            {
                var prevSelected = Vpns.Where(r => r.IsSelected).Select(r => r.Id).ToHashSet();
                Vpns.Clear();
                foreach (var v in vpns)
                {
                    Vpns.Add(new VpnRowViewModel(
                        v,
                        usage.GetValueOrDefault(v.Id),
                        checkAction: CheckSingleVpnAsync,
                        editAction: OpenEditVpn,
                        deleteAction: DeleteVpnAsync)
                    {
                        IsSelected = prevSelected.Contains(v.Id),
                    });
                }

                RecalculateVpnCounts();
            });

            if (_vpnProviderRepository is not null)
            {
                await LoadVpnProvidersAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => VpnFeedbackMessage = $"Không tải được Kho VPN: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task LoadVpnProvidersAsync()
    {
        if (_vpnProviderRepository is null)
        {
            return;
        }

        try
        {
            var items = await _vpnProviderRepository.GetAllAsync().ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                VpnProviders.Clear();
                foreach (var p in items)
                {
                    VpnProviders.Add(new VpnProviderRowViewModel(p, SyncVpnProviderAsync, DeleteVpnProviderAsync));
                }

                OnPropertyChanged(nameof(HasNoVpnProviders));
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ProviderFeedbackMessage = $"Không tải được danh sách nhà cung cấp VPN: {ex.Message}");
        }
    }

    [RelayCommand]
    public void ToggleVpnProvidersPanel()
    {
        IsVpnProvidersPanelOpen = !IsVpnProvidersPanelOpen;
        if (IsVpnProvidersPanelOpen)
        {
            _ = LoadVpnProvidersAsync();
        }
    }

    [RelayCommand]
    public void InsertSelectedVpnTemplate()
    {
        if (SelectedVpnTemplate?.Value is not VpnConfigTemplate template)
        {
            return;
        }

        VpnRawInput = template.Content;
        if (string.IsNullOrWhiteSpace(VpnNameInput))
        {
            VpnNameInput = template.Name.Replace(" mẫu", string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        VpnImportErrorDetails = string.Empty;
        VpnFeedbackMessage = $"Đã chèn mẫu '{template.Name}'. Thay thông tin máy chủ/khóa thật rồi bấm Lưu / Nhập VPN.";
    }

    [RelayCommand]
    public async Task ProvisionCloudflareWarpOneClickAsync()
    {
        if (_warpProvisioner is null)
        {
            VpnFeedbackMessage = "Dịch vụ Cloudflare WARP chưa được cấu hình.";
            return;
        }

        if (IsProvisioningWarp)
        {
            return;
        }

        _dispatchToUi(() =>
        {
            IsProvisioningWarp = true;
            VpnFeedbackMessage = "Đang sinh khóa X25519 và đăng ký thiết bị Cloudflare WARP...";
        });

        try
        {
            var result = await _warpProvisioner.ProvisionAsync().ConfigureAwait(false);
            if (!result.Success || result.VpnProfile is null)
            {
                _dispatchToUi(() => VpnFeedbackMessage = result.ErrorMessage ?? "Tạo Cloudflare WARP thất bại.");
                return;
            }

            await LoadVpnsAsync().ConfigureAwait(false);
            _dispatchToUi(() => VpnFeedbackMessage = $"Đã tạo nhanh '{result.VpnProfile.Name}' qua Cloudflare WARP ({result.VpnProfile.ServerAddress}:{result.VpnProfile.ServerPort}).");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => VpnFeedbackMessage = $"Lỗi tạo Cloudflare WARP: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsProvisioningWarp = false);
        }
    }

    [RelayCommand]
    public async Task AddVpnProviderAsync()
    {
        if (_vpnProviderRepository is null)
        {
            ProviderFeedbackMessage = "Kho nhà cung cấp VPN chưa được cấu hình.";
            return;
        }

        var name = NewProviderName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            ProviderFeedbackMessage = "Vui lòng nhập tên nhà cung cấp VPN.";
            return;
        }

        var type = SelectedVpnProviderType.Value;
        var subUrl = string.IsNullOrWhiteSpace(NewProviderSubscriptionUrl) ? null : NewProviderSubscriptionUrl.Trim();
        var token = string.IsNullOrWhiteSpace(NewProviderToken) ? null : NewProviderToken.Trim();

        if (type == VpnProviderType.SubscriptionUrl && string.IsNullOrWhiteSpace(subUrl))
        {
            ProviderFeedbackMessage = "Vui lòng nhập Subscription URL (http:// hoặc https://).";
            return;
        }

        if (type == VpnProviderType.Mullvad && string.IsNullOrWhiteSpace(token))
        {
            ProviderFeedbackMessage = "Vui lòng nhập Mullvad Account Number.";
            return;
        }

        try
        {
            var provider = new VpnProvider
            {
                Name = name,
                ProviderType = type,
                SubscriptionUrl = type == VpnProviderType.SubscriptionUrl ? subUrl : null,
                ApiKeyOrToken = token,
                AutoSyncEnabled = false,
            };
            await _vpnProviderRepository.CreateAsync(provider).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                NewProviderName = string.Empty;
                NewProviderSubscriptionUrl = string.Empty;
                NewProviderToken = string.Empty;
                ProviderFeedbackMessage = $"Đã thêm nhà cung cấp '{provider.Name}'.";
            });
            await LoadVpnProvidersAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ProviderFeedbackMessage = $"Không thể thêm nhà cung cấp: {ex.Message}");
        }
    }

    public async Task SyncVpnProviderAsync(VpnProviderRowViewModel row)
    {
        if (_vpnProviderSyncService is null || row.IsSyncing)
        {
            return;
        }

        _dispatchToUi(() =>
        {
            row.IsSyncing = true;
            ProviderFeedbackMessage = $"Đang đồng bộ '{row.Name}'...";
        });

        try
        {
            var result = await _vpnProviderSyncService.SyncProviderAsync(row.Id).ConfigureAwait(false);
            var refreshed = _vpnProviderRepository is not null
                ? await _vpnProviderRepository.GetByIdAsync(row.Id).ConfigureAwait(false)
                : null;
            _dispatchToUi(() =>
            {
                if (refreshed is not null)
                {
                    row.SyncFromEntity(refreshed);
                }

                ProviderFeedbackMessage = result.Summary;
                VpnFeedbackMessage = result.Summary;
            });
            await LoadVpnsAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ProviderFeedbackMessage = $"Lỗi đồng bộ '{row.Name}': {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => row.IsSyncing = false);
        }
    }

    public async Task DeleteVpnProviderAsync(VpnProviderRowViewModel row)
    {
        if (_vpnProviderRepository is null)
        {
            return;
        }

        try
        {
            await _vpnProviderRepository.DeleteAsync(row.Id, deleteVpnProfiles: false).ConfigureAwait(false);
            await LoadVpnProvidersAsync().ConfigureAwait(false);
            _dispatchToUi(() => ProviderFeedbackMessage = $"Đã xóa nhà cung cấp '{row.Name}' (giữ nguyên các cấu hình VPN đã đồng bộ).");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ProviderFeedbackMessage = $"Không thể xóa nhà cung cấp '{row.Name}': {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ImportProtonVpnAsync()
    {
        if (_vpnProviderSyncService is null)
        {
            ProviderFeedbackMessage = "Dịch vụ đồng bộ ProtonVPN chưa được cấu hình.";
            return;
        }

        if (_protonFilePicker is null)
        {
            ProviderFeedbackMessage = "Hộp thoại chọn file .conf / .zip chưa khả dụng.";
            return;
        }

        try
        {
            var path = await _protonFilePicker().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            await ImportProtonVpnFromFileAsync(path).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ProviderFeedbackMessage = $"Nhập gói ProtonVPN thất bại: {ex.Message}");
        }
    }

    public async Task ImportProtonVpnFromFileAsync(string filePath)
    {
        if (_vpnProviderSyncService is null)
        {
            _dispatchToUi(() => ProviderFeedbackMessage = "Dịch vụ đồng bộ ProtonVPN chưa được cấu hình.");
            return;
        }

        var result = await _vpnProviderSyncService.ImportProtonVpnFileAsync(filePath).ConfigureAwait(false);
        await LoadVpnsAsync().ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            ProviderFeedbackMessage = result.Summary;
            VpnFeedbackMessage = result.Summary;
        });
    }

    [RelayCommand]
    public void OpenProtonVpnDownloadPage() =>
        _openUrlAction?.Invoke(VpnSafetySettings.ProtonVpnDownloadPageUrl);

    [RelayCommand]
    public void OpenAddVpn()
    {
        EditingVpnId = null;
        VpnNameInput = string.Empty;
        VpnNotesInput = string.Empty;
        VpnRawInput = string.Empty;
        VpnImportErrorDetails = string.Empty;
        IsVpnEditorOpen = true;
    }

    public void OpenEditVpn(VpnRowViewModel row)
    {
        EditingVpnId = row.Id;
        VpnNameInput = row.Entity.Name;
        VpnNotesInput = row.Entity.Notes ?? string.Empty;
        VpnRawInput = row.Entity.RawConfigOrUri;
        VpnImportErrorDetails = string.Empty;
        IsVpnEditorOpen = true;
    }

    [RelayCommand]
    public void CancelVpnEditor()
    {
        IsVpnEditorOpen = false;
        EditingVpnId = null;
        VpnImportErrorDetails = string.Empty;
    }

    [RelayCommand]
    public async Task PickWireGuardConfFileAsync()
    {
        if (_vpnConfigFilePicker is null)
        {
            VpnFeedbackMessage = "Hộp thoại chọn file .conf chưa khả dụng.";
            return;
        }

        try
        {
            var path = await _vpnConfigFilePicker().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            await LoadWireGuardConfFromFileAsync(path).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => VpnFeedbackMessage = $"Không đọc được file .conf: {ex.Message}");
        }
    }

    public async Task LoadWireGuardConfFromFileAsync(string filePath)
    {
        var content = await File.ReadAllTextAsync(filePath).ConfigureAwait(false);
        var fileBaseName = Path.GetFileNameWithoutExtension(filePath);
        _dispatchToUi(() =>
        {
            VpnRawInput = content;
            if (string.IsNullOrWhiteSpace(VpnNameInput) && !string.IsNullOrWhiteSpace(fileBaseName))
            {
                VpnNameInput = fileBaseName;
            }

            VpnImportErrorDetails = string.Empty;
            VpnFeedbackMessage = $"Đã nạp nội dung từ '{Path.GetFileName(filePath)}'. Bấm Lưu / Nhập VPN để hoàn tất.";
        });
    }

    [RelayCommand]
    public async Task SaveOrImportVpnAsync()
    {
        if (_vpnRepository is null)
        {
            VpnFeedbackMessage = "Kho VPN chưa được cấu hình.";
            return;
        }

        if (string.IsNullOrWhiteSpace(VpnRawInput))
        {
            VpnImportErrorDetails = "Vui lòng chọn file .conf hoặc dán nội dung cấu hình / liên kết VPN.";
            return;
        }

        try
        {
            if (EditingVpnId.HasValue)
            {
                var existing = await _vpnRepository.GetByIdAsync(EditingVpnId.Value).ConfigureAwait(false);
                if (existing is null)
                {
                    VpnImportErrorDetails = "Cấu hình VPN không còn tồn tại.";
                    return;
                }

                var parsed = _vpnParser.ParseSingle(VpnRawInput, string.IsNullOrWhiteSpace(VpnNameInput) ? existing.Name : VpnNameInput);
                if (!parsed.Success || parsed.Config is null)
                {
                    VpnImportErrorDetails = parsed.ErrorMessage ?? "Cấu hình VPN không hợp lệ.";
                    return;
                }

                existing.Name = string.IsNullOrWhiteSpace(VpnNameInput) ? parsed.Config.Name : VpnNameInput.Trim();
                existing.Protocol = parsed.Config.Protocol;
                existing.RawConfigOrUri = parsed.Config.RawConfigOrUri;
                existing.ServerAddress = parsed.Config.ServerAddress;
                existing.ServerPort = parsed.Config.ServerPort;
                existing.Notes = string.IsNullOrWhiteSpace(VpnNotesInput) ? null : VpnNotesInput.Trim();

                await _vpnRepository.UpdateAsync(existing).ConfigureAwait(false);
                _dispatchToUi(() =>
                {
                    IsVpnEditorOpen = false;
                    EditingVpnId = null;
                    VpnImportErrorDetails = string.Empty;
                    VpnFeedbackMessage = $"Đã cập nhật cấu hình VPN '{existing.Name}'.";
                });
                await LoadVpnsAsync().ConfigureAwait(false);
                return;
            }

            var fallbackName = string.IsNullOrWhiteSpace(VpnNameInput) ? null : VpnNameInput.Trim();
            var bulk = _vpnParser.ParseBulk(VpnRawInput, fallbackName);
            if (bulk.ValidConfigs.Count == 0 && bulk.Errors.Count == 0)
            {
                VpnImportErrorDetails = "Không tìm thấy cấu hình VPN hợp lệ nào.";
                return;
            }

            var notes = string.IsNullOrWhiteSpace(VpnNotesInput) ? null : VpnNotesInput.Trim();
            foreach (var cfg in bulk.ValidConfigs)
            {
                var nameOverride = bulk.ValidConfigs.Count == 1 ? fallbackName : null;
                var entity = VpnConfigParser.ToVpnProfile(cfg, nameOverride, notes);
                await _vpnRepository.CreateAsync(entity).ConfigureAwait(false);
            }

            _dispatchToUi(() =>
            {
                VpnImportErrorDetails = bulk.Errors.Count == 0
                    ? string.Empty
                    : string.Join(Environment.NewLine, bulk.Errors.Take(8).Select(e => $"Dòng {e.LineNumber}: {e.Reason}"));
                VpnFeedbackMessage = $"Đã nhập {bulk.ValidConfigs.Count} cấu hình VPN. {bulk.Errors.Count} dòng lỗi.";
                if (bulk.Errors.Count == 0)
                {
                    IsVpnEditorOpen = false;
                    VpnNameInput = string.Empty;
                    VpnNotesInput = string.Empty;
                    VpnRawInput = string.Empty;
                }
            });

            await LoadVpnsAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => VpnImportErrorDetails = $"Lưu cấu hình VPN thất bại: {ex.Message}");
        }
    }

    public async Task CheckSingleVpnAsync(VpnRowViewModel row)
    {
        if (_vpnChecker is null || row.IsChecking)
        {
            if (_vpnChecker is null)
            {
                _dispatchToUi(() => VpnFeedbackMessage = "Dịch vụ kiểm tra VPN chưa được cấu hình.");
            }

            return;
        }

        _dispatchToUi(() => row.IsChecking = true);
        try
        {
            var isSingBoxReady = await IsSingBoxReadyAsync().ConfigureAwait(false);
            _dispatchToUi(() => VpnFeedbackMessage = isSingBoxReady
                ? $"Đang kiểm tra VPN '{row.Name}'..."
                : GetDownloadingSingBoxMessage());

            var result = await _vpnChecker.CheckVpnAsync(row.Id).ConfigureAwait(false);
            var refreshed = _vpnRepository is not null
                ? await _vpnRepository.GetByIdAsync(row.Id).ConfigureAwait(false)
                : null;
            _dispatchToUi(() =>
            {
                if (refreshed is not null)
                {
                    CopyVpnState(refreshed, row.Entity);
                    row.SyncFromEntity();
                }

                if (result.IsOnline)
                {
                    row.LastErrorMessage = string.Empty;
                    VpnFeedbackMessage = $"VPN '{row.Name}' Live: {result.ExitIp ?? "—"} ({result.CountryCode ?? "N/A"}, {result.LatencyMs ?? 0} ms).";
                }
                else
                {
                    var errorMessage = string.IsNullOrWhiteSpace(result.ErrorMessage)
                        ? "không phản hồi"
                        : result.ErrorMessage;
                    row.LastErrorMessage = errorMessage;
                    VpnFeedbackMessage = row.Status == VpnStatus.Dead
                        ? $"VPN '{row.Name}' Dead: {errorMessage}"
                        : $"Không thể kiểm tra VPN '{row.Name}': {errorMessage}";
                }

                RecalculateVpnCounts();
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                row.LastErrorMessage = ex.Message;
                VpnFeedbackMessage = $"Lỗi kiểm tra VPN '{row.Name}': {ex.Message}";
            });
        }
        finally
        {
            _dispatchToUi(() => row.IsChecking = false);
        }
    }

    [RelayCommand]
    public async Task CheckAllVpnsAsync()
    {
        if (_vpnChecker is null)
        {
            VpnFeedbackMessage = "Dịch vụ kiểm tra VPN chưa được cấu hình.";
            return;
        }

        var targets = Vpns.ToArray();
        if (targets.Length == 0 || IsCheckingVpnBatch)
        {
            return;
        }

        var isSingBoxReady = await IsSingBoxReadyAsync().ConfigureAwait(false);
        var initialStatus = isSingBoxReady
            ? $"Đang kiểm tra 0/{targets.Length}..."
            : GetDownloadingSingBoxMessage();
        _dispatchToUi(() =>
        {
            IsCheckingVpnBatch = true;
            VpnCheckProgressPercent = 0;
            VpnCheckProgressText = initialStatus;
            if (!isSingBoxReady)
            {
                VpnFeedbackMessage = initialStatus;
            }
        });

        var doneCount = 0;
        var liveCount = 0;
        string? firstError = null;
        using var gate = new SemaphoreSlim(Math.Min(3, _maxConcurrency), Math.Min(3, _maxConcurrency));

        var tasks = targets.Select(async row =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                _dispatchToUi(() => row.IsChecking = true);
                var result = await _vpnChecker.CheckVpnAsync(row.Id).ConfigureAwait(false);
                string? rowError = null;
                if (result.IsOnline)
                {
                    Interlocked.Increment(ref liveCount);
                }
                else
                {
                    rowError = string.IsNullOrWhiteSpace(result.ErrorMessage)
                        ? "không phản hồi"
                        : result.ErrorMessage;
                    Interlocked.CompareExchange(ref firstError, rowError, null);
                }

                var refreshed = _vpnRepository is not null
                    ? await _vpnRepository.GetByIdAsync(row.Id).ConfigureAwait(false)
                    : null;
                var done = Interlocked.Increment(ref doneCount);
                _dispatchToUi(() =>
                {
                    if (refreshed is not null)
                    {
                        CopyVpnState(refreshed, row.Entity);
                        row.SyncFromEntity();
                    }

                    row.LastErrorMessage = rowError ?? string.Empty;
                    row.IsChecking = false;
                    VpnCheckProgressPercent = done * 100.0 / targets.Length;
                    VpnCheckProgressText = $"Đã kiểm tra {done}/{targets.Length} ({Volatile.Read(ref liveCount)} Live)";
                    RecalculateVpnCounts();
                });
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref firstError, ex.Message, null);
                var done = Interlocked.Increment(ref doneCount);
                _dispatchToUi(() =>
                {
                    row.LastErrorMessage = ex.Message;
                    row.IsChecking = false;
                    VpnCheckProgressPercent = done * 100.0 / targets.Length;
                    VpnCheckProgressText = $"Đã kiểm tra {done}/{targets.Length}";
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
            var summaryError = Volatile.Read(ref firstError);
            _dispatchToUi(() => VpnFeedbackMessage = string.IsNullOrWhiteSpace(summaryError)
                ? $"Kiểm tra xong: {liveCount}/{targets.Length} VPN đang Live."
                : $"Kiểm tra xong: {liveCount}/{targets.Length} VPN đang Live. Lỗi: {summaryError}");
        }
        finally
        {
            _dispatchToUi(() => IsCheckingVpnBatch = false);
        }
    }

    private async Task<bool> IsSingBoxReadyAsync()
    {
        if (_singBoxEngineManager is null)
        {
            return true;
        }

        try
        {
            var status = await _singBoxEngineManager.GetStatusAsync().ConfigureAwait(false);
            return status.IsReady && !string.IsNullOrWhiteSpace(status.BinaryPath);
        }
        catch
        {
            return true;
        }
    }

    private string GetDownloadingSingBoxMessage() =>
        $"Đang tải lõi sing-box v{_singBoxEngineManager?.PinnedVersion ?? VpnSafetySettings.PinnedSingBoxVersion}...";

    public async Task DeleteVpnAsync(VpnRowViewModel row)
    {
        if (_vpnRepository is null)
        {
            return;
        }

        try
        {
            await _vpnRepository.DeleteAsync(row.Id).ConfigureAwait(false);
            await LoadVpnsAsync().ConfigureAwait(false);
            _dispatchToUi(() => VpnFeedbackMessage = $"Đã xóa cấu hình VPN '{row.Name}'.");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => VpnFeedbackMessage = $"Không thể xóa VPN '{row.Name}': {ex.Message}");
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

    private async Task CheckSingleProxyAsync(ProxyRowViewModel row)
    {
        if (row.IsChecking || row.IsRotating)
        {
            return;
        }

        _dispatchToUi(() => row.IsChecking = true);
        try
        {
            var result = await _proxyChecker.CheckAndUpdateAsync(row.Entity).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                row.SyncFromEntity();
                RecalculateCounts();
                FeedbackMessage = result.IsOnline
                    ? $"Proxy {row.Endpoint} hoạt động ({result.LatencyMs ?? 0} ms • {result.CountryCode ?? "N/A"})."
                    : $"Proxy {row.Endpoint} không hoạt động: {result.ErrorMessage ?? "không phản hồi"}.";
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Lỗi kiểm tra Proxy {row.Endpoint}: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => row.IsChecking = false);
        }
    }

    private async Task DeleteSingleProxyAsync(ProxyRowViewModel row)
    {
        try
        {
            await _proxyRepository.DeleteAsync(row.Id).ConfigureAwait(false);
            await LoadAsync().ConfigureAwait(false);
            _dispatchToUi(() => FeedbackMessage = $"Đã xóa Proxy {row.Endpoint}.");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Không thể xóa Proxy {row.Endpoint}: {ex.Message}");
        }
    }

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
            profiles[i].NetworkMode = ProfileNetworkMode.Proxy;
            profiles[i].VpnProfileId = null;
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

    private void RecalculateVpnCounts()
    {
        VpnTotalCount = Vpns.Count;
        VpnLiveCount = Vpns.Count(v => v.Status == VpnStatus.Live);
        VpnDeadCount = Vpns.Count(v => v.Status == VpnStatus.Dead);
        VpnUnknownCount = Vpns.Count(v => v.Status == VpnStatus.Unknown);
    }

    private static void CopyVpnState(VpnProfile src, VpnProfile dest)
    {
        dest.Name = src.Name;
        dest.Protocol = src.Protocol;
        dest.ServerAddress = src.ServerAddress;
        dest.ServerPort = src.ServerPort;
        dest.CountryCode = src.CountryCode;
        dest.Timezone = src.Timezone;
        dest.Locale = src.Locale;
        dest.LastCheckedIp = src.LastCheckedIp;
        dest.LatencyMs = src.LatencyMs;
        dest.Status = src.Status;
        dest.Notes = src.Notes;
        dest.UpdatedAtUtc = src.UpdatedAtUtc;
    }
}
