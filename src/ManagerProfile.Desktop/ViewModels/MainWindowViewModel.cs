using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Versioning;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    public const string ThemeSettingKey = "ui.theme";

    private readonly IAppSettingsRepository _settingsRepository;
    private readonly IAppUpdateService? _appUpdateService;
    private readonly Action<Action> _dispatchToUi;
    private AppUpdateInfo? _latestUpdateInfo;
    private string _dismissedBannerVersion = string.Empty;

    public MainWindowViewModel(
        string databasePath,
        string platformName,
        IAppSettingsRepository settingsRepository,
        ProfilesDashboardViewModel dashboard,
        ProxiesViewModel? proxiesViewModel = null,
        ExtensionsViewModel? extensionsViewModel = null,
        SettingsViewModel? settingsViewModel = null,
        Action<Action>? dispatchToUi = null,
        AutomationViewModel? automationViewModel = null,
        CloudPhonesViewModel? cloudPhonesViewModel = null,
        IAppUpdateService? appUpdateService = null)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);
        ArgumentNullException.ThrowIfNull(dashboard);

        DatabasePath = databasePath;
        PlatformName = platformName;
        _settingsRepository = settingsRepository;
        _appUpdateService = appUpdateService;
        Dashboard = dashboard;
        CloudPhonesPage = cloudPhonesViewModel;
        ProxiesPage = proxiesViewModel;
        ExtensionsPage = extensionsViewModel;
        AutomationPage = automationViewModel;
        SettingsPage = settingsViewModel;
        _dispatchToUi = dispatchToUi ?? (action => action());
        _currentAppVersion = appUpdateService?.GetCurrentVersion()
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)
            ?? "1.0.0";

        if (CloudPhonesPage is not null)
        {
            CloudPhonesPage.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(CloudPhonesViewModel.RunningCount) or nameof(CloudPhonesViewModel.TotalCount))
                {
                    OnPropertyChanged(nameof(RunningPhoneCount));
                    OnPropertyChanged(nameof(TotalPhoneCount));
                    OnPropertyChanged(nameof(PhonesStatsText));
                }
            };
        }

        ProxiesPlaceholder = new PlaceholderSectionViewModel(
            NavigationSection.Proxies,
            "Kho Proxy",
            "Nhập hàng loạt Proxy HTTP/HTTPS/SOCKS5, kiểm tra Live/GeoIP và gán Proxy cho nhóm hồ sơ.",
            BrowserIconCatalog.NavProxiesPath);

        ExtensionsPlaceholder = new PlaceholderSectionViewModel(
            NavigationSection.Extensions,
            "Extensions",
            "Quản lý Extension Chromium đã giải nén và gắn Extension cho từng hồ sơ.",
            BrowserIconCatalog.NavExtensionsPath);

        SettingsPlaceholder = new PlaceholderSectionViewModel(
            NavigationSection.Settings,
            "Cài đặt",
            "Cấu hình cổng Local API, giao diện Sáng/Tối và thư mục lưu trữ.",
            BrowserIconCatalog.NavSettingsPath,
            "Chuyển Sáng/Tối ở thanh điều hướng");

        _currentPage = Dashboard;
    }

    public event EventHandler<bool>? ThemeChanged;

    public string AppTitle => "ManagerProfile";
    public string PlatformName { get; }
    public string DatabasePath { get; }

    public ProfilesDashboardViewModel Dashboard { get; }
    public CloudPhonesViewModel? CloudPhonesPage { get; }
    public ProxiesViewModel? ProxiesPage { get; }
    public ExtensionsViewModel? ExtensionsPage { get; }
    public AutomationViewModel? AutomationPage { get; }
    public SettingsViewModel? SettingsPage { get; }
    public PlaceholderSectionViewModel ProxiesPlaceholder { get; }
    public PlaceholderSectionViewModel ExtensionsPlaceholder { get; }
    public PlaceholderSectionViewModel SettingsPlaceholder { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProfilesSelected))]
    [NotifyPropertyChangedFor(nameof(IsCloudPhonesSelected))]
    [NotifyPropertyChangedFor(nameof(IsProxiesSelected))]
    [NotifyPropertyChangedFor(nameof(IsExtensionsSelected))]
    [NotifyPropertyChangedFor(nameof(IsAutomationSelected))]
    [NotifyPropertyChangedFor(nameof(IsSettingsSelected))]
    [NotifyPropertyChangedFor(nameof(ShowPageHeader))]
    [NotifyPropertyChangedFor(nameof(PageTitle))]
    private NavigationSection _selectedSection = NavigationSection.Profiles;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarWidth))]
    [NotifyPropertyChangedFor(nameof(SidebarCollapseIconPath))]
    [NotifyPropertyChangedFor(nameof(SidebarCollapseTooltip))]
    private bool _isSidebarCollapsed;

    [ObservableProperty]
    private ViewModelBase _currentPage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentThemeName))]
    [NotifyPropertyChangedFor(nameof(ThemeToggleLabel))]
    [NotifyPropertyChangedFor(nameof(ThemeIconPath))]
    private bool _isDarkTheme;

    [ObservableProperty]
    private int _schemaVersion;

    [ObservableProperty]
    private bool _isApiRunning;

    [ObservableProperty]
    private string _apiEndpointUrl = string.Empty;

    [ObservableProperty]
    private string _apiStatusText = "API: Đang khởi động...";

    [ObservableProperty]
    private string _statusMessage = "Đang khởi tạo cơ sở dữ liệu cục bộ...";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateBadgeText))]
    [NotifyPropertyChangedFor(nameof(UpdateBannerMessage))]
    private bool _hasAvailableUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateBadgeText))]
    [NotifyPropertyChangedFor(nameof(UpdateBannerMessage))]
    private string _availableUpdateVersion = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateBannerMessage))]
    private string _currentAppVersion = "1.0.0";

    [ObservableProperty]
    private bool _isUpdateBannerVisible;

    public string UpdateBadgeText => string.IsNullOrWhiteSpace(AvailableUpdateVersion)
        ? "Có bản cập nhật mới"
        : $"Có bản mới v{AvailableUpdateVersion}";

    public string UpdateBannerMessage => string.IsNullOrWhiteSpace(AvailableUpdateVersion)
        ? "Đã có phiên bản mới ManagerProfile"
        : $"Đã có phiên bản mới ManagerProfile v{AvailableUpdateVersion} (hiện tại v{CurrentAppVersion})";

    public void ApplyUpdateCheckResult(AppUpdateCheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _dispatchToUi(() =>
        {
            if (!result.Succeeded)
            {
                return;
            }

            if (result.UpdateInfo is { IsUpdateAvailable: true } info &&
                !result.IsSkipped &&
                !string.IsNullOrWhiteSpace(info.LatestVersion))
            {
                var normalizedLatest = AppVersionComparer.Normalize(info.LatestVersion);
                var normalizedCurrent = AppVersionComparer.Normalize(info.CurrentVersion);
                _latestUpdateInfo = info;
                if (!string.IsNullOrWhiteSpace(normalizedCurrent))
                {
                    CurrentAppVersion = normalizedCurrent;
                }

                AvailableUpdateVersion = string.IsNullOrWhiteSpace(normalizedLatest)
                    ? info.LatestVersion.TrimStart('v', 'V')
                    : normalizedLatest;
                HasAvailableUpdate = true;
                IsUpdateBannerVisible = !AppVersionComparer.IsSameVersion(_dismissedBannerVersion, AvailableUpdateVersion);
            }
            else
            {
                _latestUpdateInfo = null;
                AvailableUpdateVersion = string.Empty;
                HasAvailableUpdate = false;
                IsUpdateBannerVisible = false;
            }
        });
    }

    [RelayCommand]
    public void OpenUpdates() => NavigateTo(NavigationSection.Settings);

    [RelayCommand]
    public async Task OpenAndDownloadUpdateAsync()
    {
        var pendingInfo = _latestUpdateInfo;
        NavigateTo(NavigationSection.Settings);
        if (SettingsPage is not null)
        {
            await SettingsPage.StartDownloadIfNeededAsync(pendingInfo).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    public async Task SkipAvailableUpdateAsync()
    {
        var version = AvailableUpdateVersion;
        if (string.IsNullOrWhiteSpace(version))
        {
            return;
        }

        if (_appUpdateService is not null)
        {
            try
            {
                await _appUpdateService.SkipVersionAsync(version).ConfigureAwait(false);
            }
            catch
            {
                // Non-fatal UI fallback: still hide locally in current session.
            }
        }

        _dispatchToUi(() =>
        {
            _latestUpdateInfo = null;
            AvailableUpdateVersion = string.Empty;
            HasAvailableUpdate = false;
            IsUpdateBannerVisible = false;
            SettingsPage?.ClearSkippedUpdate(version);
        });
    }

    [RelayCommand]
    public void DismissUpdateBanner()
    {
        _dismissedBannerVersion = AvailableUpdateVersion;
        IsUpdateBannerVisible = false;
    }

    public bool IsProfilesSelected => SelectedSection == NavigationSection.Profiles;
    public bool IsCloudPhonesSelected => SelectedSection == NavigationSection.CloudPhones;
    public bool IsProxiesSelected => SelectedSection == NavigationSection.Proxies;
    public bool IsExtensionsSelected => SelectedSection == NavigationSection.Extensions;
    public bool IsAutomationSelected => SelectedSection == NavigationSection.Automation;
    public bool IsSettingsSelected => SelectedSection == NavigationSection.Settings;
    public bool ShowPageHeader => SelectedSection is not NavigationSection.Profiles and not NavigationSection.CloudPhones;
    public bool HasCloudPhonesPage => CloudPhonesPage is not null;
    public int RunningPhoneCount => CloudPhonesPage?.RunningCount ?? 0;
    public int TotalPhoneCount => CloudPhonesPage?.TotalCount ?? 0;
    public string PhonesStatsText => $"{RunningPhoneCount}/{TotalPhoneCount}";
    public double SidebarWidth => IsSidebarCollapsed ? 64 : 220;

    public string AppVersionBadge => FormatVersionBadge(Assembly.GetExecutingAssembly().GetName().Version);

    internal static string FormatVersionBadge(Version? version) =>
        version is null ? "v1.0" : $"v{version.Major}.{version.Minor}";
    public string SidebarCollapseIconPath => IsSidebarCollapsed ? AppIconCatalog.ChevronRight : AppIconCatalog.ChevronLeft;
    public string SidebarCollapseTooltip => IsSidebarCollapsed ? "Mở rộng thanh điều hướng" : "Thu gọn thanh điều hướng";

    public string PageTitle => SelectedSection switch
    {
        NavigationSection.Profiles => "Hồ sơ",
        NavigationSection.CloudPhones => "Cloud Phone",
        NavigationSection.Proxies => "Kho Proxy & VPN",
        NavigationSection.Extensions => "Extensions",
        NavigationSection.Automation => "Automation & Nodes",
        NavigationSection.Settings => "Cài đặt",
        _ => "Hồ sơ",
    };

    public string CurrentThemeName => IsDarkTheme ? "Dark" : "Light";
    public string ThemeToggleLabel => IsDarkTheme ? "Nền sáng" : "Nền tối";
    public string ThemeIconPath => IsDarkTheme ? AppIconCatalog.Sun : AppIconCatalog.Moon;

    [RelayCommand]
    public void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

    [RelayCommand]
    public void NavigateProfiles() => NavigateTo(NavigationSection.Profiles);

    [RelayCommand]
    public void NavigateCloudPhones() => NavigateTo(NavigationSection.CloudPhones);

    public void NavigateProxiesToVpnTab()
    {
        if (ProxiesPage is not null)
        {
            ProxiesPage.SelectTab(ProxyVaultTab.Vpns);
        }

        NavigateTo(NavigationSection.Proxies);
    }

    [RelayCommand]
    public void NavigateProxies() => NavigateTo(NavigationSection.Proxies);

    [RelayCommand]
    public void NavigateExtensions() => NavigateTo(NavigationSection.Extensions);

    [RelayCommand]
    public void NavigateAutomation() => NavigateTo(NavigationSection.Automation);

    [RelayCommand]
    public void NavigateSettings() => NavigateTo(NavigationSection.Settings);

    public void NavigateTo(NavigationSection section)
    {
        SelectedSection = section;
        UpdatePlaceholderBadges();

        CurrentPage = section switch
        {
            NavigationSection.Profiles => Dashboard,
            NavigationSection.CloudPhones => CloudPhonesPage is not null ? CloudPhonesPage : Dashboard,
            NavigationSection.Proxies => ProxiesPage is not null ? ProxiesPage : ProxiesPlaceholder,
            NavigationSection.Extensions => ExtensionsPage is not null ? ExtensionsPage : ExtensionsPlaceholder,
            NavigationSection.Automation => AutomationPage is not null ? AutomationPage : SettingsPlaceholder,
            NavigationSection.Settings => SettingsPage is not null ? SettingsPage : SettingsPlaceholder,
            _ => Dashboard,
        };

        switch (section)
        {
            case NavigationSection.Profiles:
                _ = Dashboard.LoadAsync();
                break;
            case NavigationSection.CloudPhones when CloudPhonesPage is not null:
                _ = CloudPhonesPage.LoadAsync();
                break;
            case NavigationSection.Proxies when ProxiesPage is not null:
                _ = ProxiesPage.LoadAsync();
                break;
            case NavigationSection.Extensions when ExtensionsPage is not null:
                _ = ExtensionsPage.LoadAsync();
                break;
            case NavigationSection.Automation when AutomationPage is not null:
                _ = AutomationPage.LoadAsync();
                break;
            case NavigationSection.Settings when SettingsPage is not null:
                _ = SettingsPage.LoadAsync();
                break;
        }
    }

    public void ApplyTheme(bool isDark)
    {
        IsDarkTheme = isDark;
        ThemeChanged?.Invoke(this, isDark);
    }

    [RelayCommand]
    public async Task ToggleThemeAsync()
    {
        var nextIsDark = !IsDarkTheme;
        var themeValue = nextIsDark ? "Dark" : "Light";
        _dispatchToUi(() => ApplyTheme(nextIsDark));
        await _settingsRepository.SetAsync(ThemeSettingKey, themeValue).ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            UpdatePlaceholderBadges();
            StatusMessage = $"Đã chuyển giao diện {(nextIsDark ? "Tối" : "Sáng")} • {PlatformName}";
        });
    }

    public void ApplyStartupStatus(int schemaVersion, bool isDarkTheme, string? apiUrl, int? apiPort, string? apiError)
    {
        _dispatchToUi(() =>
        {
            SchemaVersion = schemaVersion;
            ApplyTheme(isDarkTheme);

            if (!string.IsNullOrWhiteSpace(apiUrl) && apiPort.HasValue)
            {
                IsApiRunning = true;
                ApiEndpointUrl = apiUrl;
                ApiStatusText = $"API: {new Uri(apiUrl).Host}:{apiPort.Value}";
            }
            else
            {
                IsApiRunning = false;
                ApiEndpointUrl = string.Empty;
                ApiStatusText = string.IsNullOrWhiteSpace(apiError) ? "API: Đã dừng" : "API: Không khả dụng";
            }

            StatusMessage = string.IsNullOrWhiteSpace(apiError)
                ? $"Sẵn sàng • SQLite v{schemaVersion} • {PlatformName}"
                : $"Sẵn sàng (lỗi API: {apiError}) • SQLite v{schemaVersion}";
        });
    }

    public void ApplyStartupError(string errorMessage) =>
        _dispatchToUi(() =>
        {
            IsApiRunning = false;
            ApiStatusText = "API: Lỗi";
            StatusMessage = $"Lỗi khởi động: {errorMessage}";
        });

    public void UpdatePlaceholderBadges()
    {
        ProxiesPlaceholder.SummaryBadge = $"Đã lưu {Dashboard.ProxyCount}";
        ExtensionsPlaceholder.SummaryBadge = $"Đã lưu {Dashboard.ExtensionCount}";
        SettingsPlaceholder.SummaryBadge = $"Giao diện: {(IsDarkTheme ? "Tối" : "Sáng")}";
    }

    public void Dispose()
    {
        Dashboard.Dispose();
        AutomationPage?.Dispose();
    }
}
