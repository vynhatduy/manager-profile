using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.Services;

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
    private readonly Func<ScreenWorkArea> _screenWorkAreaProvider;
    private readonly Action<Action> _dispatchToUi;

    private readonly List<ProfileRowViewModel> _allRows = [];
    private readonly Dictionary<Guid, Profile> _profilesById = [];
    private readonly Dictionary<Guid, ProxyServer> _proxiesById = [];
    private WindowLayoutOptions _tilingOptions = new();
    private bool _updatingSelection;
    private bool _disposed;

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
        IProxyCheckerService? proxyChecker = null)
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
        _screenWorkAreaProvider = screenWorkAreaProvider ?? (() => new ScreenWorkArea(0, 0, 1920, 1080));
        _dispatchToUi = dispatchToUi ?? (action => action());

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
                clipboardWriter: clipboardWriter);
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
    public bool HasNoProfiles => TotalCount == 0;
    public bool ShowEmptyLibraryState => TotalCount == 0 && !IsLoading;
    public bool ShowEmptyFilterState => TotalCount > 0 && FilteredProfiles.Count == 0;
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
    [NotifyPropertyChangedFor(nameof(SelectionSummary))]
    private int _selectedCount;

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
    [NotifyPropertyChangedFor(nameof(ShowQuickGroupStrip))]
    [NotifyPropertyChangedFor(nameof(ShowQuickTagStrip))]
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
    public bool ShowQuickGroupStrip => SelectedQuickTab == DashboardQuickTab.Group;
    public bool ShowQuickTagStrip => SelectedQuickTab == DashboardQuickTab.Tag;
    public bool CanGoPreviousPage => CurrentPage > 1;
    public bool CanGoNextPage => CurrentPage < TotalPages;
    public string PageIndicatorText => $"{CurrentPage} / {TotalPages}";
    public string FilteredCountSummary => $"{FilteredCount} bản ghi";

    [RelayCommand]
    public void ToggleFilterPanel() => IsFilterPanelOpen = !IsFilterPanelOpen;

    [RelayCommand]
    public void SelectQuickTab(DashboardQuickTab tab)
    {
        SelectedQuickTab = tab;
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
            var groups = await _groupRepository.GetAllAsync().ConfigureAwait(false);
            var tags = await _tagRepository.GetAllAsync().ConfigureAwait(false);
            var proxies = await _proxyRepository.GetAllAsync().ConfigureAwait(false);
            var extensions = await _extensionRepository.GetAllAsync().ConfigureAwait(false);

            var tagIdsByProfile = new Dictionary<Guid, IReadOnlyList<Guid>>();
            foreach (var profile in profiles)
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

                var groupNames = groups.ToDictionary(g => g.Id, g => g.Name);
                var tagNamesMap = tags.ToDictionary(t => t.Id, t => t.Name);

                RebuildNamedFilters(GroupFilters, "Tất cả nhóm", groups.Select(g => new FilterOption<Guid?>(g.Name, g.Id)));
                SelectedGroupFilter = GroupFilters.FirstOrDefault(o => o.Value == prevGroupId) ?? GroupFilters[0];

                RebuildNamedFilters(TagFilters, "Tất cả thẻ", tags.Select(t => new FilterOption<Guid?>(t.Name, t.Id)));
                SelectedTagFilter = TagFilters.FirstOrDefault(o => o.Value == prevTagId) ?? TagFilters[0];

                _allRows.Clear();
                foreach (var profile in profiles)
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
                    if (profile.ProxyId.HasValue && _proxiesById.TryGetValue(profile.ProxyId.Value, out var proxy))
                    {
                        proxyDisplay = proxy.ProxyType == ProxyType.Direct
                            ? "Trực tiếp"
                            : $"{proxy.Host}:{proxy.Port}";
                        countryCode = proxy.CountryCode ?? string.Empty;
                        hasProxyRotateUrl = proxy.ProxyType != ProxyType.Direct && !string.IsNullOrWhiteSpace(proxy.RotateIpUrl);
                    }

                    var isRunning = activeSessions.Contains(profile.Id);
                    var status = isRunning ? ProfileStatus.Running : profile.Status == ProfileStatus.Running ? ProfileStatus.Stopped : profile.Status;
                    var ram = isRunning && snapshots.TryGetValue(profile.Id, out var snap) ? snap.MemoryBytes : 0L;
                    var overLimit = isRunning && snapshots.TryGetValue(profile.Id, out var overSnap) && overSnap.IsOverMemoryLimit;
                    var osType = TryParseOs(profile.FingerprintJson);

                    var row = new ProfileRowViewModel(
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
                        needsResourcePackage: readyByEngine.TryGetValue(profile.BrowserEngine, out var engineReady) && !engineReady,
                        copyUuidAction: CopyUuidAsync,
                        purgeMemoryAction: PurgeProfileMemoryAsync,
                        hasProxyRotateUrl: hasProxyRotateUrl,
                        rotateProxyAction: _proxyChecker is not null ? RotateProfileProxyAsync : null)
                    {
                        IsSelected = prevSelected.Contains(profile.Id),
                        IsOverMemoryLimit = overLimit,
                    };

                    _allRows.Add(row);
                }

                GroupCount = groups.Count;
                ProxyCount = proxies.Count;
                LiveProxyCount = proxies.Count(p => p.Status == ProxyStatus.Online && p.ProxyType != ProxyType.Direct);
                ExtensionCount = extensions.Count;

                ApplyFilters();
                RecalculateCounts();
                FeedbackMessage = $"Đã tải {_allRows.Count} hồ sơ.";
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
                                "Đang khởi chạy trình duyệt..."));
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
            if (profile.ProxyId.HasValue)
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
                    _dispatchToUi(() =>
                    {
                        DependencyDownload.Close(ownsCts: false);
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
        PendingDeleteCount = 1;
        PendingDeleteMessage = row.IsRunning
            ? $"Xóa hồ sơ '{row.Name}'? Phiên đang chạy sẽ được dừng trước và toàn bộ thư mục dữ liệu cô lập sẽ bị xóa vĩnh viễn."
            : $"Xóa hồ sơ '{row.Name}'? Thư mục dữ liệu cô lập của hồ sơ sẽ bị xóa vĩnh viễn.";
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
        var runningSelected = _allRows.Count(r => r.IsSelected && r.IsRunning);
        PendingDeleteCount = count;
        PendingDeleteMessage = runningSelected > 0
            ? $"Xóa {count} hồ sơ đã chọn? {runningSelected} phiên đang chạy sẽ được dừng trước và thư mục dữ liệu cô lập của chúng sẽ bị xóa vĩnh viễn."
            : $"Xóa {count} hồ sơ đã chọn? Thư mục dữ liệu cô lập của chúng sẽ bị xóa vĩnh viễn.";
        IsDeleteConfirmationOpen = true;
    }

    [RelayCommand]
    public void CancelDelete()
    {
        _pendingSingleDeleteIds = null;
        IsDeleteConfirmationOpen = false;
        PendingDeleteCount = 0;
        PendingDeleteMessage = string.Empty;
    }

    [RelayCommand]
    public async Task ConfirmDeleteSelectedAsync()
    {
        var targets = _pendingSingleDeleteIds is { Length: > 0 } singleIds
            ? _allRows.Where(r => singleIds.Contains(r.Id)).ToArray()
            : _allRows.Where(r => r.IsSelected).ToArray();
        _pendingSingleDeleteIds = null;
        IsDeleteConfirmationOpen = false;
        PendingDeleteCount = 0;
        PendingDeleteMessage = string.Empty;

        if (targets.Length == 0)
        {
            return;
        }

        foreach (var row in targets)
        {
            if (_browserLauncher.GetSession(row.Id) is not null || row.IsRunning)
            {
                try { await _browserLauncher.StopAsync(row.Id).ConfigureAwait(false); } catch { }
            }

            await _profileRepository.DeleteAsync(row.Id).ConfigureAwait(false);
            await _profileStorage.DeleteUserDataDirectoryAsync(row.Id, row.EngineType).ConfigureAwait(false);
        }

        _dispatchToUi(() =>
        {
            var removedIds = targets.Select(t => t.Id).ToHashSet();
            _allRows.RemoveAll(r => removedIds.Contains(r.Id));
            foreach (var id in removedIds)
            {
                _profilesById.Remove(id);
            }

            ApplyFilters();
            RecalculateCounts();
            FeedbackMessage = $"Đã xóa {targets.Length} hồ sơ.";
        });
    }

    private void ApplyFilters()
    {
        var query = SearchQuery?.Trim() ?? string.Empty;
        var groupId = SelectedGroupFilter?.Value;
        var tagId = SelectedTagFilter?.Value;
        var engine = SelectedEngineFilter?.Value;
        var status = SelectedStatusFilter?.Value;

        var matched = _allRows.Where(row =>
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

            if (status.HasValue && row.Status != status.Value)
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
        SelectedCount = _allRows.Count(r => r.IsSelected);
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
        RunningCount = _allRows.Count(r => r.Status == ProfileStatus.Running);
        StoppedCount = _allRows.Count(r => r.Status == ProfileStatus.Stopped);
        var totalRamBytes = _allRows
            .Where(r => r.Status == ProfileStatus.Running)
            .Sum(r => Math.Max(0L, r.RamBytes));
        TotalRamDisplay = $"{totalRamBytes / (1024d * 1024d):0.0} MB";
        OnPropertyChanged(nameof(HasNoProfiles));
        OnPropertyChanged(nameof(ShowEmptyLibraryState));
        OnPropertyChanged(nameof(ShowEmptyFilterState));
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
