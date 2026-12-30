using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class CloudPhonesViewModel : ViewModelBase
{
    private readonly IPhoneManagerService _phoneManager;
    private readonly IPhoneProviderRepository? _providerRepository;
    private readonly IScrcpyLauncher? _scrcpyLauncher;
    private readonly IRedroidEnvironmentService? _redroidEnvironmentService;
    private readonly IGroupRepository _groupRepository;
    private readonly ITagRepository _tagRepository;
    private readonly IProxyRepository _proxyRepository;
    private readonly IVpnProfileRepository? _vpnProfileRepository;
    private readonly Action<Action> _dispatchToUi;

    private List<PhoneRowViewModel> _allRows = [];
    private List<PhoneRowViewModel> _filteredRows = [];
    private bool _suppressSelectionSync;
    private bool _suppressFilterReload;

    public CloudPhonesViewModel(
        IPhoneManagerService phoneManager,
        IMobileDeviceSpecGenerator specGenerator,
        IProxyRepository proxyRepository,
        IGroupRepository groupRepository,
        ITagRepository tagRepository,
        Action<Action>? dispatchToUi = null,
        IPhoneProviderRepository? providerRepository = null,
        IScrcpyLauncher? scrcpyLauncher = null,
        IPhoneAppCatalogService? appCatalogService = null,
        Func<Task<string?>>? apkFilePicker = null,
        IPhoneAppPackageManager? appPackageManager = null,
        Action? openSharedApkFolder = null,
        IVpnProfileRepository? vpnProfileRepository = null,
        IVpnAutoConfigurator? vpnAutoConfigurator = null,
        ICloudflareWarpProvisioner? warpProvisioner = null,
        IVpnCheckerService? vpnChecker = null,
        Func<Task>? onVpnVaultChanged = null,
        Action? navigateToVpnVaultAction = null,
        IRedroidEnvironmentService? redroidEnvironmentService = null)
    {
        ArgumentNullException.ThrowIfNull(phoneManager);
        ArgumentNullException.ThrowIfNull(specGenerator);
        ArgumentNullException.ThrowIfNull(proxyRepository);
        ArgumentNullException.ThrowIfNull(groupRepository);
        ArgumentNullException.ThrowIfNull(tagRepository);

        _phoneManager = phoneManager;
        _providerRepository = providerRepository;
        _scrcpyLauncher = scrcpyLauncher;
        _redroidEnvironmentService = redroidEnvironmentService;
        _proxyRepository = proxyRepository;
        _groupRepository = groupRepository;
        _tagRepository = tagRepository;
        _vpnProfileRepository = vpnProfileRepository;
        _dispatchToUi = dispatchToUi ?? (action => action());

        Editor = new PhoneEditorViewModel(
            phoneManager,
            specGenerator,
            proxyRepository,
            groupRepository,
            tagRepository,
            _dispatchToUi,
            appCatalogService,
            apkFilePicker,
            appPackageManager,
            openSharedApkFolder,
            vpnProfileRepository,
            vpnAutoConfigurator,
            warpProvisioner,
            vpnChecker,
            onVpnVaultChanged,
            navigateToVpnVaultAction);

        _phoneManager.BootstrapProgressChanged += (_, args) =>
            _dispatchToUi(() => StatusMessage = args.Message);

        OsFilters =
        [
            new FilterOption<PhoneOsType?>("Tất cả OS", null),
            new FilterOption<PhoneOsType?>("Android", PhoneOsType.Android),
            new FilterOption<PhoneOsType?>("iOS", PhoneOsType.iOS),
        ];
        StatusFilters =
        [
            new FilterOption<PhoneStatus?>("Tất cả trạng thái", null),
            new FilterOption<PhoneStatus?>("Đang chạy", PhoneStatus.Running),
            new FilterOption<PhoneStatus?>("Đã dừng", PhoneStatus.Stopped),
        ];
        PageSizeOptions = [10, 20, 50, 100];

        _selectedOsFilter = OsFilters[0];
        _selectedStatusFilter = StatusFilters[0];
    }

    public event EventHandler<PhoneProfile>? ScreenRequested;
    public event EventHandler<Guid>? PhoneStopped;

    public PhoneEditorViewModel Editor { get; }
    public PhoneSetupProgressViewModel SetupProgress { get; } = new();

    public void ReportSetupStage(Guid phoneId, RedroidSetupStage stage, string message) =>
        _dispatchToUi(() =>
        {
            if (SetupProgress.IsOpen && SetupProgress.ActivePhoneId == phoneId)
            {
                SetupProgress.Report(new RedroidSetupProgress(stage, null, null, null, message));
            }
        });

    public ObservableCollection<PhoneRowViewModel> PagedRows { get; } = [];
    public ObservableCollection<PhoneProviderItemViewModel> Providers { get; } = [];
    public ObservableCollection<FilterOption<Guid?>> ProviderFilters { get; } = [];
    public ObservableCollection<FilterOption<Guid?>> GroupFilters { get; } = [];

    public IReadOnlyList<FilterOption<PhoneOsType?>> OsFilters { get; }
    public IReadOnlyList<FilterOption<PhoneStatus?>> StatusFilters { get; }
    public IReadOnlyList<int> PageSizeOptions { get; }

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllOsTab))]
    [NotifyPropertyChangedFor(nameof(IsAndroidTab))]
    [NotifyPropertyChangedFor(nameof(IsIosTab))]
    private FilterOption<PhoneOsType?>? _selectedOsFilter;

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedProviderFilter;

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedGroupFilter;

    [ObservableProperty]
    private FilterOption<PhoneStatus?>? _selectedStatusFilter;

    public bool IsAllOsTab => SelectedOsFilter?.Value is null;
    public bool IsAndroidTab => SelectedOsFilter?.Value == PhoneOsType.Android;
    public bool IsIosTab => SelectedOsFilter?.Value == PhoneOsType.iOS;

    [ObservableProperty]
    private bool _selectAllChecked;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private int _runningCount;

    [ObservableProperty]
    private int _filteredCount;

    [ObservableProperty]
    private int _selectedCount;

    [ObservableProperty]
    private int _pageSize = 20;

    [ObservableProperty]
    private int _currentPage = 1;

    [ObservableProperty]
    private int _totalPages = 1;

    [ObservableProperty]
    private string _statusMessage = "Sẵn sàng.";

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private bool _isProvidersDialogOpen;

    [ObservableProperty]
    private bool _hasErrorModal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetryBootstrapFromBanner))]
    [NotifyPropertyChangedFor(nameof(IsBootstrapBannerSuccess))]
    private bool _hasBootstrapBanner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetryBootstrapFromBanner))]
    [NotifyPropertyChangedFor(nameof(IsBootstrapBannerSuccess))]
    private bool _bootstrapBannerIsError;

    [ObservableProperty]
    private string _bootstrapBannerMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetryBootstrapFromBanner))]
    private Guid? _bootstrapBannerPhoneId;

    public bool IsBootstrapBannerSuccess => HasBootstrapBanner && !BootstrapBannerIsError;
    public bool CanRetryBootstrapFromBanner => HasBootstrapBanner && BootstrapBannerIsError && BootstrapBannerPhoneId.HasValue;

    [ObservableProperty]
    private string _errorModalTitle = string.Empty;

    [ObservableProperty]
    private string _errorModalDetails = string.Empty;

    public string PaginationSummary => $"Trang {CurrentPage}/{TotalPages} • {FilteredCount} thiết bị";
    public bool HasSelectedRows => SelectedCount > 0;
    public bool CanGoPrevPage => CurrentPage > 1;
    public bool CanGoNextPage => CurrentPage < TotalPages;

    [RelayCommand]
    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var providerEntries = await _phoneManager.GetProvidersAsync().ConfigureAwait(false);
            var groups = await _groupRepository.GetAllAsync().ConfigureAwait(false);
            var tags = await _tagRepository.GetAllAsync().ConfigureAwait(false);
            var proxies = await _proxyRepository.GetAllAsync().ConfigureAwait(false);
            var vpns = _vpnProfileRepository is not null
                ? await _vpnProfileRepository.GetAllAsync().ConfigureAwait(false)
                : [];
            var phones = await _phoneManager.ListAsync().ConfigureAwait(false);

            var providerMap = providerEntries.ToDictionary(p => p.Config.Id);
            var groupMap = groups.ToDictionary(g => g.Id, g => g.Name);
            var tagMap = tags.ToDictionary(t => t.Id, t => t.Name);
            var proxyMap = proxies.ToDictionary(p => p.Id);
            var vpnMap = vpns.ToDictionary(v => v.Id);

            var rows = new List<PhoneRowViewModel>(phones.Count);
            var idx = 1;
            foreach (var phone in phones)
            {
                var provName = providerMap.TryGetValue(phone.ProviderId, out var pEntry)
                    ? pEntry.Config.Name
                    : "Không rõ";
                var supportsScreen = pEntry.Capabilities?.SupportsScreenStream ?? false;
                var groupName = phone.GroupId.HasValue && groupMap.TryGetValue(phone.GroupId.Value, out var gn)
                    ? gn
                    : "—";
                var tagNames = phone.Tags
                    .Where(tid => tagMap.ContainsKey(tid))
                    .Select(tid => tagMap[tid])
                    .ToArray();
                var tagsSummary = tagNames.Length > 0 ? string.Join(", ", tagNames) : "—";

                var effectiveMode = phone.NetworkMode switch
                {
                    ProfileNetworkMode.Vpn => ProfileNetworkMode.Vpn,
                    ProfileNetworkMode.Proxy => ProfileNetworkMode.Proxy,
                    _ when phone.ProxyId.HasValue => ProfileNetworkMode.Proxy,
                    _ => ProfileNetworkMode.Direct,
                };

                string proxySummary = "Trực tiếp";
                string networkBadge = "Trực tiếp";
                string networkDetail = string.Empty;
                if (effectiveMode == ProfileNetworkMode.Vpn)
                {
                    if (phone.VpnProfileId.HasValue && vpnMap.TryGetValue(phone.VpnProfileId.Value, out var vpn))
                    {
                        networkBadge = VpnNetworkLabelFormatter.FormatVpnBadge(vpn);
                        networkDetail = vpn.Name;
                        proxySummary = $"{networkBadge} {vpn.Name}";
                    }
                    else
                    {
                        networkBadge = "VPN";
                        networkDetail = "Thiếu cấu hình";
                        proxySummary = "VPN (Thiếu cấu hình)";
                    }
                }
                else if (effectiveMode == ProfileNetworkMode.Proxy &&
                         phone.ProxyId.HasValue &&
                         proxyMap.TryGetValue(phone.ProxyId.Value, out var proxy) &&
                         proxy.ProxyType != ProxyType.Direct)
                {
                    var cc = string.IsNullOrWhiteSpace(proxy.CountryCode) ? "" : $" [{proxy.CountryCode.ToUpperInvariant()}]";
                    networkBadge = $"Proxy{cc}";
                    networkDetail = string.IsNullOrWhiteSpace(proxy.Name)
                        ? $"{proxy.Host}:{proxy.Port}"
                        : proxy.Name;
                    proxySummary = string.IsNullOrWhiteSpace(proxy.Name)
                        ? $"{proxy.Host}:{proxy.Port}{cc}"
                        : $"{proxy.Name}{cc}";
                }

                var row = new PhoneRowViewModel(
                    phone,
                    provName,
                    supportsScreen,
                    groupName,
                    tagsSummary,
                    proxySummary,
                    idx++,
                    effectiveMode,
                    networkBadge,
                    networkDetail);
                var session = _phoneManager.GetSession(phone.Id);
                row.Status = session?.Status ??
                    (phone.Status is PhoneStatus.Running or PhoneStatus.Booting or PhoneStatus.Rebooting
                        ? PhoneStatus.Stopped
                        : phone.Status);
                if (row.IsRunning)
                {
                    try
                    {
                        var tel = await _phoneManager.GetTelemetryAsync(phone.Id).ConfigureAwait(false);
                        row.ApplyTelemetry(tel);
                    }
                    catch
                    {
                    }
                }

                row.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PhoneRowViewModel.IsSelected) && !_suppressSelectionSync)
                    {
                        UpdateSelectionStats();
                    }
                };
                rows.Add(row);
            }

            _dispatchToUi(() =>
            {
                _suppressFilterReload = true;
                try
                {
                    Providers.Clear();
                    foreach (var (cfg, caps) in providerEntries)
                    {
                        Providers.Add(new PhoneProviderItemViewModel(cfg, caps));
                    }

                    var prevProviderId = SelectedProviderFilter?.Value;
                    ProviderFilters.Clear();
                    ProviderFilters.Add(new FilterOption<Guid?>("Tất cả nhà cung cấp", null));
                    foreach (var (cfg, _) in providerEntries)
                    {
                        ProviderFilters.Add(new FilterOption<Guid?>(cfg.Name, cfg.Id));
                    }
                    SelectedProviderFilter = ProviderFilters.FirstOrDefault(p => p.Value == prevProviderId) ?? ProviderFilters[0];

                    var prevGroupId = SelectedGroupFilter?.Value;
                    GroupFilters.Clear();
                    GroupFilters.Add(new FilterOption<Guid?>("Tất cả nhóm", null));
                    foreach (var g in groups)
                    {
                        GroupFilters.Add(new FilterOption<Guid?>(g.Name, g.Id));
                    }
                    SelectedGroupFilter = GroupFilters.FirstOrDefault(g => g.Value == prevGroupId) ?? GroupFilters[0];
                }
                finally
                {
                    _suppressFilterReload = false;
                }

                _allRows = rows;
                TotalCount = rows.Count;
                RunningCount = rows.Count(r => r.IsRunning);
                IsEmpty = rows.Count == 0;
                ApplyFiltersAndPagination();
            });
        }
        catch (Exception ex)
        {
            ShowError("Không thể tải danh sách Cloud Phone", ex.Message);
        }
        finally
        {
            _dispatchToUi(() => IsLoading = false);
        }
    }

    [RelayCommand]
    public void FilterOsAll() => SelectedOsFilter = OsFilters[0];

    [RelayCommand]
    public void FilterOsAndroid() => SelectedOsFilter = OsFilters[1];

    [RelayCommand]
    public void FilterOsIos() => SelectedOsFilter = OsFilters[2];

    [RelayCommand]
    public Task QuickCreateAndroidAsync() => QuickCreateAsync(PhoneOsType.Android);

    [RelayCommand]
    public Task QuickCreateIosAsync() => QuickCreateAsync(PhoneOsType.iOS);

    [RelayCommand]
    public Task OpenNewPhoneEditorAsync() => Editor.OpenForCreateAsync(SelectedOsFilter?.Value ?? PhoneOsType.Android, LoadAsync);

    [RelayCommand]
    public Task EditPhoneAsync(PhoneRowViewModel? row) =>
        row is null ? Task.CompletedTask : Editor.OpenForEditAsync(row.Model, LoadAsync);

    [RelayCommand]
    public async Task ClonePhoneAsync(PhoneRowViewModel? row)
    {
        if (row is null) return;
        try
        {
            var cloned = await _phoneManager.CloneAsync(row.Id).ConfigureAwait(false);
            await LoadAsync().ConfigureAwait(false);
            _dispatchToUi(() => StatusMessage = $"Đã nhân bản '{cloned.Name}'.");
        }
        catch (Exception ex)
        {
            ShowError("Nhân bản thất bại", ex.Message);
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task StartOrStopPhoneAsync(PhoneRowViewModel? row)
    {
        if (row is null || row.IsBusy) return;
        if (row.IsRunning)
        {
            await StopPhoneAsync(row).ConfigureAwait(false);
        }
        else
        {
            await StartPhoneAsync(row).ConfigureAwait(false);
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task StartPhoneAsync(PhoneRowViewModel? row)
    {
        if (row is null || row.IsBusy || row.Status is PhoneStatus.Booting or PhoneStatus.Rebooting) return;

        using var cts = new CancellationTokenSource();
        var openedSetupDialog = false;
        var closeSetupOnExit = false;

        _dispatchToUi(() =>
        {
            row.IsStopping = false;
            row.IsBusy = true;
            row.Status = PhoneStatus.Booting;
        });

        try
        {
            var isRedroid = IsRedroidRow(row);
            if (isRedroid && _redroidEnvironmentService is not null)
            {
                var settings = GetCurrentRedroidSettings();
                var needsSetup = await _redroidEnvironmentService
                    .NeedsInteractiveSetupAsync(settings, cts.Token)
                    .ConfigureAwait(false);

                if (needsSetup)
                {
                    openedSetupDialog = true;
                    closeSetupOnExit = true;
                    _dispatchToUi(() =>
                        SetupProgress.Begin(
                            row.Id,
                            row.Name,
                            settings.ImageName,
                            cts,
                            onRetry: () => _ = StartPhoneAsync(row)));

                    var progress = new DispatchProgress<RedroidSetupProgress>(p =>
                        _dispatchToUi(() =>
                        {
                            if (SetupProgress.IsOpen && SetupProgress.ActivePhoneId == row.Id)
                            {
                                SetupProgress.Report(p);
                            }
                        }));

                    var setupResult = await _redroidEnvironmentService
                        .EnsureEnvironmentReadyAsync(settings, progress, cts.Token, row.Model.DataDirectory)
                        .ConfigureAwait(false);

                    if (setupResult.WasCancelled)
                    {
                        _dispatchToUi(() =>
                        {
                            row.Status = PhoneStatus.Stopped;
                            RunningCount = _allRows.Count(r => r.IsRunning);
                            StatusMessage = $"Đã hủy thiết lập môi trường cho '{row.Name}'.";
                        });
                        return;
                    }

                    if (!setupResult.Success)
                    {
                        closeSetupOnExit = false;
                        _dispatchToUi(() =>
                        {
                            row.Status = PhoneStatus.Error;
                            RunningCount = _allRows.Count(r => r.IsRunning);
                            StatusMessage = setupResult.Message;
                            SetupProgress.ShowFailure(
                                setupResult.Message,
                                setupResult.RequiresReloginOrRestart,
                                setupResult.Detail);
                        });
                        return;
                    }

                    _dispatchToUi(() =>
                    {
                        if (SetupProgress.IsOpen && SetupProgress.ActivePhoneId == row.Id)
                        {
                            SetupProgress.Report(new RedroidSetupProgress(
                                RedroidSetupStage.StartingContainer,
                                null,
                                null,
                                null,
                                "Đang khởi chạy máy Android...",
                                settings.ImageName));
                        }
                    });
                }
            }

            var session = await _phoneManager.StartAsync(row.Id, cts.Token).ConfigureAwait(false);
            var tel = await _phoneManager.GetTelemetryAsync(row.Id, cts.Token).ConfigureAwait(false);
            var summary = _phoneManager.GetLastBootstrapSummary(row.Id);
            var refreshed = await _phoneManager.GetByIdAsync(row.Id, cts.Token).ConfigureAwait(false);

            _dispatchToUi(() =>
            {
                if (openedSetupDialog)
                {
                    SetupProgress.Report(new RedroidSetupProgress(
                        RedroidSetupStage.Ready,
                        100,
                        null,
                        null,
                        "Máy Android đã sẵn sàng!"));
                }

                row.Status = session.Status;
                row.ApplyTelemetry(tel);
                row.RefreshPendingBootstrapApps(refreshed);
                RunningCount = _allRows.Count(r => r.IsRunning);

                if (summary is { TotalCount: > 0 })
                {
                    var summaryText = summary.FormatSummaryMessage();
                    if (summary.HasFailures)
                    {
                        StatusMessage = summaryText;
                        BootstrapBannerIsError = true;
                        BootstrapBannerPhoneId = row.Id;
                        BootstrapBannerMessage = $"{row.Name}: {summaryText}";
                        HasBootstrapBanner = true;
                    }
                    else
                    {
                        StatusMessage = $"Đã khởi động '{row.Name}' ({session.ControlEndpoint}) • {summaryText}";
                        BootstrapBannerIsError = false;
                        BootstrapBannerPhoneId = row.Id;
                        BootstrapBannerMessage = $"{row.Name}: {summaryText}";
                        HasBootstrapBanner = true;
                    }
                }
                else
                {
                    StatusMessage = $"Đã khởi động '{row.Name}' ({session.ControlEndpoint}).";
                }

                if (row.SupportsScreenStream)
                {
                    ScreenRequested?.Invoke(this, row.Model);
                }
            });
        }
        catch (OperationCanceledException)
        {
            _dispatchToUi(() =>
            {
                row.Status = PhoneStatus.Stopped;
                row.ApplyTelemetry(null);
                RunningCount = _allRows.Count(r => r.IsRunning);
                StatusMessage = $"Đã hủy khởi động '{row.Name}'.";
            });
        }
        catch (Exception ex)
        {
            if (openedSetupDialog)
            {
                closeSetupOnExit = false;
                _dispatchToUi(() =>
                {
                    row.Status = PhoneStatus.Error;
                    row.ApplyTelemetry(null);
                    RunningCount = _allRows.Count(r => r.IsRunning);
                    StatusMessage = $"Không thể khởi động '{row.Name}': {ex.Message}";
                    SetupProgress.ShowFailure($"Không thể khởi động '{row.Name}': {ex.Message}");
                });
            }
            else
            {
                _dispatchToUi(() =>
                {
                    row.Status = PhoneStatus.Error;
                    row.ApplyTelemetry(null);
                    RunningCount = _allRows.Count(r => r.IsRunning);
                });
                ShowError($"Không thể khởi động '{row.Name}'", ex.Message);
            }
        }
        finally
        {
            _dispatchToUi(() =>
            {
                if (openedSetupDialog)
                {
                    SetupProgress.DetachCancellationToken();
                    if (closeSetupOnExit)
                    {
                        SetupProgress.Close();
                    }
                }

                row.IsStopping = false;
                row.IsBusy = false;
            });
        }
    }

    [RelayCommand]
    public async Task RetryBootstrapAppsAsync(PhoneRowViewModel? row = null)
    {
        var targetId = row?.Id ?? BootstrapBannerPhoneId;
        if (!targetId.HasValue) return;

        var targetRow = row ?? _allRows.FirstOrDefault(r => r.Id == targetId.Value);
        if (targetRow is not null) _dispatchToUi(() => targetRow.IsBusy = true);
        try
        {
            var summary = await _phoneManager.RetryBootstrapAppsAsync(targetId.Value).ConfigureAwait(false);
            var refreshed = await _phoneManager.GetByIdAsync(targetId.Value).ConfigureAwait(false);
            var displayName = targetRow?.Name ?? refreshed?.Name ?? targetId.Value.ToString("N")[..8];
            var summaryText = summary.FormatSummaryMessage();

            _dispatchToUi(() =>
            {
                targetRow?.RefreshPendingBootstrapApps(refreshed);
                StatusMessage = summaryText;
                BootstrapBannerIsError = summary.HasFailures;
                BootstrapBannerPhoneId = targetId.Value;
                BootstrapBannerMessage = $"{displayName}: {summaryText}";
                HasBootstrapBanner = true;
            });
        }
        catch (Exception ex)
        {
            ShowError("Thử cài lại ứng dụng thất bại", ex.Message);
        }
        finally
        {
            if (targetRow is not null) _dispatchToUi(() => targetRow.IsBusy = false);
        }
    }

    [RelayCommand]
    public void DismissBootstrapBanner()
    {
        HasBootstrapBanner = false;
        BootstrapBannerIsError = false;
        BootstrapBannerMessage = string.Empty;
        BootstrapBannerPhoneId = null;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task StopPhoneAsync(PhoneRowViewModel? row)
    {
        if (row is null || row.IsBusy) return;
        _dispatchToUi(() =>
        {
            row.IsStopping = true;
            row.IsBusy = true;
        });
        try
        {
            await _phoneManager.StopAsync(row.Id).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                row.Status = PhoneStatus.Stopped;
                row.ApplyTelemetry(null);
                RunningCount = _allRows.Count(r => r.IsRunning);
                StatusMessage = $"Đã dừng '{row.Name}'.";
                PhoneStopped?.Invoke(this, row.Id);
            });
        }
        catch (Exception ex)
        {
            ShowError($"Không thể dừng '{row.Name}'", ex.Message);
        }
        finally
        {
            _dispatchToUi(() =>
            {
                var session = _phoneManager.GetSession(row.Id);
                row.Status = session?.Status ?? PhoneStatus.Stopped;
                if (!row.IsRunning)
                {
                    row.ApplyTelemetry(null);
                }

                RunningCount = _allRows.Count(r => r.IsRunning);
                row.IsStopping = false;
                row.IsBusy = false;
            });
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task RebootPhoneAsync(PhoneRowViewModel? row)
    {
        if (row is null || row.IsBusy) return;
        _dispatchToUi(() => row.IsBusy = true);
        try
        {
            var session = await _phoneManager.RebootAsync(row.Id).ConfigureAwait(false);
            var tel = await _phoneManager.GetTelemetryAsync(row.Id).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                row.Status = session.Status;
                row.ApplyTelemetry(tel);
                StatusMessage = $"Đã khởi động lại '{row.Name}'.";
            });
        }
        catch (Exception ex)
        {
            ShowError($"Không thể khởi động lại '{row.Name}'", ex.Message);
        }
        finally
        {
            _dispatchToUi(() => row.IsBusy = false);
        }
    }

    [RelayCommand]
    public async Task OpenScreenAsync(PhoneRowViewModel? row)
    {
        if (row is null) return;
        if (!row.IsRunning)
        {
            ShowError("Thiết bị chưa chạy", "Vui lòng bấm Mở để khởi động Cloud Phone trước khi mở màn hình điều khiển.");
            return;
        }

        var session = _phoneManager.GetSession(row.Id);
        var isAdb = session?.ControlEndpoint.StartsWith("adb://", StringComparison.OrdinalIgnoreCase) == true;
        if (isAdb && _scrcpyLauncher is not null)
        {
            var settings = GetCurrentRedroidSettings();
            if (settings.UseScrcpyByDefault)
            {
                var opened = await TryOpenScrcpyInternalAsync(row, session!.ControlEndpoint, settings).ConfigureAwait(false);
                if (opened)
                {
                    return;
                }

                // Fallback cleanly to internal PNG VirtualPhoneScreenWindow with helpful hint.
                _dispatchToUi(() =>
                {
                    StatusMessage = "Chưa cài adb/scrcpy — mở màn hình PNG nội bộ (cài: sudo apt install -y adb scrcpy để đạt 60 FPS).";
                    ScreenRequested?.Invoke(this, row.Model);
                });
                return;
            }
        }

        _dispatchToUi(() => ScreenRequested?.Invoke(this, row.Model));
    }

    [RelayCommand]
    public async Task OpenScrcpyAsync(PhoneRowViewModel? row)
    {
        if (row is null) return;
        if (!row.IsRunning)
        {
            ShowError("Thiết bị chưa chạy", "Vui lòng bấm Mở để khởi động thiết bị Android trước khi mở Scrcpy.");
            return;
        }

        var session = _phoneManager.GetSession(row.Id);
        if (session is null || !session.ControlEndpoint.StartsWith("adb://", StringComparison.OrdinalIgnoreCase))
        {
            ShowError("Không hỗ trợ Scrcpy", "Scrcpy chỉ khả dụng cho thiết bị Android thật (endpoint adb://).");
            return;
        }

        if (_scrcpyLauncher is null)
        {
            ShowError("Scrcpy chưa được cấu hình", "Ứng dụng chưa khởi tạo dịch vụ ScrcpyLauncher.");
            return;
        }

        var settings = GetCurrentRedroidSettings();
        var opened = await TryOpenScrcpyInternalAsync(row, session.ControlEndpoint, settings).ConfigureAwait(false);
        if (!opened)
        {
            ShowError("Không tìm thấy adb / scrcpy", "Hãy cài đặt bằng lệnh: sudo apt install -y adb scrcpy để điều khiển mượt 60 FPS.");
        }
    }

    [RelayCommand]
    public void OpenControlPanel(PhoneRowViewModel? row)
    {
        if (row is null) return;
        if (!row.IsRunning)
        {
            ShowError("Thiết bị chưa chạy", "Vui lòng bấm Mở để khởi động Cloud Phone trước khi mở bảng điều khiển.");
            return;
        }

        _dispatchToUi(() => ScreenRequested?.Invoke(this, row.Model));
    }

    [RelayCommand]
    public async Task DeletePhoneAsync(PhoneRowViewModel? row)
    {
        if (row is null) return;
        try
        {
            if (row.IsRunning)
            {
                PhoneStopped?.Invoke(this, row.Id);
            }

            await _phoneManager.DeleteAsync(row.Id, force: true).ConfigureAwait(false);
            await LoadAsync().ConfigureAwait(false);
            _dispatchToUi(() => StatusMessage = $"Đã xóa '{row.Name}' và dọn sạch thư mục dữ liệu.");
        }
        catch (Exception ex)
        {
            ShowError($"Không thể xóa '{row.Name}'", ex.Message);
        }
    }

    [RelayCommand]
    public async Task StartSelectedAsync()
    {
        var targets = _allRows.Where(r => r.IsSelected && r.CanStart).ToArray();
        foreach (var row in targets)
        {
            await StartPhoneAsync(row).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    public async Task StopSelectedAsync()
    {
        var targets = _allRows.Where(r => r.IsSelected && r.CanStop).ToArray();
        foreach (var row in targets)
        {
            await StopPhoneAsync(row).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    public async Task DeleteSelectedAsync()
    {
        var targets = _allRows.Where(r => r.IsSelected).ToArray();
        if (targets.Length == 0) return;

        foreach (var row in targets)
        {
            if (row.IsRunning) PhoneStopped?.Invoke(this, row.Id);
            await _phoneManager.DeleteAsync(row.Id, force: true).ConfigureAwait(false);
        }

        await LoadAsync().ConfigureAwait(false);
        _dispatchToUi(() => StatusMessage = $"Đã xóa {targets.Length} thiết bị.");
    }

    [RelayCommand]
    public void OpenProvidersDialog() => IsProvidersDialogOpen = true;

    [RelayCommand]
    public void CloseProvidersDialog() => IsProvidersDialogOpen = false;

    [RelayCommand]
    public async Task SaveProviderSettingsAsync(PhoneProviderItemViewModel? item)
    {
        if (item is null || !item.IsRedroid) return;
        if (_providerRepository is null)
        {
            item.SaveStatusMessage = "Chưa cấu hình repository nhà cung cấp.";
            return;
        }

        var settings = RedroidProviderSettings.FromJson(item.Config.CredentialsJson);
        settings.ImageName = item.RedroidImageName?.Trim() ?? string.Empty;
        settings.GpuMode = item.RedroidGpuMode?.Trim().ToLowerInvariant() ?? RedroidProviderSettings.DefaultGpuMode;
        settings.ScrcpyMaxFps = item.RedroidScrcpyMaxFps;
        settings.ScrcpyBitrate = item.RedroidScrcpyBitrate?.Trim() ?? RedroidProviderSettings.DefaultScrcpyBitrate;
        settings.UseScrcpyByDefault = item.RedroidUseScrcpyByDefault;
        if (item.RedroidUseLightweightDisplay)
        {
            settings.ApplyLightweightPreset();
        }
        else
        {
            settings.ClearDisplayOverride();
        }

        var errors = settings.Validate();
        if (errors.Count > 0)
        {
            item.SaveStatusMessage = string.Join(" ", errors);
            return;
        }

        item.Config.CredentialsJson = settings.ToJson();
        await _providerRepository.UpdateAsync(item.Config).ConfigureAwait(false);
        _dispatchToUi(() => item.SaveStatusMessage =
            $"Đã lưu cấu hình Redroid ({settings.ImageName}, GPU={settings.GpuMode}, {settings.ScrcpyMaxFps} FPS / {settings.ScrcpyBitrate}).");
    }

    [RelayCommand]
    public async Task TestProviderAsync(PhoneProviderItemViewModel? item)
    {
        if (item is null || item.IsTesting) return;
        _dispatchToUi(() =>
        {
            item.IsTesting = true;
            item.TestResultMessage = string.Empty;
        });

        try
        {
            var result = await _phoneManager.TestProviderConnectionAsync(item.Id).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                item.TestSucceeded = result.Success;
                item.TestResultMessage = result.Message;
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                item.TestSucceeded = false;
                item.TestResultMessage = ex.Message;
            });
        }
        finally
        {
            _dispatchToUi(() => item.IsTesting = false);
        }
    }

    [RelayCommand]
    public void PrevPage()
    {
        if (CurrentPage > 1)
        {
            CurrentPage--;
            RefreshPageSlice();
        }
    }

    [RelayCommand]
    public void NextPage()
    {
        if (CurrentPage < TotalPages)
        {
            CurrentPage++;
            RefreshPageSlice();
        }
    }

    [RelayCommand]
    public void DismissErrorModal()
    {
        HasErrorModal = false;
        ErrorModalTitle = string.Empty;
        ErrorModalDetails = string.Empty;
    }

    public async Task RefreshTelemetryAsync()
    {
        var runningRows = _allRows.Where(r => r.IsRunning).ToArray();
        if (runningRows.Length == 0) return;

        foreach (var row in runningRows)
        {
            try
            {
                var tel = await _phoneManager.GetTelemetryAsync(row.Id).ConfigureAwait(false);
                _dispatchToUi(() => row.ApplyTelemetry(tel));
            }
            catch
            {
            }
        }
    }

    private async Task QuickCreateAsync(PhoneOsType osType)
    {
        try
        {
            var providerId = BuiltInPhoneProviders.SimulatedId;
            if (osType == PhoneOsType.Android)
            {
                var redroid = Providers.FirstOrDefault(p => p.ProviderType == PhoneProviderType.RedroidDocker);
                if (redroid is null)
                {
                    var all = await _phoneManager.GetProvidersAsync().ConfigureAwait(false);
                    var redroidEntry = all.FirstOrDefault(p => p.Config.ProviderType == PhoneProviderType.RedroidDocker);
                    if (redroidEntry.Config is { IsEnabled: true })
                    {
                        providerId = redroidEntry.Config.Id;
                    }
                }
                else if (redroid.IsEnabled)
                {
                    providerId = redroid.Id;
                }
            }

            var created = await _phoneManager.CreateAsync(new CreatePhoneProfileRequest
            {
                Name = string.Empty, // auto-filled with UUID v4 by PhoneManagerService
                OsType = osType,
                ProviderId = providerId,
            }).ConfigureAwait(false);

            await LoadAsync().ConfigureAwait(false);
            var modeLabel = providerId == BuiltInPhoneProviders.RedroidDockerId ? "Redroid" : "Simulated";
            _dispatchToUi(() => StatusMessage = $"Đã tạo nhanh {osType} ({modeLabel}): {created.DeviceSpec.DeviceName} ({created.Name[..8]}...).");
        }
        catch (Exception ex)
        {
            ShowError($"Tạo nhanh {osType} thất bại", ex.Message);
        }
    }

    private bool IsRedroidRow(PhoneRowViewModel row) =>
        row.Model.ProviderId == BuiltInPhoneProviders.RedroidDockerId ||
        Providers.Any(p => p.Id == row.Model.ProviderId && p.ProviderType == PhoneProviderType.RedroidDocker);

    private RedroidProviderSettings GetCurrentRedroidSettings()
    {
        var redroid = Providers.FirstOrDefault(p => p.ProviderType == PhoneProviderType.RedroidDocker);
        return redroid is null
            ? new RedroidProviderSettings()
            : RedroidProviderSettings.FromJson(redroid.Config.CredentialsJson);
    }

    private async Task<bool> TryOpenScrcpyInternalAsync(PhoneRowViewModel row, string endpoint, RedroidProviderSettings settings)
    {
        if (_scrcpyLauncher is null) return false;
        try
        {
            var avail = await _scrcpyLauncher.CheckAvailabilityAsync().ConfigureAwait(false);
            if (!avail.IsAvailable)
            {
                return false;
            }

            var session = await _scrcpyLauncher.OpenAsync(
                row.Model,
                endpoint,
                new ScrcpyLaunchOptions(settings.ScrcpyMaxFps, settings.ScrcpyBitrate)).ConfigureAwait(false);
            _dispatchToUi(() => StatusMessage = $"Đã mở Scrcpy 60 FPS cho '{row.Name}' ({session.Endpoint}).");
            return true;
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => StatusMessage = $"Lỗi mở Scrcpy: {ex.Message}");
            return false;
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        if (!_suppressFilterReload) ApplyFiltersAndPagination();
    }

    partial void OnSelectedOsFilterChanged(FilterOption<PhoneOsType?>? value)
    {
        if (!_suppressFilterReload) ApplyFiltersAndPagination();
    }

    partial void OnSelectedProviderFilterChanged(FilterOption<Guid?>? value)
    {
        if (!_suppressFilterReload) ApplyFiltersAndPagination();
    }

    partial void OnSelectedGroupFilterChanged(FilterOption<Guid?>? value)
    {
        if (!_suppressFilterReload) ApplyFiltersAndPagination();
    }

    partial void OnSelectedStatusFilterChanged(FilterOption<PhoneStatus?>? value)
    {
        if (!_suppressFilterReload) ApplyFiltersAndPagination();
    }

    partial void OnPageSizeChanged(int value)
    {
        if (!_suppressFilterReload) ApplyFiltersAndPagination();
    }

    partial void OnSelectAllCheckedChanged(bool value)
    {
        if (_suppressSelectionSync) return;
        _suppressSelectionSync = true;
        try
        {
            foreach (var row in PagedRows) row.IsSelected = value;
        }
        finally
        {
            _suppressSelectionSync = false;
        }

        UpdateSelectionStats();
    }

    private void ApplyFiltersAndPagination()
    {
        IEnumerable<PhoneRowViewModel> query = _allRows;

        var osFilter = SelectedOsFilter?.Value;
        if (osFilter.HasValue)
        {
            query = query.Where(r => r.OsType == osFilter.Value);
        }

        var providerFilter = SelectedProviderFilter?.Value;
        if (providerFilter.HasValue)
        {
            query = query.Where(r => r.Model.ProviderId == providerFilter.Value);
        }

        var groupFilter = SelectedGroupFilter?.Value;
        if (groupFilter.HasValue)
        {
            query = query.Where(r => r.Model.GroupId == groupFilter.Value);
        }

        var statusFilter = SelectedStatusFilter?.Value;
        if (statusFilter.HasValue)
        {
            query = query.Where(r => r.Status == statusFilter.Value);
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var term = SearchText.Trim();
            query = query.Where(r =>
                r.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                r.ModelSummary.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (r.Model.Notes?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        _filteredRows = query.ToList();
        FilteredCount = _filteredRows.Count;
        var safePageSize = PageSize > 0 ? PageSize : 20;
        TotalPages = Math.Max(1, (int)Math.Ceiling((double)FilteredCount / safePageSize));
        CurrentPage = Math.Clamp(CurrentPage, 1, TotalPages);
        RefreshPageSlice();
    }

    private void RefreshPageSlice()
    {
        var safePageSize = PageSize > 0 ? PageSize : 20;
        var skip = (CurrentPage - 1) * safePageSize;
        var slice = _filteredRows.Skip(skip).Take(safePageSize).ToArray();

        PagedRows.Clear();
        for (var i = 0; i < slice.Length; i++)
        {
            slice[i].Index = skip + i + 1;
            PagedRows.Add(slice[i]);
        }

        UpdateSelectionStats();
        OnPropertyChanged(nameof(PaginationSummary));
        OnPropertyChanged(nameof(CanGoPrevPage));
        OnPropertyChanged(nameof(CanGoNextPage));
    }

    private void UpdateSelectionStats()
    {
        SelectedCount = _allRows.Count(r => r.IsSelected);
        OnPropertyChanged(nameof(HasSelectedRows));
    }

    private void ShowError(string title, string details) =>
        _dispatchToUi(() =>
        {
            ErrorModalTitle = title;
            ErrorModalDetails = details;
            HasErrorModal = true;
            StatusMessage = $"{title}: {details}";
        });

    /// <summary>
    /// Invokes progress callbacks directly without capturing a missing SynchronizationContext
    /// after <c>ConfigureAwait(false)</c>, preventing out-of-order ThreadPool progress delivery.
    /// </summary>
    private sealed class DispatchProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
