using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.Services;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class ProfilesDashboardViewModel : ViewModelBase, IDisposable
{
    private readonly IProfileRepository _profileRepository;
    private readonly IGroupRepository _groupRepository;
    private readonly ITagRepository _tagRepository;
    private readonly IProxyRepository _proxyRepository;
    private readonly IBrowserCoreRepository _coreRepository;
    private readonly IExtensionRepository _extensionRepository;
    private readonly IAppSettingsRepository? _settingsRepository;
    private readonly IProfileStorageService _profileStorage;
    private readonly IBrowserLauncher _browserLauncher;
    private readonly IWindowManager? _windowManager;
    private readonly ICloudSyncService? _cloudSyncService;
    private readonly IAutoProfileConfigurator? _autoProfileConfigurator;
    private readonly IBrowserDependencyService? _browserDependencyService;
    private readonly Func<string, Task<bool>>? _clipboardWriter;
    private readonly IProxyCheckerService? _proxyChecker;
    private readonly IVpnProfileRepository? _vpnProfileRepository;
    private readonly IVpnCheckerService? _vpnChecker;
    private readonly ISingBoxEngineManager? _singBoxEngineManager;
    private readonly IProfileBulkTransferService? _bulkTransfer;
    private readonly IProfileCacheCleanerService? _cacheCleaner;
    private readonly IProxyAutoAssignService? _proxyAutoAssign;
    private readonly Func<Task<string?>>? _bulkImportFilePicker;
    private readonly Func<string, string, Task<string?>>? _bulkExportFilePicker;
    private readonly Func<Task<string?>>? _cookieOpenFilePicker;
    private readonly Func<string, Task<string?>>? _cookieSaveFilePicker;
    private readonly Func<Task<string?>>? _folderPicker;
    private readonly Func<ScreenWorkArea> _screenWorkAreaProvider;
    private readonly Action<Action> _dispatchToUi;
    private readonly Action<string>? _openFolderAction;
    private readonly Action? _openSettingsAction;

    private readonly List<ProfileRowViewModel> _allRows = [];
    private readonly List<ProfileRowViewModel> _trashRows = [];
    private readonly Dictionary<Guid, Profile> _profilesById = [];
    private readonly Dictionary<Guid, ProxyServer> _proxiesById = [];
    private readonly Dictionary<Guid, VpnProfile> _vpnsById = [];
    private WindowLayoutOptions _tilingOptions = new();
    private bool _updatingSelection;
    private bool _disposed;

    private enum PendingDeleteActionMode
    {
        SoftDelete = 0,
        PermanentDelete = 1,
        EmptyTrash = 2,
    }

    private PendingDeleteActionMode _pendingDeleteMode = PendingDeleteActionMode.SoftDelete;

    public ProfilesDashboardViewModel(
        IProfileRepository profileRepository,
        IGroupRepository groupRepository,
        ITagRepository tagRepository,
        IProxyRepository proxyRepository,
        IBrowserCoreRepository coreRepository,
        IExtensionRepository extensionRepository,
        IProfileStorageService profileStorage,
        IBrowserLauncher browserLauncher,
        Action<Action>? dispatchToUi = null,
        IAppSettingsRepository? settingsRepository = null,
        IFingerprintGenerator? fingerprintGenerator = null,
        IWindowManager? windowManager = null,
        Func<ScreenWorkArea>? screenWorkAreaProvider = null,
        IWindowSynchronizer? windowSynchronizer = null,
        ICloudSyncService? cloudSyncService = null,
        IAutoProfileConfigurator? autoProfileConfigurator = null,
        IBrowserDependencyService? browserDependencyService = null,
        Func<string, Task<bool>>? clipboardWriter = null,
        IProxyCheckerService? proxyChecker = null,
        IProfileBulkTransferService? bulkTransfer = null,
        IProfileCacheCleanerService? cacheCleaner = null,
        IProxyAutoAssignService? proxyAutoAssign = null,
        Func<Task<string?>>? bulkImportFilePicker = null,
        Func<string, string, Task<string?>>? bulkExportFilePicker = null,
        Func<Task<string?>>? cookieOpenFilePicker = null,
        Func<string, Task<string?>>? cookieSaveFilePicker = null,
        Func<Task<string?>>? folderPicker = null,
        IVpnProfileRepository? vpnProfileRepository = null,
        IVpnCheckerService? vpnChecker = null,
        ISingBoxEngineManager? singBoxEngineManager = null,
        Action? navigateToVpnVaultAction = null,
        IVpnAutoConfigurator? vpnAutoConfigurator = null,
        ICloudflareWarpProvisioner? warpProvisioner = null,
        IVpnConfigParser? vpnConfigParser = null,
        Func<Task>? onVpnVaultChanged = null,
        Action<string>? openFolderAction = null,
        Action? openSettingsAction = null)
    {
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(groupRepository);
        ArgumentNullException.ThrowIfNull(tagRepository);
        ArgumentNullException.ThrowIfNull(proxyRepository);
        ArgumentNullException.ThrowIfNull(coreRepository);
        ArgumentNullException.ThrowIfNull(extensionRepository);
        ArgumentNullException.ThrowIfNull(profileStorage);
        ArgumentNullException.ThrowIfNull(browserLauncher);

        _profileRepository = profileRepository;
        _groupRepository = groupRepository;
        _tagRepository = tagRepository;
        _proxyRepository = proxyRepository;
        _vpnProfileRepository = vpnProfileRepository;
        _vpnChecker = vpnChecker;
        _singBoxEngineManager = singBoxEngineManager;
        _coreRepository = coreRepository;
        _extensionRepository = extensionRepository;
        _settingsRepository = settingsRepository;
        _profileStorage = profileStorage;
        _browserLauncher = browserLauncher;
        _windowManager = windowManager;
        _cloudSyncService = cloudSyncService;
        _autoProfileConfigurator = autoProfileConfigurator;
        _browserDependencyService = browserDependencyService;
        _clipboardWriter = clipboardWriter;
        _proxyChecker = proxyChecker;
        _bulkTransfer = bulkTransfer;
        _cacheCleaner = cacheCleaner;
        _proxyAutoAssign = proxyAutoAssign;
        _bulkImportFilePicker = bulkImportFilePicker;
        _bulkExportFilePicker = bulkExportFilePicker;
        _cookieOpenFilePicker = cookieOpenFilePicker;
        _cookieSaveFilePicker = cookieSaveFilePicker;
        _folderPicker = folderPicker;
        _screenWorkAreaProvider = screenWorkAreaProvider ?? (() => new ScreenWorkArea(0, 0, 1920, 1080));
        _dispatchToUi = dispatchToUi ?? (action => action());
        _openFolderAction = openFolderAction;
        _openSettingsAction = openSettingsAction;

        if (windowSynchronizer is not null)
        {
            WindowSync = new WindowSyncViewModel(
                windowSynchronizer,
                browserLauncher,
                () => _allRows.Where(r => r.IsRunning).ToArray(),
                _dispatchToUi);
            WindowSync.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(WindowSyncViewModel.IsActive))
                {
                    OnPropertyChanged(nameof(IsSyncActive));
                }
            };
        }

        if (settingsRepository is not null && fingerprintGenerator is not null)
        {
            Editor = new ProfileEditorViewModel(
                profileRepository,
                groupRepository,
                tagRepository,
                proxyRepository,
                coreRepository,
                extensionRepository,
                settingsRepository,
                profileStorage,
                fingerprintGenerator,
                onSaved: LoadAsync,
                dispatchToUi: _dispatchToUi,
                autoProfileConfigurator: autoProfileConfigurator,
                browserDependencyService: browserDependencyService,
                clipboardWriter: clipboardWriter,
                vpnProfileRepository: vpnProfileRepository,
                vpnChecker: vpnChecker,
                navigateToVpnVaultAction: navigateToVpnVaultAction,
                vpnAutoConfigurator: vpnAutoConfigurator,
                warpProvisioner: warpProvisioner,
                vpnConfigParser: vpnConfigParser,
                onVpnVaultChanged: onVpnVaultChanged);
        }

        if (autoProfileConfigurator is not null)
        {
            QuickAutoProfile = new QuickAutoProfileViewModel(
                autoProfileConfigurator,
                groupRepository,
                onCreated: LoadAsync,
                dispatchToUi: _dispatchToUi);
        }

        EngineFilters =
        [
            new("Tất cả trình duyệt", null),
            new("Chrome", BrowserEngineType.Chrome),
            new("Edge", BrowserEngineType.Edge),
            new("Brave", BrowserEngineType.Brave),
            new("Cốc Cốc", BrowserEngineType.CocCoc),
            new("Core nhẹ", BrowserEngineType.PortableChromium),
        ];

        StatusFilters =
        [
            new("Tất cả trạng thái", null),
            new("Đang mở", ProfileStatus.Running),
            new("Đã dừng", ProfileStatus.Stopped),
            new("Lỗi", ProfileStatus.Error),
        ];

        PageSizeOptions =
        [
            new("10 dòng/trang", 10),
            new("20 dòng/trang", 20),
            new("50 dòng/trang", 50),
            new("100 dòng/trang", 100),
        ];

        _selectedEngineFilter = EngineFilters[0];
        _selectedStatusFilter = StatusFilters[0];
        _selectedPageSizeOption = PageSizeOptions[1]; // 20 dòng/trang mặc định

        GroupFilters.Add(new("Tất cả nhóm", null));
        TagFilters.Add(new("Tất cả thẻ", null));
        _selectedGroupFilter = GroupFilters[0];
        _selectedTagFilter = TagFilters[0];

        _browserLauncher.SessionStopped += OnSessionStopped;
    }

    private Guid[]? _pendingSingleDeleteIds;

    public ObservableCollection<ProfileRowViewModel> FilteredProfiles { get; } = [];
    public ObservableCollection<ProfileRowViewModel> PagedProfiles { get; } = [];
    public ObservableCollection<FilterOption<Guid?>> GroupFilters { get; } = [];
    public ObservableCollection<FilterOption<Guid?>> TagFilters { get; } = [];
    public IReadOnlyList<FilterOption<BrowserEngineType?>> EngineFilters { get; }
    public IReadOnlyList<FilterOption<ProfileStatus?>> StatusFilters { get; }
    public IReadOnlyList<FilterOption<int>> PageSizeOptions { get; }
    public ProfileEditorViewModel? Editor { get; }
    public bool HasEditor => Editor is not null;
    public QuickAutoProfileViewModel? QuickAutoProfile { get; }
    public DependencyDownloadViewModel DependencyDownload { get; } = new();
    public bool HasAutoProfileConfigurator => _autoProfileConfigurator is not null;
    public bool HasCloudSync => _cloudSyncService is not null;
    public bool HasBulkTransfer => _bulkTransfer is not null;
    public bool HasCacheCleaner => _cacheCleaner is not null;
    public bool HasProxyAutoAssign => _proxyAutoAssign is not null;
    public bool HasNoProfiles => TotalCount == 0;
    public bool ShowEmptyLibraryState => !IsTabTrash && TotalCount == 0 && !IsLoading;
    public bool ShowEmptyFilterState => !IsTabTrash && TotalCount > 0 && FilteredProfiles.Count == 0;
    public bool ShowEmptyTrashState => IsTabTrash && FilteredProfiles.Count == 0 && !IsLoading;
    public bool ShowActiveBulkActions => HasSelection && !IsTabTrash;
    public bool HasTrashItems => TrashCount > 0;
    public WindowSyncViewModel? WindowSync { get; }
    public bool IsSyncActive => WindowSync?.IsActive ?? false;

    [RelayCommand]
    public void OpenWindowSync() => WindowSync?.Open();

    [RelayCommand]
    public async Task QuickCreateOneProfileAsync()
    {
        if (_autoProfileConfigurator is null)
        {
            if (Editor is not null)
            {
                await Editor.OpenForCreateAsync().ConfigureAwait(false);
            }

            return;
        }

        try
        {
            var result = await _autoProfileConfigurator.CreateQuickProfilesAsync(new AutoProfileRequest
            {
                Count = 1,
                NamePrefix = string.Empty,
                GroupId = SelectedGroupFilter?.Value,
                ProxyMode = AutoProfileProxyMode.BalancedLiveProxies,
            }).ConfigureAwait(false);

            await LoadAsync().ConfigureAwait(false);
            _dispatchToUi(() => FeedbackMessage = result.SummaryMessage);
        }
        catch (InvalidOperationException ex)
        {
            _dispatchToUi(() => FeedbackMessage = ex.Message);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Không thể tạo nhanh profile: {ex.Message}");
        }
    }

    [RelayCommand]
    public Task OpenQuickBatchDialogAsync() =>
        QuickAutoProfile is not null ? QuickAutoProfile.OpenAsync() : Task.CompletedTask;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedGroupFilter;

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedTagFilter;

    [ObservableProperty]
    private FilterOption<BrowserEngineType?>? _selectedEngineFilter;

    [ObservableProperty]
    private FilterOption<ProfileStatus?>? _selectedStatusFilter;

    [ObservableProperty]
    private bool _selectAllVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(ShowActiveBulkActions))]
    [NotifyPropertyChangedFor(nameof(SelectionSummary))]
    private int _selectedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrashTabLabel))]
    [NotifyPropertyChangedFor(nameof(HasTrashItems))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyTrashState))]
    private int _trashCount;

    public string TrashTabLabel => $"Thùng rác ({TrashCount})";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunningProgressPercent))]
    private int _totalCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunningProgressPercent))]
    private int _runningCount;

    [ObservableProperty]
    private int _stoppedCount;

    [ObservableProperty]
    private int _liveProxyCount;

    [ObservableProperty]
    private string _totalRamDisplay = "0.0 MB";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTabAll))]
    [NotifyPropertyChangedFor(nameof(IsTabRunning))]
    [NotifyPropertyChangedFor(nameof(IsTabGroup))]
    [NotifyPropertyChangedFor(nameof(IsTabTag))]
    [NotifyPropertyChangedFor(nameof(IsTabTrash))]
    [NotifyPropertyChangedFor(nameof(ShowQuickGroupStrip))]
    [NotifyPropertyChangedFor(nameof(ShowQuickTagStrip))]
    [NotifyPropertyChangedFor(nameof(ShowTrashActionsStrip))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyLibraryState))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyFilterState))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyTrashState))]
    [NotifyPropertyChangedFor(nameof(ShowActiveBulkActions))]
    private DashboardQuickTab _selectedQuickTab = DashboardQuickTab.All;

    [ObservableProperty]
    private bool _isFilterPanelOpen;

    [ObservableProperty]
    private FilterOption<int> _selectedPageSizeOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPreviousPage))]
    [NotifyPropertyChangedFor(nameof(CanGoNextPage))]
    [NotifyPropertyChangedFor(nameof(PageIndicatorText))]
    private int _currentPage = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPreviousPage))]
    [NotifyPropertyChangedFor(nameof(CanGoNextPage))]
    [NotifyPropertyChangedFor(nameof(PageIndicatorText))]
    private int _totalPages = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilteredCountSummary))]
    private int _filteredCount;

    [ObservableProperty]
    private string _goToPageText = "1";

    public double RunningProgressPercent => TotalCount > 0 ? Math.Clamp(RunningCount * 100d / TotalCount, 0d, 100d) : 0d;
    public bool IsTabAll => SelectedQuickTab == DashboardQuickTab.All;
    public bool IsTabRunning => SelectedQuickTab == DashboardQuickTab.Running;
    public bool IsTabGroup => SelectedQuickTab == DashboardQuickTab.Group;
    public bool IsTabTag => SelectedQuickTab == DashboardQuickTab.Tag;
    public bool IsTabTrash => SelectedQuickTab == DashboardQuickTab.Trash;
    public bool ShowQuickGroupStrip => SelectedQuickTab == DashboardQuickTab.Group;
    public bool ShowQuickTagStrip => SelectedQuickTab == DashboardQuickTab.Tag;
    public bool ShowTrashActionsStrip => SelectedQuickTab == DashboardQuickTab.Trash;
    public bool CanGoPreviousPage => CurrentPage > 1;
    public bool CanGoNextPage => CurrentPage < TotalPages;
    public string PageIndicatorText => $"{CurrentPage} / {TotalPages}";
    public string FilteredCountSummary => $"{FilteredCount} bản ghi";

    [RelayCommand]
    public void ToggleFilterPanel() => IsFilterPanelOpen = !IsFilterPanelOpen;

    [RelayCommand]
    public void SelectQuickTab(DashboardQuickTab tab)
    {
        var wasTrash = SelectedQuickTab == DashboardQuickTab.Trash;
        SelectedQuickTab = tab;
        var isTrash = tab == DashboardQuickTab.Trash;
        if (wasTrash != isTrash)
        {
            ClearSelection();
        }

        switch (tab)
        {
            case DashboardQuickTab.All:
                SelectedStatusFilter = StatusFilters[0];
                break;
            case DashboardQuickTab.Running:
                SelectedStatusFilter = StatusFilters.FirstOrDefault(s => s.Value == ProfileStatus.Running) ?? StatusFilters[0];
                break;
            case DashboardQuickTab.Group:
            case DashboardQuickTab.Tag:
            case DashboardQuickTab.Trash:
                SelectedStatusFilter = StatusFilters[0];
                break;
        }

        CurrentPage = 1;
        ApplyFilters();
    }

    [RelayCommand]
    public void PreviousPage()
    {
        if (CurrentPage <= 1)
        {
            return;
        }

        CurrentPage--;
        RebuildCurrentPage();
    }

    [RelayCommand]
    public void NextPage()
    {
        if (CurrentPage >= TotalPages)
        {
            return;
        }

        CurrentPage++;
        RebuildCurrentPage();
    }

    [RelayCommand]
    public void GoToPage()
    {
        if (!InputValidationHelper.ValidatePageJump(GoToPageText, TotalPages, CurrentPage, out var target, out var error))
        {
            CurrentPage = target;
            GoToPageText = CurrentPage.ToString();
            FeedbackMessage = error;
            RebuildCurrentPage();
            return;
        }

        CurrentPage = target;
        RebuildCurrentPage();
    }

    partial void OnSelectedPageSizeOptionChanged(FilterOption<int> value)
    {
        CurrentPage = 1;
        RebuildCurrentPage();
    }

    [ObservableProperty]
    private int _groupCount;

    [ObservableProperty]
    private int _proxyCount;

    [ObservableProperty]
    private int _extensionCount;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isDeleteConfirmationOpen;

    [ObservableProperty]
    private int _pendingDeleteCount;

    [ObservableProperty]
    private string _pendingDeleteMessage = string.Empty;

    [ObservableProperty]
    private string _pendingDeleteTitle = "Xác nhận xóa hồ sơ";

    [ObservableProperty]
    private string _pendingDeleteConfirmText = "Chuyển vào Thùng rác";

    [ObservableProperty]
    private int _tileRows = 2;

    [ObservableProperty]
    private int _tileColumns = 2;

    [ObservableProperty]
    private string _feedbackMessage = string.Empty;

    [ObservableProperty]
    private bool _hasLaunchError;

    [ObservableProperty]
    private string _launchErrorTitle = string.Empty;

    [ObservableProperty]
    private string _launchErrorDetails = string.Empty;

    [RelayCommand]
    public void DismissLaunchError()
    {
        HasLaunchError = false;
        LaunchErrorTitle = string.Empty;
        LaunchErrorDetails = string.Empty;
    }

    [RelayCommand]
    public async Task CopyLaunchErrorAsync()
    {
        if (string.IsNullOrWhiteSpace(LaunchErrorDetails))
        {
            return;
        }

        var copied = false;
        if (_clipboardWriter is not null)
        {
            try
            {
                copied = await _clipboardWriter(LaunchErrorDetails).ConfigureAwait(false);
            }
            catch
            {
                copied = false;
            }
        }

        _dispatchToUi(() => FeedbackMessage = copied
            ? "Đã sao chép chi tiết lỗi."
            : "Không sao chép tự động được nội dung lỗi.");
    }

    private void ShowLaunchError(string title, string details)
    {
        LaunchErrorTitle = title;
        LaunchErrorDetails = details;
        HasLaunchError = true;
        FeedbackMessage = details;
    }

    public bool HasSelection => SelectedCount > 0;
    public string SelectionSummary => $"Đã chọn {SelectedCount} hồ sơ";

    public void ApplyTilingOptions(WindowLayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _tilingOptions = options;
        TileRows = Math.Max(1, options.Rows);
        TileColumns = Math.Max(1, options.Columns);
    }

    [RelayCommand]
    public Task TileAutoGridAsync() => ArrangeRunningWindowsAsync(WindowLayoutMode.AutoGrid);

    [RelayCommand]
    public Task TileCustomGridAsync() => ArrangeRunningWindowsAsync(WindowLayoutMode.CustomGrid);

    [RelayCommand]
    public Task TileCascadeAsync() => ArrangeRunningWindowsAsync(WindowLayoutMode.Cascade);

    private async Task ArrangeRunningWindowsAsync(WindowLayoutMode mode)
    {
        if (_windowManager is null)
        {
            FeedbackMessage = "Trình quản lý cửa sổ chưa được cấu hình.";
            return;
        }

        var selectedRunning = _allRows.Where(r => r.IsSelected && r.IsRunning).ToArray();
        var targetsRows = selectedRunning.Length > 0
            ? selectedRunning
            : _allRows.Where(r => r.IsRunning).ToArray();

        if (targetsRows.Length == 0)
        {
            FeedbackMessage = "Không có hồ sơ đang mở để xếp cửa sổ.";
            return;
        }

        var snapshots = _browserLauncher.GetProcessSnapshots().ToDictionary(s => s.ProfileId);
        var targets = new List<WindowTarget>(targetsRows.Length);
        foreach (var row in targetsRows)
        {
            var session = _browserLauncher.GetSession(row.Id);
            if (session is null)
            {
                continue;
            }

            var pgid = snapshots.TryGetValue(row.Id, out var snap) ? snap.ProcessGroupId : null;
            targets.Add(new WindowTarget(row.Id, session.ProcessId, pgid));
        }

        if (targets.Count == 0)
        {
            FeedbackMessage = "Không có phiên trình duyệt đang hoạt động để xếp cửa sổ.";
            return;
        }

        var options = new WindowLayoutOptions
        {
            Mode = mode,
            Rows = Math.Max(1, TileRows),
            Columns = Math.Max(1, TileColumns),
            Padding = _tilingOptions.Padding,
            Gap = _tilingOptions.Gap,
            CascadeOffsetX = _tilingOptions.CascadeOffsetX,
            CascadeOffsetY = _tilingOptions.CascadeOffsetY,
            CascadeWidthRatio = _tilingOptions.CascadeWidthRatio,
            CascadeHeightRatio = _tilingOptions.CascadeHeightRatio,
        };

        var workArea = _screenWorkAreaProvider();
        var result = await _windowManager.ArrangeWindowsAsync(targets, workArea, options).ConfigureAwait(false);
        _dispatchToUi(() =>
            FeedbackMessage = string.IsNullOrWhiteSpace(result.Message)
                ? $"Đã xếp {result.ArrangedCount}/{result.RequestedCount} cửa sổ ({mode})."
                : result.Message);
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilters();
    partial void OnSelectedGroupFilterChanged(FilterOption<Guid?>? value) => ApplyFilters();
    partial void OnSelectedTagFilterChanged(FilterOption<Guid?>? value) => ApplyFilters();
    partial void OnSelectedEngineFilterChanged(FilterOption<BrowserEngineType?>? value) => ApplyFilters();
    partial void OnSelectedStatusFilterChanged(FilterOption<ProfileStatus?>? value) => ApplyFilters();

    partial void OnSelectAllVisibleChanged(bool value)
    {
        if (_updatingSelection)
        {
            return;
        }

        _updatingSelection = true;
        try
        {
            foreach (var row in FilteredProfiles)
            {
                row.IsSelected = value;
            }
        }
        finally
        {
            _updatingSelection = false;
        }

        RecalculateSelection();
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var profiles = await _profileRepository.GetAllAsync().ConfigureAwait(false);
            var trashedProfiles = await _profileRepository.GetDeletedAsync().ConfigureAwait(false);
            var groups = await _groupRepository.GetAllAsync().ConfigureAwait(false);
            var tags = await _tagRepository.GetAllAsync().ConfigureAwait(false);
            var proxies = await _proxyRepository.GetAllAsync().ConfigureAwait(false);
            var vpns = _vpnProfileRepository is not null
                ? await _vpnProfileRepository.GetAllAsync().ConfigureAwait(false)
                : [];
            var extensions = await _extensionRepository.GetAllAsync().ConfigureAwait(false);

            var tagIdsByProfile = new Dictionary<Guid, IReadOnlyList<Guid>>();
            foreach (var profile in profiles)
            {
                tagIdsByProfile[profile.Id] = await _profileRepository.GetTagIdsAsync(profile.Id).ConfigureAwait(false);
            }

            foreach (var profile in trashedProfiles)
            {
                tagIdsByProfile[profile.Id] = await _profileRepository.GetTagIdsAsync(profile.Id).ConfigureAwait(false);
            }

            var snapshots = _browserLauncher.GetProcessSnapshots().ToDictionary(s => s.ProfileId);
            var activeSessions = _browserLauncher.ActiveSessions.Select(s => s.ProfileId).ToHashSet();

            // Resource-package readiness is per browser type: a type whose package
            // has not been downloaded yet shows a hint and downloads on first launch.
            var readyByEngine = new Dictionary<BrowserEngineType, bool>();
            if (_browserDependencyService is not null)
            {
                foreach (var engine in profiles.Select(pr => pr.BrowserEngine).Distinct())
                {
                    var engineStatus = await _browserDependencyService.IsEngineReadyAsync(engine).ConfigureAwait(false);
                    readyByEngine[engine] = engineStatus.IsReady;
                }
            }

            _dispatchToUi(() =>
            {
                var prevSelected = _allRows.Where(r => r.IsSelected).Select(r => r.Id).ToHashSet();
                var prevGroupId = SelectedGroupFilter?.Value;
                var prevTagId = SelectedTagFilter?.Value;

                _profilesById.Clear();
                foreach (var p in profiles)
                {
                    _profilesById[p.Id] = p;
                }

                _proxiesById.Clear();
                foreach (var pr in proxies)
                {
                    _proxiesById[pr.Id] = pr;
                }

                _vpnsById.Clear();
                foreach (var v in vpns)
                {
                    _vpnsById[v.Id] = v;
                }

                var groupNames = groups.ToDictionary(g => g.Id, g => g.Name);
                var tagNamesMap = tags.ToDictionary(t => t.Id, t => t.Name);

                RebuildNamedFilters(GroupFilters, "Tất cả nhóm", groups.Select(g => new FilterOption<Guid?>(g.Name, g.Id)));
                SelectedGroupFilter = GroupFilters.FirstOrDefault(o => o.Value == prevGroupId) ?? GroupFilters[0];

                RebuildNamedFilters(TagFilters, "Tất cả thẻ", tags.Select(t => new FilterOption<Guid?>(t.Name, t.Id)));
                SelectedTagFilter = TagFilters.FirstOrDefault(o => o.Value == prevTagId) ?? TagFilters[0];

                _allRows.Clear();
                foreach (var profile in profiles)
                {
                    _allRows.Add(CreateProfileRow(profile, groupNames, tagNamesMap, tagIdsByProfile, activeSessions, snapshots, readyByEngine, prevSelected));
                }

                _trashRows.Clear();
                foreach (var profile in trashedProfiles)
                {
                    _trashRows.Add(CreateProfileRow(profile, groupNames, tagNamesMap, tagIdsByProfile, activeSessions, snapshots, readyByEngine, prevSelected));
                }

                GroupCount = groups.Count;
                ProxyCount = proxies.Count;
                LiveProxyCount = proxies.Count(p => p.Status == ProxyStatus.Online && p.ProxyType != ProxyType.Direct);
                ExtensionCount = extensions.Count;

                ApplyFilters();
                RecalculateCounts();
                FeedbackMessage = $"Đã tải {_allRows.Count} hồ sơ ({_trashRows.Count} trong Thùng rác).";
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Không tải được danh sách hồ sơ: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsLoading = false);
        }
    }

    public void RefreshTelemetry()
    {
        if (_disposed)
        {
            return;
        }

        var snapshots = _browserLauncher.GetProcessSnapshots().ToDictionary(s => s.ProfileId);
        var activeIds = _browserLauncher.ActiveSessions.Select(s => s.ProfileId).ToHashSet();

        _dispatchToUi(() =>
        {
            var statusChanged = false;
            foreach (var row in _allRows)
            {
                if (row.IsBusy)
                {
                    continue;
                }

                if (activeIds.Contains(row.Id))
                {
                    if (row.Status != ProfileStatus.Running)
                    {
                        row.Status = ProfileStatus.Running;
                        statusChanged = true;
                    }

                    row.RamBytes = snapshots.TryGetValue(row.Id, out var snap) ? snap.MemoryBytes : 0L;
                    row.IsOverMemoryLimit = snap?.IsOverMemoryLimit ?? false;
                }
                else if (row.Status == ProfileStatus.Running)
                {
                    row.Status = ProfileStatus.Stopped;
                    row.RamBytes = 0L;
                    row.IsOverMemoryLimit = false;
                    statusChanged = true;
                }
            }

            RecalculateCounts();
            if (statusChanged && SelectedStatusFilter?.Value is not null)
            {
                ApplyFilters();
            }
        });
    }

    [RelayCommand]
    public void ClearFilters()
    {
        SearchQuery = string.Empty;
        SelectedQuickTab = DashboardQuickTab.All;
        SelectedGroupFilter = GroupFilters.FirstOrDefault();
        SelectedTagFilter = TagFilters.FirstOrDefault();
        SelectedEngineFilter = EngineFilters[0];
        SelectedStatusFilter = StatusFilters[0];
        CurrentPage = 1;
    }

    [RelayCommand]
    public void ClearSelection()
    {
        _updatingSelection = true;
        try
        {
            foreach (var row in _allRows)
            {
                row.IsSelected = false;
            }

            foreach (var row in _trashRows)
            {
                row.IsSelected = false;
            }

            SelectAllVisible = false;
        }
        finally
        {
            _updatingSelection = false;
        }

        RecalculateSelection();
    }

    [RelayCommand]
    public Task NewProfileAsync() =>
        Editor is not null ? Editor.OpenForCreateAsync() : Task.CompletedTask;

    public Task EditProfileAsync(ProfileRowViewModel row) =>
        Editor is not null ? Editor.OpenForEditAsync(row.Id) : Task.CompletedTask;

    public Task CloneProfileAsync(ProfileRowViewModel row) =>
        Editor is not null ? Editor.OpenForCloneAsync(row.Id) : Task.CompletedTask;

    public async Task RotateProfileProxyAsync(ProfileRowViewModel row)
    {
        if (_proxyChecker is null)
        {
            _dispatchToUi(() => FeedbackMessage = "Dịch vụ kiểm tra/đổi IP Proxy chưa được cấu hình.");
            return;
        }

        if (!_profilesById.TryGetValue(row.Id, out var profile) || !profile.ProxyId.HasValue)
        {
            _dispatchToUi(() => FeedbackMessage = $"Hồ sơ '{row.Name}' chưa gắn Proxy.");
            return;
        }

        var proxyId = profile.ProxyId.Value;
        _dispatchToUi(() => FeedbackMessage = $"Đang đổi IP Proxy cho '{row.Name}'...");

        try
        {
            var result = await _proxyChecker.RotateIpAsync(proxyId).ConfigureAwait(false);
            if (result.Success)
            {
                var updatedProxy = await _proxyRepository.GetByIdAsync(proxyId).ConfigureAwait(false);
                _dispatchToUi(() =>
                {
                    if (updatedProxy is not null)
                    {
                        _proxiesById[proxyId] = updatedProxy;
                    }

                    FeedbackMessage = $"Đã đổi IP Proxy cho '{row.Name}': {result.CheckResult?.ExitIp ?? "—"} ({result.CheckResult?.CountryCode ?? "N/A"}, {result.CheckResult?.LatencyMs ?? 0} ms).";
                });
            }
            else
            {
                _dispatchToUi(() => FeedbackMessage = result.ErrorMessage ?? $"Đổi IP Proxy cho '{row.Name}' thất bại.");
            }
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Lỗi đổi IP Proxy cho '{row.Name}': {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task RefreshCloudStatusesAsync()
    {
        if (_cloudSyncService is null || _allRows.Count == 0)
        {
            return;
        }

        try
        {
            var ids = _allRows.Select(r => r.Id).ToArray();
            var statuses = await _cloudSyncService.GetSyncStatusesAsync(ids).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                foreach (var row in _allRows)
                {
                    if (statuses.TryGetValue(row.Id, out var status))
                    {
                        ApplyCloudStatus(row, status);
                    }
                }

                FeedbackMessage = $"Đã làm mới trạng thái Cloud Sync cho {ids.Length} hồ sơ.";
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Không làm mới được trạng thái Cloud Sync: {ex.Message}");
        }
    }

    public async Task CloudPushProfileAsync(ProfileRowViewModel row)
    {
        if (_cloudSyncService is null || row.IsCloudBusy)
        {
            return;
        }

        _dispatchToUi(() =>
        {
            row.IsCloudBusy = true;
            row.CloudSyncState = ProfileCloudSyncState.Syncing;
            row.CloudSyncTooltip = $"Đang tải bản lưu trữ lên Cloud...";
        });

        try
        {
            var result = await _cloudSyncService.PushProfileAsync(row.Id).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                if (result.Success)
                {
                    row.CloudSyncState = ProfileCloudSyncState.Synced;
                    row.CloudSyncTooltip = result.Message;
                }
                else if (result.IsLockConflict)
                {
                    row.CloudSyncState = ProfileCloudSyncState.LockedByOther;
                    row.CloudSyncTooltip = result.Message;
                }
                else
                {
                    row.CloudSyncState = ProfileCloudSyncState.Error;
                    row.CloudSyncTooltip = result.Message;
                }

                FeedbackMessage = result.Message;
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                row.CloudSyncState = ProfileCloudSyncState.Error;
                row.CloudSyncTooltip = ex.Message;
                FeedbackMessage = $"Đẩy Cloud thất bại cho '{row.Name}': {ex.Message}";
            });
        }
        finally
        {
            _dispatchToUi(() => row.IsCloudBusy = false);
        }
    }

    public async Task CloudPullProfileAsync(ProfileRowViewModel row)
    {
        if (_cloudSyncService is null || row.IsCloudBusy)
        {
            return;
        }

        _dispatchToUi(() =>
        {
            row.IsCloudBusy = true;
            row.CloudSyncState = ProfileCloudSyncState.Syncing;
            row.CloudSyncTooltip = $"Đang tải bản lưu trữ từ Cloud...";
        });

        try
        {
            var result = await _cloudSyncService.PullProfileAsync(row.Id).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                if (result.Success)
                {
                    row.CloudSyncState = ProfileCloudSyncState.Synced;
                    row.CloudSyncTooltip = result.Message;
                }
                else if (result.IsLockConflict)
                {
                    row.CloudSyncState = ProfileCloudSyncState.LockedByOther;
                    row.CloudSyncTooltip = result.Message;
                }
                else
                {
                    row.CloudSyncState = ProfileCloudSyncState.Error;
                    row.CloudSyncTooltip = result.Message;
                }

                FeedbackMessage = result.Message;
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                row.CloudSyncState = ProfileCloudSyncState.Error;
                row.CloudSyncTooltip = ex.Message;
                FeedbackMessage = $"Kéo Cloud thất bại cho '{row.Name}': {ex.Message}";
            });
        }
        finally
        {
            _dispatchToUi(() => row.IsCloudBusy = false);
        }
    }

    [RelayCommand]
    public async Task CloudPushSelectedAsync()
    {
        if (_cloudSyncService is null)
        {
            return;
        }

        var targets = _allRows.Where(r => r.IsSelected && !r.IsCloudBusy).ToArray();
        if (targets.Length == 0)
        {
            return;
        }

        var succeeded = 0;
        string? lastError = null;
        foreach (var row in targets)
        {
            await CloudPushProfileAsync(row).ConfigureAwait(false);
            if (row.CloudSyncState == ProfileCloudSyncState.Synced)
            {
                succeeded++;
            }
            else
            {
                lastError = row.CloudSyncTooltip;
            }
        }

        _dispatchToUi(() =>
            FeedbackMessage = succeeded == targets.Length
                ? $"Đã đẩy {succeeded} hồ sơ đã chọn lên Cloud."
                : $"Đã đẩy {succeeded}/{targets.Length} hồ sơ. Vấn đề gần nhất: {lastError}");
    }

    [RelayCommand]
    public async Task CloudPullSelectedAsync()
    {
        if (_cloudSyncService is null)
        {
            return;
        }

        var targets = _allRows.Where(r => r.IsSelected && !r.IsCloudBusy).ToArray();
        if (targets.Length == 0)
        {
            return;
        }

        var succeeded = 0;
        string? lastError = null;
        foreach (var row in targets)
        {
            await CloudPullProfileAsync(row).ConfigureAwait(false);
            if (row.CloudSyncState == ProfileCloudSyncState.Synced)
            {
                succeeded++;
            }
            else
            {
                lastError = row.CloudSyncTooltip;
            }
        }

        _dispatchToUi(() =>
            FeedbackMessage = succeeded == targets.Length
                ? $"Đã kéo {succeeded} hồ sơ đã chọn từ Cloud."
                : $"Đã kéo {succeeded}/{targets.Length} hồ sơ. Vấn đề gần nhất: {lastError}");
    }

    [RelayCommand]
    public async Task ForceUnlockSelectedAsync()
    {
        if (_cloudSyncService is null)
        {
            return;
        }

        var targets = _allRows.Where(r => r.IsSelected).ToArray();
        if (targets.Length == 0)
        {
            return;
        }

        var succeeded = 0;
        foreach (var row in targets)
        {
            var result = await _cloudSyncService.ForceUnlockAsync(row.Id).ConfigureAwait(false);
            if (result.Success)
            {
                succeeded++;
                _dispatchToUi(() =>
                {
                    row.CloudSyncState = ProfileCloudSyncState.NotSynced;
                    row.CloudSyncTooltip = result.Message;
                });
            }
            else
            {
                _dispatchToUi(() => FeedbackMessage = result.Message);
            }
        }

        _dispatchToUi(() => FeedbackMessage = $"Đã mở khóa cưỡng bức {succeeded}/{targets.Length} hồ sơ đã chọn.");
    }

    private static void ApplyCloudStatus(ProfileRowViewModel row, ProfileSyncStatus status)
    {
        row.CloudSyncState = status.State;
        row.CloudSyncTooltip = string.IsNullOrWhiteSpace(status.Message)
            ? row.CloudSyncLabel
            : status.Message;
    }

    public async Task CopyUuidAsync(ProfileRowViewModel row)
    {
        var copied = false;
        if (_clipboardWriter is not null)
        {
            try
            {
                copied = await _clipboardWriter(row.UuidText).ConfigureAwait(false);
            }
            catch
            {
                copied = false;
            }
        }

        _dispatchToUi(() => FeedbackMessage = copied
            ? $"Đã sao chép UUID {row.UuidShortDisplay} của hồ sơ '{row.Name}'."
            : $"Không sao chép tự động được. UUID của '{row.Name}': {row.UuidText}");
    }

    public async Task PurgeProfileMemoryAsync(ProfileRowViewModel row)
    {
        if (!row.IsRunning)
        {
            return;
        }

        var beforeBytes = row.RamBytes;
        try
        {
            var purged = await _browserLauncher.PurgeMemoryAsync(row.Id).ConfigureAwait(false);
            var snap = _browserLauncher.GetProcessSnapshot(row.Id);
            _dispatchToUi(() =>
            {
                if (snap is not null)
                {
                    row.RamBytes = snap.MemoryBytes;
                    row.IsOverMemoryLimit = snap.IsOverMemoryLimit;
                }

                var beforeMb = beforeBytes / (1024d * 1024d);
                var afterMb = (snap?.MemoryBytes ?? beforeBytes) / (1024d * 1024d);
                FeedbackMessage = purged
                    ? $"Đã giải phóng RAM cho '{row.Name}' ({beforeMb:0.0} MB → {afterMb:0.0} MB)."
                    : $"Hồ sơ '{row.Name}' hiện không còn chạy.";
                RecalculateCounts();
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Không thể giải phóng RAM cho '{row.Name}': {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task PurgeSelectedMemoryAsync()
    {
        var targets = _allRows.Where(r => r.IsSelected && r.IsRunning).ToArray();
        if (targets.Length == 0)
        {
            _dispatchToUi(() => FeedbackMessage = "Không có hồ sơ đang chạy nào được chọn.");
            return;
        }

        var ok = 0;
        foreach (var row in targets)
        {
            var purged = await _browserLauncher.PurgeMemoryAsync(row.Id).ConfigureAwait(false);
            if (purged) ok++;
            var snap = _browserLauncher.GetProcessSnapshot(row.Id);
            _dispatchToUi(() =>
            {
                if (snap is not null)
                {
                    row.RamBytes = snap.MemoryBytes;
                    row.IsOverMemoryLimit = snap.IsOverMemoryLimit;
                }
            });
        }

        _dispatchToUi(() =>
        {
            RecalculateCounts();
            FeedbackMessage = $"Đã giải phóng RAM cho {ok}/{targets.Length} hồ sơ đang chạy.";
        });
    }

    public Task ToggleProfileAsync(ProfileRowViewModel row) =>
        row.IsRunning ? StopProfileAsync(row) : StartProfileAsync(row);

    public async Task StartProfileAsync(ProfileRowViewModel row)
    {
        if (row.IsBusy || row.IsRunning)
        {
            return;
        }

        _dispatchToUi(() =>
        {
            row.IsBusy = true;
            row.Status = ProfileStatus.Starting;
        });

        try
        {
            if (!_profilesById.TryGetValue(row.Id, out var profile))
            {
                profile = await _profileRepository.GetByIdAsync(row.Id).ConfigureAwait(false);
                if (profile is null)
                {
                    throw new InvalidOperationException($"Hồ sơ '{row.Name}' không còn tồn tại.");
                }
            }

            BrowserCore? core;
            CancellationTokenSource? downloadCts = null;
            var downloadCompleted = 0;
            var keepManualPromptOpen = false;
            try
            {
            if (_browserDependencyService is not null)
            {
                var status = await _browserDependencyService.IsReadyAsync(profile).ConfigureAwait(false);
                if (status.IsReady && status.Core is not null)
                {
                    core = status.Core;
                }
                else
                {
                    downloadCts = new CancellationTokenSource();
                    var localCts = downloadCts;
                    _dispatchToUi(() =>
                    {
                        if (Volatile.Read(ref downloadCompleted) != 0)
                        {
                            return;
                        }

                        DependencyDownload.Begin(row.EngineDisplayName, localCts);
                    });

                    var progress = new Progress<BrowserDependencyProgress>(p =>
                        _dispatchToUi(() =>
                        {
                            if (Volatile.Read(ref downloadCompleted) == 0)
                            {
                                DependencyDownload.ReportProgress(p);
                            }
                        }));

                    var depResult = await _browserDependencyService.EnsureReadyAsync(profile, progress, localCts.Token)
                        .ConfigureAwait(false);

                    if (!depResult.Success || depResult.Core is null)
                    {
                        if (depResult.RequiresManualInstall && !string.IsNullOrWhiteSpace(depResult.DownloadedFilePath))
                        {
                            keepManualPromptOpen = true;
                            var installerPath = depResult.DownloadedFilePath;
                            var installerDir = Path.GetDirectoryName(installerPath);
                            _dispatchToUi(() =>
                            {
                                row.Status = ProfileStatus.Error;
                                row.RamBytes = 0L;
                                FeedbackMessage = depResult.Message;
                                DependencyDownload.ShowManualInstallPrompt(
                                    row.EngineDisplayName,
                                    installerPath,
                                    depResult.Message,
                                    onOpenInstallerFolder: !string.IsNullOrWhiteSpace(installerDir) && _openFolderAction is not null
                                        ? () => _openFolderAction(installerDir)
                                        : null,
                                    onRetryInstaller: () => _ = StartProfileAsync(row),
                                    onOpenSettings: _openSettingsAction);
                                RecalculateCounts();
                            });
                            return;
                        }

                        _dispatchToUi(() =>
                        {
                            row.Status = depResult.WasCancelled ? ProfileStatus.Stopped : ProfileStatus.Error;
                            row.RamBytes = 0L;
                            if (depResult.WasCancelled)
                            {
                                FeedbackMessage = depResult.Message;
                            }
                            else
                            {
                                var title = depResult.RequiresManualInstall
                                    ? $"Cần hoàn tất cài đặt {row.EngineDisplayName}"
                                    : $"Không tải được tài nguyên cho {row.EngineDisplayName}";
                                ShowLaunchError(title, depResult.Message);
                            }

                            RecalculateCounts();
                        });
                        return;
                    }

                    core = depResult.Core;
                    _dispatchToUi(() =>
                    {
                        if (Volatile.Read(ref downloadCompleted) == 0)
                        {
                            DependencyDownload.ReportProgress(new BrowserDependencyProgress(
                                row.EngineType,
                                BrowserDependencyStage.Launching,
                                0, null, null,
                                "Đang mở trình duyệt..."));
                        }
                    });
                }
            }
            else
            {
                core = await ResolveBrowserCoreAsync(profile).ConfigureAwait(false)
                    ?? throw new InvalidOperationException(BrowserCoreAvailabilityMessages.MissingExecutable(row.EngineDisplayName));
            }

            ProxyServer? proxy = null;
            VpnProfile? vpnProfile = null;
            if (profile.NetworkMode == ProfileNetworkMode.Vpn)
            {
                if (profile.VpnProfileId.HasValue && _vpnProfileRepository is not null)
                {
                    vpnProfile = await _vpnProfileRepository.GetByIdAsync(profile.VpnProfileId.Value).ConfigureAwait(false);
                }

                if (_singBoxEngineManager is not null)
                {
                    var sbStatus = await _singBoxEngineManager.GetStatusAsync().ConfigureAwait(false);
                    if (!sbStatus.IsReady)
                    {
                        var sbCts = new CancellationTokenSource();
                        var sbCompleted = 0;
                        try
                        {
                            _dispatchToUi(() =>
                            {
                                if (Volatile.Read(ref sbCompleted) == 0)
                                {
                                    DependencyDownload.Begin("sing-box VPN Core", sbCts);
                                }
                            });

                            var sbProgress = new Progress<VpnBinaryDownloadProgress>(p =>
                                _dispatchToUi(() =>
                                {
                                    if (Volatile.Read(ref sbCompleted) != 0)
                                    {
                                        return;
                                    }

                                    var mappedStage = p.Stage switch
                                    {
                                        CoreDownloadStage.Downloading => BrowserDependencyStage.Downloading,
                                        CoreDownloadStage.VerifyingChecksum => BrowserDependencyStage.VerifyingChecksum,
                                        CoreDownloadStage.Extracting => BrowserDependencyStage.Extracting,
                                        CoreDownloadStage.Completed => BrowserDependencyStage.Completed,
                                        _ => BrowserDependencyStage.Downloading,
                                    };
                                    DependencyDownload.ReportProgress(new BrowserDependencyProgress(
                                        row.EngineType,
                                        mappedStage,
                                        p.BytesReceived,
                                        p.TotalBytes,
                                        p.Percent,
                                        p.Message));
                                }));

                            var sbInstall = await _singBoxEngineManager
                                .EnsureInstalledAsync(sbProgress, sbCts.Token)
                                .ConfigureAwait(false);
                            if (!sbInstall.Success)
                            {
                                _dispatchToUi(() =>
                                {
                                    row.Status = sbInstall.WasCancelled ? ProfileStatus.Stopped : ProfileStatus.Error;
                                    row.RamBytes = 0L;
                                    if (sbInstall.WasCancelled)
                                    {
                                        FeedbackMessage = sbInstall.Message;
                                    }
                                    else
                                    {
                                        ShowLaunchError("Không tải được sing-box VPN Core", sbInstall.Message);
                                    }

                                    RecalculateCounts();
                                });
                                return;
                            }
                        }
                        finally
                        {
                            Interlocked.Exchange(ref sbCompleted, 1);
                            _dispatchToUi(() =>
                            {
                                DependencyDownload.Close(ownsCts: false);
                                sbCts.Dispose();
                            });
                        }
                    }
                }
            }
            else if (profile.ProxyId.HasValue)
            {
                proxy = await _proxyRepository.GetByIdAsync(profile.ProxyId.Value).ConfigureAwait(false);
            }

            var disableBraveShields = true;
            if (profile.BrowserEngine == BrowserEngineType.Brave && _settingsRepository is not null)
            {
                var pref = await _settingsRepository
                    .GetAsync(ProfileEditorViewModel.GetBraveShieldsSettingKey(profile.Id))
                    .ConfigureAwait(false);
                disableBraveShields = !string.Equals(pref, "false", StringComparison.OrdinalIgnoreCase);
            }

            await _browserLauncher.LaunchAsync(new BrowserLaunchRequest
            {
                Profile = profile,
                BrowserCore = core,
                Proxy = proxy,
                VpnProfile = vpnProfile,
                DisableBraveShieldsAndRewards = disableBraveShields,
            }).ConfigureAwait(false);

            var snap = _browserLauncher.GetProcessSnapshot(row.Id);
            _dispatchToUi(() =>
            {
                foreach (var sameEngine in _allRows.Where(r => r.EngineType == row.EngineType))
                {
                    sameEngine.NeedsResourcePackage = false;
                }

                row.Status = ProfileStatus.Running;
                row.RamBytes = snap?.MemoryBytes ?? 0L;
                row.IsOverMemoryLimit = snap?.IsOverMemoryLimit ?? false;
                FeedbackMessage = $"Đã mở '{row.Name}'.";
                RecalculateCounts();
                if (SelectedStatusFilter?.Value is not null)
                {
                    ApplyFilters();
                }
            });
            }
            finally
            {
                if (downloadCts is not null)
                {
                    Interlocked.Exchange(ref downloadCompleted, 1);
                    var ctsToDispose = downloadCts;
                    var shouldClose = !keepManualPromptOpen;
                    _dispatchToUi(() =>
                    {
                        if (shouldClose)
                        {
                            DependencyDownload.Close(ownsCts: false);
                        }

                        ctsToDispose.Dispose();
                    });
                }
            }
        }
        catch (FileNotFoundException)
        {
            _dispatchToUi(() =>
            {
                row.Status = ProfileStatus.Error;
                row.RamBytes = 0L;
                ShowLaunchError(
                    $"Không tìm thấy {row.EngineDisplayName}",
                    BrowserCoreAvailabilityMessages.MissingExecutable(row.EngineDisplayName));
                RecalculateCounts();
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                row.Status = ProfileStatus.Error;
                row.RamBytes = 0L;
                ShowLaunchError(
                    $"Không mở được '{row.Name}'",
                    $"Không mở được '{row.Name}': {ex.Message}");
                RecalculateCounts();
            });
        }
        finally
        {
            _dispatchToUi(() => row.IsBusy = false);
        }
    }

    public async Task StopProfileAsync(ProfileRowViewModel row)
    {
        if (row.IsBusy)
        {
            return;
        }

        _dispatchToUi(() =>
        {
            row.IsBusy = true;
            row.Status = ProfileStatus.Stopping;
        });

        try
        {
            await _browserLauncher.StopAsync(row.Id).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                row.Status = ProfileStatus.Stopped;
                row.RamBytes = 0L;
                row.IsOverMemoryLimit = false;
                FeedbackMessage = $"Đã dừng '{row.Name}'.";
                RecalculateCounts();
                if (SelectedStatusFilter?.Value is not null)
                {
                    ApplyFilters();
                }
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                row.Status = ProfileStatus.Error;
                FeedbackMessage = $"Không dừng được '{row.Name}': {ex.Message}";
                RecalculateCounts();
            });
        }
        finally
        {
            _dispatchToUi(() => row.IsBusy = false);
        }
    }

    [RelayCommand]
    public async Task StartSelectedAsync()
    {
        var targets = _allRows.Where(r => r.IsSelected && !r.IsRunning && !r.IsBusy).ToArray();
        if (targets.Length == 0)
        {
            return;
        }

        var errors = 0;
        foreach (var row in targets)
        {
            await StartProfileAsync(row).ConfigureAwait(false);
            if (!row.IsRunning)
            {
                errors++;
            }
        }

        _dispatchToUi(() =>
            FeedbackMessage = errors == 0
                ? $"Đã mở {targets.Length} hồ sơ đã chọn."
                : $"Đã mở {targets.Length - errors}/{targets.Length} hồ sơ ({errors} thất bại).");
    }

    [RelayCommand]
    public async Task StopSelectedAsync()
    {
        var targets = _allRows.Where(r => r.IsSelected && r.IsRunning && !r.IsBusy).ToArray();
        if (targets.Length == 0)
        {
            return;
        }

        await Task.WhenAll(targets.Select(StopProfileAsync)).ConfigureAwait(false);
        _dispatchToUi(() => FeedbackMessage = $"Đã dừng {targets.Length} hồ sơ đã chọn.");
    }

    public void RequestDeleteSingle(ProfileRowViewModel row)
    {
        _pendingSingleDeleteIds = [row.Id];
        _pendingDeleteMode = PendingDeleteActionMode.SoftDelete;
        PendingDeleteCount = 1;
        PendingDeleteTitle = "Chuyển vào Thùng rác";
        PendingDeleteConfirmText = "Chuyển vào Thùng rác";
        PendingDeleteMessage = row.IsRunning
            ? $"Chuyển hồ sơ '{row.Name}' vào Thùng rác? Phiên đang chạy sẽ được dừng trước và dữ liệu user-data-dir được giữ nguyên để có thể khôi phục."
            : $"Chuyển hồ sơ '{row.Name}' vào Thùng rác? Dữ liệu user-data-dir (Cookie/phiên đăng nhập) được giữ nguyên để có thể khôi phục.";
        IsDeleteConfirmationOpen = true;
    }

    [RelayCommand]
    public void RequestDeleteSelected()
    {
        var count = _allRows.Count(r => r.IsSelected);
        if (count == 0)
        {
            return;
        }

        _pendingSingleDeleteIds = null;
        _pendingDeleteMode = PendingDeleteActionMode.SoftDelete;
        var runningSelected = _allRows.Count(r => r.IsSelected && r.IsRunning);
        PendingDeleteCount = count;
        PendingDeleteTitle = "Chuyển vào Thùng rác";
        PendingDeleteConfirmText = "Chuyển vào Thùng rác";
        PendingDeleteMessage = runningSelected > 0
            ? $"Chuyển {count} hồ sơ đã chọn vào Thùng rác? {runningSelected} phiên đang chạy sẽ được dừng trước và dữ liệu user-data-dir được giữ nguyên để có thể khôi phục."
            : $"Chuyển {count} hồ sơ đã chọn vào Thùng rác? Dữ liệu user-data-dir được giữ nguyên để có thể khôi phục.";
        IsDeleteConfirmationOpen = true;
    }

    public void RequestPermanentDeleteSingle(ProfileRowViewModel row)
    {
        _pendingSingleDeleteIds = [row.Id];
        _pendingDeleteMode = PendingDeleteActionMode.PermanentDelete;
        PendingDeleteCount = 1;
        PendingDeleteTitle = "Xác nhận xóa vĩnh viễn";
        PendingDeleteConfirmText = "Xóa vĩnh viễn";
        PendingDeleteMessage = $"Xóa vĩnh viễn hồ sơ '{row.Name}'? Thao tác này không thể hoàn tác và sẽ dọn sạch toàn bộ thư mục user-data-dir.";
        IsDeleteConfirmationOpen = true;
    }

    [RelayCommand]
    public void RequestEmptyTrash()
    {
        if (_trashRows.Count == 0)
        {
            return;
        }

        _pendingSingleDeleteIds = null;
        _pendingDeleteMode = PendingDeleteActionMode.EmptyTrash;
        PendingDeleteCount = _trashRows.Count;
        PendingDeleteTitle = "Dọn sạch Thùng rác";
        PendingDeleteConfirmText = "Dọn sạch Thùng rác";
        PendingDeleteMessage = $"Xóa vĩnh viễn toàn bộ {_trashRows.Count} hồ sơ trong Thùng rác? Toàn bộ bản ghi SQLite và thư mục user-data-dir tương ứng sẽ bị xóa sạch.";
        IsDeleteConfirmationOpen = true;
    }

    [RelayCommand]
    public async Task RestoreProfileAsync(ProfileRowViewModel row)
    {
        if (!row.IsTrashed)
        {
            return;
        }

        await _profileRepository.RestoreAsync(row.Id).ConfigureAwait(false);
        await LoadAsync().ConfigureAwait(false);
        _dispatchToUi(() => FeedbackMessage = $"Đã khôi phục hồ sơ '{row.Name}' từ Thùng rác.");
    }

    [RelayCommand]
    public void CancelDelete()
    {
        _pendingSingleDeleteIds = null;
        _pendingDeleteMode = PendingDeleteActionMode.SoftDelete;
        IsDeleteConfirmationOpen = false;
        PendingDeleteCount = 0;
        PendingDeleteMessage = string.Empty;
    }

    [RelayCommand]
    public async Task ConfirmDeleteSelectedAsync()
    {
        var mode = _pendingDeleteMode;
        var singleIds = _pendingSingleDeleteIds;
        _pendingSingleDeleteIds = null;
        _pendingDeleteMode = PendingDeleteActionMode.SoftDelete;
        IsDeleteConfirmationOpen = false;
        PendingDeleteCount = 0;
        PendingDeleteMessage = string.Empty;

        if (mode == PendingDeleteActionMode.SoftDelete)
        {
            var targets = singleIds is { Length: > 0 }
                ? _allRows.Where(r => singleIds.Contains(r.Id)).ToArray()
                : _allRows.Where(r => r.IsSelected).ToArray();
            if (targets.Length == 0)
            {
                return;
            }

            var deletedAt = DateTime.UtcNow;
            foreach (var row in targets)
            {
                if (_browserLauncher.GetSession(row.Id) is not null || row.IsRunning)
                {
                    try { await _browserLauncher.StopAsync(row.Id).ConfigureAwait(false); } catch { }
                }

                await _profileRepository.SoftDeleteAsync(row.Id, deletedAt).ConfigureAwait(false);
            }

            await LoadAsync().ConfigureAwait(false);
            _dispatchToUi(() => FeedbackMessage = $"Đã chuyển {targets.Length} hồ sơ vào Thùng rác.");
            return;
        }

        var permanentTargets = mode == PendingDeleteActionMode.EmptyTrash
            ? _trashRows.ToArray()
            : singleIds is { Length: > 0 }
                ? _trashRows.Where(r => singleIds.Contains(r.Id)).ToArray()
                : _trashRows.Where(r => r.IsSelected).ToArray();

        if (permanentTargets.Length == 0)
        {
            return;
        }

        foreach (var row in permanentTargets)
        {
            if (_browserLauncher.GetSession(row.Id) is not null)
            {
                try { await _browserLauncher.StopAsync(row.Id).ConfigureAwait(false); } catch { }
            }

            await _profileRepository.HardDeleteAsync(row.Id).ConfigureAwait(false);
            await _profileStorage.DeleteUserDataDirectoryAsync(row.Id, row.EngineType).ConfigureAwait(false);
        }

        await LoadAsync().ConfigureAwait(false);
        _dispatchToUi(() => FeedbackMessage = mode == PendingDeleteActionMode.EmptyTrash
            ? $"Đã dọn sạch {permanentTargets.Length} hồ sơ khỏi Thùng rác."
            : $"Đã xóa vĩnh viễn {permanentTargets.Length} hồ sơ.");
    }

    [RelayCommand]
    public async Task ImportProfilesAsync()
    {
        if (_bulkTransfer is null)
        {
            FeedbackMessage = "Dịch vụ Nhập/Xuất hàng loạt chưa được cấu hình.";
            return;
        }

        if (_bulkImportFilePicker is null)
        {
            FeedbackMessage = "Hộp thoại chọn tệp chưa khả dụng.";
            return;
        }

        try
        {
            var path = await _bulkImportFilePicker().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            await ImportProfilesFromFileAsync(path).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Nhập hồ sơ thất bại: {ex.Message}");
        }
    }

    public async Task ImportProfilesFromFileAsync(string filePath)
    {
        if (_bulkTransfer is null)
        {
            _dispatchToUi(() => FeedbackMessage = "Dịch vụ Nhập/Xuất hàng loạt chưa được cấu hình.");
            return;
        }

        await using var stream = File.OpenRead(filePath);
        var isJson = string.Equals(Path.GetExtension(filePath), ".json", StringComparison.OrdinalIgnoreCase);
        var result = isJson
            ? await _bulkTransfer.ImportFromJsonAsync(stream).ConfigureAwait(false)
            : await _bulkTransfer.ImportFromCsvAsync(stream).ConfigureAwait(false);

        await LoadAsync().ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            var firstErr = result.Errors.Count > 0
                ? $" Lỗi đầu: Dòng {result.Errors[0].RowNumber} — {result.Errors[0].Reason}"
                : string.Empty;
            FeedbackMessage = $"Nhập xong: {result.ImportedCount}/{result.TotalRows} hồ sơ (bỏ qua {result.SkippedCount}).{firstErr}";
        });
    }

    [RelayCommand]
    public Task ExportProfilesCsvAsync() => ExportProfilesInternalAsync(isJson: false, includeCookies: false);

    [RelayCommand]
    public Task ExportProfilesJsonAsync() => ExportProfilesInternalAsync(isJson: true, includeCookies: false);

    [RelayCommand]
    public Task ExportProfilesJsonWithCookiesAsync() => ExportProfilesInternalAsync(isJson: true, includeCookies: true);

    private async Task ExportProfilesInternalAsync(bool isJson, bool includeCookies)
    {
        if (_bulkTransfer is null)
        {
            FeedbackMessage = "Dịch vụ Nhập/Xuất hàng loạt chưa được cấu hình.";
            return;
        }

        if (_bulkExportFilePicker is null)
        {
            FeedbackMessage = "Hộp thoại lưu tệp chưa khả dụng.";
            return;
        }

        var ext = isJson ? "json" : "csv";
        var suffix = isJson && includeCookies ? "-with-cookies" : string.Empty;
        var suggestedName = $"manager-profiles-{DateTime.Now:yyyyMMdd-HHmm}{suffix}.{ext}";

        try
        {
            var path = await _bulkExportFilePicker(suggestedName, ext).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            await ExportProfilesToFileAsync(path, isJson, includeCookies).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Xuất hồ sơ thất bại: {ex.Message}");
        }
    }

    public async Task ExportProfilesToFileAsync(string filePath, bool isJson, bool includeCookies)
    {
        if (_bulkTransfer is null)
        {
            _dispatchToUi(() => FeedbackMessage = "Dịch vụ Nhập/Xuất hàng loạt chưa được cấu hình.");
            return;
        }

        var selectedIds = _allRows.Where(r => r.IsSelected).Select(r => r.Id).ToArray();
        IEnumerable<Guid>? filterIds = selectedIds.Length > 0 ? selectedIds : null;

        var parent = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        await using var stream = File.Create(filePath);
        var count = isJson
            ? await _bulkTransfer.ExportToJsonAsync(stream, filterIds, includeCookies).ConfigureAwait(false)
            : await _bulkTransfer.ExportToCsvAsync(stream, filterIds).ConfigureAwait(false);

        _dispatchToUi(() => FeedbackMessage = isJson && includeCookies
            ? $"Đã xuất {count} hồ sơ (kèm Cookie) ra '{Path.GetFileName(filePath)}'."
            : $"Đã xuất {count} hồ sơ ra '{Path.GetFileName(filePath)}'.");
    }

    public async Task CleanProfileCacheAsync(ProfileRowViewModel row)
    {
        if (_cacheCleaner is null)
        {
            _dispatchToUi(() => FeedbackMessage = "Dịch vụ dọn Cache chưa được cấu hình.");
            return;
        }

        if (row.IsRunning || _browserLauncher.GetSession(row.Id) is not null)
        {
            _dispatchToUi(() => FeedbackMessage = $"Vui lòng dừng hồ sơ '{row.Name}' trước khi dọn Cache.");
            return;
        }

        try
        {
            var result = await _cacheCleaner.CleanProfileAsync(row.Id).ConfigureAwait(false);
            var freed = StorageSizeFormatter.FormatBytes(result.FreedBytes);
            _dispatchToUi(() => FeedbackMessage = result.SkippedRunningCount > 0
                ? $"Hồ sơ '{row.Name}' đang chạy nên đã bỏ qua dọn Cache."
                : $"Đã dọn Cache cho '{row.Name}': xóa {result.DeletedFilesCount} tệp, giải phóng {freed}.");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Dọn Cache cho '{row.Name}' thất bại: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task CleanSelectedCacheAsync()
    {
        if (_cacheCleaner is null)
        {
            FeedbackMessage = "Dịch vụ dọn Cache chưa được cấu hình.";
            return;
        }

        var selectedIds = _allRows.Where(r => r.IsSelected).Select(r => r.Id).ToArray();
        if (selectedIds.Length == 0)
        {
            FeedbackMessage = "Hãy chọn ít nhất một hồ sơ để dọn Cache.";
            return;
        }

        try
        {
            var result = await _cacheCleaner.CleanProfilesAsync(selectedIds).ConfigureAwait(false);
            var freed = StorageSizeFormatter.FormatBytes(result.FreedBytes);
            var skipNote = result.SkippedRunningCount > 0
                ? $" (bỏ qua {result.SkippedRunningCount} đang chạy)"
                : string.Empty;
            _dispatchToUi(() =>
                FeedbackMessage = $"Đã dọn Cache {result.CleanedProfilesCount} hồ sơ: xóa {result.DeletedFilesCount} tệp, giải phóng {freed}{skipNote}.");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Dọn Cache hàng loạt thất bại: {ex.Message}");
        }
    }

    [RelayCommand]
    public Task AutoAssignUnusedProxiesAsync() => AutoAssignProxiesAsync(ProxyAssignStrategy.UnusedOnly);

    [RelayCommand]
    public Task AutoAssignBalancedProxiesAsync() => AutoAssignProxiesAsync(ProxyAssignStrategy.LeastUsedBalanced);

    public async Task AutoAssignProxiesAsync(ProxyAssignStrategy strategy, bool overwriteExistingProxy = false)
    {
        if (_proxyAutoAssign is null)
        {
            FeedbackMessage = "Dịch vụ gắn Proxy tự động chưa được cấu hình.";
            return;
        }

        var selectedIds = _allRows.Where(r => r.IsSelected).Select(r => r.Id).ToArray();
        var request = new ProxyAutoAssignRequest(
            ProfileIds: selectedIds.Length > 0 ? selectedIds : null,
            Strategy: strategy,
            OverwriteExistingProxy: overwriteExistingProxy);

        try
        {
            var result = await _proxyAutoAssign.AutoAssignAsync(request).ConfigureAwait(false);
            await LoadAsync().ConfigureAwait(false);
            var strategyLabel = strategy == ProxyAssignStrategy.UnusedOnly
                ? "Chưa dùng (1-1)"
                : "Cân bằng ít dùng nhất";
            _dispatchToUi(() =>
                FeedbackMessage = $"Gắn Proxy tự động ({strategyLabel}): đã gắn {result.AssignedCount}, bỏ qua đã có {result.SkippedAlreadyHasProxyCount}, thiếu Proxy {result.UnassignedDueToNoProxyCount}.");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Gắn Proxy tự động thất bại: {ex.Message}");
        }
    }

    public async Task ImportProfileCookiesAsync(ProfileRowViewModel row)
    {
        if (row.IsRunning || _browserLauncher.GetSession(row.Id) is not null)
        {
            _dispatchToUi(() => FeedbackMessage = $"Vui lòng dừng hồ sơ '{row.Name}' trước khi nhập Cookie để tránh xung đột khóa tệp.");
            return;
        }

        if (_cookieOpenFilePicker is null)
        {
            _dispatchToUi(() => FeedbackMessage = "Hộp thoại chọn tệp Cookie chưa khả dụng.");
            return;
        }

        try
        {
            var path = await _cookieOpenFilePicker().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            await ImportProfileCookiesFromFileAsync(row, path).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Nhập Cookie cho '{row.Name}' thất bại: {ex.Message}");
        }
    }

    public async Task ImportProfileCookiesFromFileAsync(ProfileRowViewModel row, string filePath)
    {
        if (row.IsRunning || _browserLauncher.GetSession(row.Id) is not null)
        {
            _dispatchToUi(() => FeedbackMessage = $"Vui lòng dừng hồ sơ '{row.Name}' trước khi nhập Cookie để tránh xung đột khóa tệp.");
            return;
        }

        var content = await File.ReadAllTextAsync(filePath).ConfigureAwait(false);
        var format = CookieSerializer.DetectFormat(content, filePath);
        var count = await _profileStorage.ImportCookiesAsync(row.Id, row.EngineType, filePath, format).ConfigureAwait(false);
        _dispatchToUi(() => FeedbackMessage = $"Đã nhập {count} cookie ({format}) vào hồ sơ '{row.Name}'.");
    }

    public async Task ExportProfileCookiesAsync(ProfileRowViewModel row)
    {
        if (row.IsRunning || _browserLauncher.GetSession(row.Id) is not null)
        {
            _dispatchToUi(() => FeedbackMessage = $"Vui lòng dừng hồ sơ '{row.Name}' trước khi xuất Cookie để tránh xung đột khóa tệp.");
            return;
        }

        if (_cookieSaveFilePicker is null)
        {
            _dispatchToUi(() => FeedbackMessage = "Hộp thoại lưu tệp Cookie chưa khả dụng.");
            return;
        }

        try
        {
            var suggested = SafeFileNameHelper.BuildCookieFileName(row.Name, row.Id, ".json");
            var path = await _cookieSaveFilePicker(suggested).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            await ExportProfileCookiesToFileAsync(row, path).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Xuất Cookie cho '{row.Name}' thất bại: {ex.Message}");
        }
    }

    public async Task ExportProfileCookiesToFileAsync(ProfileRowViewModel row, string filePath)
    {
        if (row.IsRunning || _browserLauncher.GetSession(row.Id) is not null)
        {
            _dispatchToUi(() => FeedbackMessage = $"Vui lòng dừng hồ sơ '{row.Name}' trước khi xuất Cookie để tránh xung đột khóa tệp.");
            return;
        }

        var format = string.Equals(Path.GetExtension(filePath), ".txt", StringComparison.OrdinalIgnoreCase)
            ? CookieFormat.Netscape
            : CookieFormat.Json;
        var count = await _profileStorage.ExportCookiesAsync(row.Id, row.EngineType, filePath, format).ConfigureAwait(false);
        _dispatchToUi(() => FeedbackMessage = $"Đã xuất {count} cookie ({format}) từ hồ sơ '{row.Name}'.");
    }

    [RelayCommand]
    public async Task ExportSelectedCookiesBatchAsync()
    {
        var targets = _allRows.Where(r => r.IsSelected).ToArray();
        if (targets.Length == 0)
        {
            FeedbackMessage = "Hãy chọn ít nhất một hồ sơ để xuất Cookie hàng loạt.";
            return;
        }

        if (_folderPicker is null)
        {
            FeedbackMessage = "Hộp thoại chọn thư mục đích chưa khả dụng.";
            return;
        }

        try
        {
            var folder = await _folderPicker().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(folder))
            {
                return;
            }

            await ExportSelectedCookiesToFolderAsync(folder).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Xuất Cookie hàng loạt thất bại: {ex.Message}");
        }
    }

    public async Task ExportSelectedCookiesToFolderAsync(string destinationFolder)
    {
        var targets = _allRows.Where(r => r.IsSelected).ToArray();
        if (targets.Length == 0)
        {
            _dispatchToUi(() => FeedbackMessage = "Hãy chọn ít nhất một hồ sơ để xuất Cookie hàng loạt.");
            return;
        }

        Directory.CreateDirectory(destinationFolder);
        var exportedProfiles = 0;
        var skippedRunning = 0;
        var totalCookies = 0;

        foreach (var row in targets)
        {
            if (row.IsRunning || _browserLauncher.GetSession(row.Id) is not null)
            {
                skippedRunning++;
                continue;
            }

            var fileName = SafeFileNameHelper.BuildCookieFileName(row.Name, row.Id, ".json");
            var destPath = Path.Combine(destinationFolder, fileName);
            var count = await _profileStorage.ExportCookiesAsync(row.Id, row.EngineType, destPath, CookieFormat.Json)
                .ConfigureAwait(false);
            exportedProfiles++;
            totalCookies += count;
        }

        var skipNote = skippedRunning > 0 ? $" (bỏ qua {skippedRunning} đang chạy)" : string.Empty;
        _dispatchToUi(() =>
            FeedbackMessage = $"Đã xuất Cookie cho {exportedProfiles}/{targets.Length} hồ sơ ({totalCookies} cookie){skipNote}.");
    }

    private void ApplyFilters()
    {
        var query = SearchQuery?.Trim() ?? string.Empty;
        var groupId = SelectedGroupFilter?.Value;
        var tagId = SelectedTagFilter?.Value;
        var engine = SelectedEngineFilter?.Value;
        var status = SelectedStatusFilter?.Value;

        var sourceRows = SelectedQuickTab == DashboardQuickTab.Trash ? _trashRows : _allRows;
        var matched = sourceRows.Where(row =>
        {
            if (groupId.HasValue && row.GroupId != groupId.Value)
            {
                return false;
            }

            if (tagId.HasValue && !row.TagIds.Contains(tagId.Value))
            {
                return false;
            }

            if (engine.HasValue && row.EngineType != engine.Value)
            {
                return false;
            }

            if (!IsTabTrash && status.HasValue && row.Status != status.Value)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(query))
            {
                var hit = row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(row.Notes) && row.Notes.Contains(query, StringComparison.OrdinalIgnoreCase))
                    || row.GroupName.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.TagsSummary.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.ProxyDisplay.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!hit)
                {
                    return false;
                }
            }

            return true;
        });

        FilteredProfiles.Clear();
        foreach (var row in matched)
        {
            FilteredProfiles.Add(row);
        }

        FilteredCount = FilteredProfiles.Count;
        RebuildCurrentPage();
        RecalculateSelection();
        OnPropertyChanged(nameof(ShowEmptyFilterState));
        OnPropertyChanged(nameof(ShowEmptyTrashState));
    }

    private ProfileRowViewModel CreateProfileRow(
        Profile profile,
        IReadOnlyDictionary<Guid, string> groupNames,
        IReadOnlyDictionary<Guid, string> tagNamesMap,
        IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> tagIdsByProfile,
        IReadOnlySet<Guid> activeSessions,
        IReadOnlyDictionary<Guid, ManagedProcessSnapshot> snapshots,
        IReadOnlyDictionary<BrowserEngineType, bool> readyByEngine,
        IReadOnlySet<Guid> prevSelected)
    {
        var groupName = profile.GroupId.HasValue && groupNames.TryGetValue(profile.GroupId.Value, out var gn)
            ? gn
            : string.Empty;

        var tagIds = tagIdsByProfile.GetValueOrDefault(profile.Id) ?? [];
        var tagNames = tagIds
            .Where(tagNamesMap.ContainsKey)
            .Select(id => tagNamesMap[id])
            .ToArray();

        var proxyDisplay = "Trực tiếp";
        var countryCode = string.Empty;
        var hasProxyRotateUrl = false;
        var effectiveMode = profile.NetworkMode;
        string? vpnBadgeText = null;

        if (effectiveMode == ProfileNetworkMode.Vpn)
        {
            if (profile.VpnProfileId.HasValue && _vpnsById.TryGetValue(profile.VpnProfileId.Value, out var vpn))
            {
                var proto = VpnRowViewModel.FormatProtocolBadge(vpn.Protocol);
                var cc = string.IsNullOrWhiteSpace(vpn.CountryCode) ? string.Empty : $" - {vpn.CountryCode.ToUpperInvariant()}";
                vpnBadgeText = $"VPN {proto}{cc}";
                proxyDisplay = vpn.Name;
                countryCode = string.Empty;
            }
            else
            {
                vpnBadgeText = "VPN";
                proxyDisplay = "Chưa gắn VPN";
            }
        }
        else if (profile.ProxyId.HasValue && _proxiesById.TryGetValue(profile.ProxyId.Value, out var proxy) &&
                 proxy.ProxyType != ProxyType.Direct)
        {
            effectiveMode = ProfileNetworkMode.Proxy;
            proxyDisplay = $"{proxy.Host}:{proxy.Port}";
            countryCode = proxy.CountryCode ?? string.Empty;
            hasProxyRotateUrl = !string.IsNullOrWhiteSpace(proxy.RotateIpUrl);
        }
        else
        {
            effectiveMode = ProfileNetworkMode.Direct;
        }

        var isTrashed = profile.DeletedAtUtc.HasValue;
        var isRunning = !isTrashed && activeSessions.Contains(profile.Id);
        var status = isRunning ? ProfileStatus.Running : profile.Status == ProfileStatus.Running ? ProfileStatus.Stopped : profile.Status;
        var ram = isRunning && snapshots.TryGetValue(profile.Id, out var snap) ? snap.MemoryBytes : 0L;
        var overLimit = isRunning && snapshots.TryGetValue(profile.Id, out var overSnap) && overSnap.IsOverMemoryLimit;
        var osType = TryParseOs(profile.FingerprintJson);

        return new ProfileRowViewModel(
            id: profile.Id,
            name: profile.Name,
            notes: profile.Notes,
            engineType: profile.BrowserEngine,
            groupId: profile.GroupId,
            groupName: groupName,
            tagIds: tagIds,
            tagNames: tagNames,
            proxyDisplay: proxyDisplay,
            proxyCountryCode: countryCode,
            userDataDir: profile.UserDataDir,
            status: status,
            ramBytes: ram,
            selectionChanged: _ => OnRowSelectionChanged(),
            toggleAction: ToggleProfileAsync,
            editAction: EditProfileAsync,
            cloneAction: CloneProfileAsync,
            cloudPushAction: _cloudSyncService is not null ? CloudPushProfileAsync : null,
            cloudPullAction: _cloudSyncService is not null ? CloudPullProfileAsync : null,
            createdAt: profile.CreatedAt,
            osType: osType,
            deleteAction: RequestDeleteSingle,
            lastStartedAt: profile.LastStartedAt,
            needsResourcePackage: !isTrashed && readyByEngine.TryGetValue(profile.BrowserEngine, out var engineReady) && !engineReady,
            copyUuidAction: CopyUuidAsync,
            purgeMemoryAction: PurgeProfileMemoryAsync,
            hasProxyRotateUrl: hasProxyRotateUrl,
            rotateProxyAction: _proxyChecker is not null ? RotateProfileProxyAsync : null,
            deletedAtUtc: profile.DeletedAtUtc,
            restoreAction: RestoreProfileAsync,
            permanentDeleteAction: RequestPermanentDeleteSingle,
            cleanCacheAction: _cacheCleaner is not null ? CleanProfileCacheAsync : null,
            importCookieAction: ImportProfileCookiesAsync,
            exportCookieAction: ExportProfileCookiesAsync,
            networkMode: effectiveMode,
            vpnBadgeText: vpnBadgeText)
        {
            IsSelected = !isTrashed && prevSelected.Contains(profile.Id),
            IsOverMemoryLimit = overLimit,
        };
    }

    private void RebuildCurrentPage()
    {
        var pageSize = Math.Max(1, SelectedPageSizeOption?.Value ?? 10);
        var total = FilteredProfiles.Count;
        TotalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        if (CurrentPage > TotalPages)
        {
            CurrentPage = TotalPages;
        }
        else if (CurrentPage < 1)
        {
            CurrentPage = 1;
        }

        GoToPageText = CurrentPage.ToString();
        var skip = (CurrentPage - 1) * pageSize;

        PagedProfiles.Clear();
        var seq = skip + 1;
        foreach (var row in FilteredProfiles.Skip(skip).Take(pageSize))
        {
            row.SequenceNumber = seq++;
            PagedProfiles.Add(row);
        }
    }

    private static FingerprintOs TryParseOs(string? fingerprintJson)
    {
        if (string.IsNullOrWhiteSpace(fingerprintJson) || string.Equals(fingerprintJson.Trim(), "{}", StringComparison.Ordinal))
        {
            return OperatingSystem.IsMacOS() ? FingerprintOs.MacOS
                : OperatingSystem.IsLinux() ? FingerprintOs.Linux
                : FingerprintOs.Windows;
        }

        try
        {
            return ManagerProfile.Core.Models.FingerprintProfile.FromJson(fingerprintJson).TargetOs;
        }
        catch
        {
            return FingerprintOs.Windows;
        }
    }

    private void OnRowSelectionChanged()
    {
        if (_updatingSelection)
        {
            return;
        }

        RecalculateSelection();
    }

    private void RecalculateSelection()
    {
        var sourceRows = SelectedQuickTab == DashboardQuickTab.Trash ? _trashRows : _allRows;
        SelectedCount = sourceRows.Count(r => r.IsSelected);
        _updatingSelection = true;
        try
        {
            SelectAllVisible = FilteredProfiles.Count > 0 && FilteredProfiles.All(r => r.IsSelected);
        }
        finally
        {
            _updatingSelection = false;
        }
    }

    private void RecalculateCounts()
    {
        TotalCount = _allRows.Count;
        TrashCount = _trashRows.Count;
        RunningCount = _allRows.Count(r => r.Status == ProfileStatus.Running);
        StoppedCount = _allRows.Count(r => r.Status == ProfileStatus.Stopped);
        var totalRamBytes = _allRows
            .Where(r => r.Status == ProfileStatus.Running)
            .Sum(r => Math.Max(0L, r.RamBytes));
        TotalRamDisplay = $"{totalRamBytes / (1024d * 1024d):0.0} MB";
        OnPropertyChanged(nameof(HasNoProfiles));
        OnPropertyChanged(nameof(ShowEmptyLibraryState));
        OnPropertyChanged(nameof(ShowEmptyFilterState));
        OnPropertyChanged(nameof(ShowEmptyTrashState));
    }

    private async Task<BrowserCore?> ResolveBrowserCoreAsync(Profile profile)
    {
        if (profile.BrowserCoreId.HasValue)
        {
            var specific = await _coreRepository.GetByIdAsync(profile.BrowserCoreId.Value).ConfigureAwait(false);
            if (specific is not null && specific.EngineType == profile.BrowserEngine)
            {
                return specific;
            }
        }

        var defaultCore = await _coreRepository.GetDefaultAsync(profile.BrowserEngine).ConfigureAwait(false);
        if (defaultCore is not null)
        {
            return defaultCore;
        }

        var allForEngine = await _coreRepository.GetByEngineAsync(profile.BrowserEngine).ConfigureAwait(false);
        return allForEngine.FirstOrDefault(c => c.IsInstalled);
    }

    private void OnSessionStopped(object? sender, BrowserSessionStoppedEventArgs e)
    {
        _dispatchToUi(() =>
        {
            var row = _allRows.FirstOrDefault(r => r.Id == e.ProfileId);
            if (row is not null)
            {
                row.Status = ProfileStatus.Stopped;
                row.RamBytes = 0L;
                row.IsOverMemoryLimit = false;
                row.IsBusy = false;
                RecalculateCounts();
                if (SelectedStatusFilter?.Value is not null)
                {
                    ApplyFilters();
                }
            }
        });
    }

    private static void RebuildNamedFilters(
        ObservableCollection<FilterOption<Guid?>> target,
        string allLabel,
        IEnumerable<FilterOption<Guid?>> items)
    {
        target.Clear();
        target.Add(new(allLabel, null));
        foreach (var item in items)
        {
            target.Add(item);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _browserLauncher.SessionStopped -= OnSessionStopped;
        WindowSync?.Dispose();
    }
}
