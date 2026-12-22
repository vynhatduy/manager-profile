using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Interfaces;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    public const string ThemeSettingKey = "ui.theme";

    private readonly IAppSettingsRepository _settingsRepository;
    private readonly Action<Action> _dispatchToUi;

    public MainWindowViewModel(
        string databasePath,
        string platformName,
        IAppSettingsRepository settingsRepository,
        ProfilesDashboardViewModel dashboard,
        ProxiesViewModel? proxiesViewModel = null,
        ExtensionsViewModel? extensionsViewModel = null,
        BrowserCoresViewModel? browserCoresViewModel = null,
        SettingsViewModel? settingsViewModel = null,
        Action<Action>? dispatchToUi = null,
        AutomationViewModel? automationViewModel = null)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);
        ArgumentNullException.ThrowIfNull(dashboard);

        DatabasePath = databasePath;
        PlatformName = platformName;
        _settingsRepository = settingsRepository;
        Dashboard = dashboard;
        ProxiesPage = proxiesViewModel;
        ExtensionsPage = extensionsViewModel;
        BrowserCoresPage = browserCoresViewModel;
        AutomationPage = automationViewModel;
        SettingsPage = settingsViewModel;
        _dispatchToUi = dispatchToUi ?? (action => action());

        ProxiesPlaceholder = new PlaceholderSectionViewModel(
            NavigationSection.Proxies,
            "Proxy Pool",
            "Bulk import HTTP/HTTPS/SOCKS5 proxies, run live latency & GeoIP checks, and assign proxies to profile groups.",
            BrowserIconCatalog.NavProxiesPath);

        ExtensionsPlaceholder = new PlaceholderSectionViewModel(
            NavigationSection.Extensions,
            "Extensions",
            "Manage unpacked Chromium extensions and bind extension bundles per profile.",
            BrowserIconCatalog.NavExtensionsPath);

        BrowserCoresPlaceholder = new PlaceholderSectionViewModel(
            NavigationSection.BrowserCores,
            "Lõi trình duyệt",
            "Inspect detected system browsers (Chrome, Edge, Brave, Cốc Cốc) and download/manage Portable Chromium cores.",
            BrowserIconCatalog.NavCoresPath);

        SettingsPlaceholder = new PlaceholderSectionViewModel(
            NavigationSection.Settings,
            "Settings",
            "Configure local API port, default browser paths, theme preference, and storage directories.",
            BrowserIconCatalog.NavSettingsPath,
            "Theme toggle active in topbar");

        _currentPage = Dashboard;
    }

    public event EventHandler<bool>? ThemeChanged;

    public string AppTitle => "ManagerProfile";
    public string PlatformName { get; }
    public string DatabasePath { get; }

    public ProfilesDashboardViewModel Dashboard { get; }
    public ProxiesViewModel? ProxiesPage { get; }
    public ExtensionsViewModel? ExtensionsPage { get; }
    public BrowserCoresViewModel? BrowserCoresPage { get; }
    public AutomationViewModel? AutomationPage { get; }
    public SettingsViewModel? SettingsPage { get; }
    public PlaceholderSectionViewModel ProxiesPlaceholder { get; }
    public PlaceholderSectionViewModel ExtensionsPlaceholder { get; }
    public PlaceholderSectionViewModel BrowserCoresPlaceholder { get; }
    public PlaceholderSectionViewModel SettingsPlaceholder { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProfilesSelected))]
    [NotifyPropertyChangedFor(nameof(IsProxiesSelected))]
    [NotifyPropertyChangedFor(nameof(IsExtensionsSelected))]
    [NotifyPropertyChangedFor(nameof(IsBrowserCoresSelected))]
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
    private bool _isDarkTheme = true;

    [ObservableProperty]
    private int _schemaVersion;

    [ObservableProperty]
    private bool _isApiRunning;

    [ObservableProperty]
    private string _apiEndpointUrl = string.Empty;

    [ObservableProperty]
    private string _apiStatusText = "API: Starting...";

    [ObservableProperty]
    private string _statusMessage = "Initializing local database...";

    public bool IsProfilesSelected => SelectedSection == NavigationSection.Profiles;
    public bool IsProxiesSelected => SelectedSection == NavigationSection.Proxies;
    public bool IsExtensionsSelected => SelectedSection == NavigationSection.Extensions;
    public bool IsBrowserCoresSelected => SelectedSection == NavigationSection.BrowserCores;
    public bool IsAutomationSelected => SelectedSection == NavigationSection.Automation;
    public bool IsSettingsSelected => SelectedSection == NavigationSection.Settings;
    public bool ShowPageHeader => SelectedSection != NavigationSection.Profiles;
    public double SidebarWidth => IsSidebarCollapsed ? 68 : 228;
    public string SidebarCollapseIconPath => IsSidebarCollapsed ? AppIconCatalog.ChevronRight : AppIconCatalog.ChevronLeft;
    public string SidebarCollapseTooltip => IsSidebarCollapsed ? "Mở rộng thanh điều hướng" : "Thu gọn thanh điều hướng";

    public string PageTitle => SelectedSection switch
    {
        NavigationSection.Profiles => "Hồ sơ",
        NavigationSection.Proxies => "Kho Proxy",
        NavigationSection.Extensions => "Extensions",
        NavigationSection.BrowserCores => "Lõi trình duyệt",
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
    public void NavigateProxies() => NavigateTo(NavigationSection.Proxies);

    [RelayCommand]
    public void NavigateExtensions() => NavigateTo(NavigationSection.Extensions);

    [RelayCommand]
    public void NavigateBrowserCores() => NavigateTo(NavigationSection.BrowserCores);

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
            NavigationSection.Proxies => ProxiesPage is not null ? ProxiesPage : ProxiesPlaceholder,
            NavigationSection.Extensions => ExtensionsPage is not null ? ExtensionsPage : ExtensionsPlaceholder,
            NavigationSection.BrowserCores => BrowserCoresPage is not null ? BrowserCoresPage : BrowserCoresPlaceholder,
            NavigationSection.Automation => AutomationPage is not null ? AutomationPage : SettingsPlaceholder,
            NavigationSection.Settings => SettingsPage is not null ? SettingsPage : SettingsPlaceholder,
            _ => Dashboard,
        };

        switch (section)
        {
            case NavigationSection.Profiles:
                _ = Dashboard.LoadAsync();
                break;
            case NavigationSection.Proxies when ProxiesPage is not null:
                _ = ProxiesPage.LoadAsync();
                break;
            case NavigationSection.Extensions when ExtensionsPage is not null:
                _ = ExtensionsPage.LoadAsync();
                break;
            case NavigationSection.BrowserCores when BrowserCoresPage is not null:
                _ = BrowserCoresPage.LoadAsync();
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
            StatusMessage = $"Theme switched to {themeValue} • {PlatformName}";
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
                ApiStatusText = string.IsNullOrWhiteSpace(apiError) ? "API: Stopped" : "API: Unavailable";
            }

            StatusMessage = string.IsNullOrWhiteSpace(apiError)
                ? $"Ready • SQLite v{schemaVersion} • {PlatformName}"
                : $"Ready (API error: {apiError}) • SQLite v{schemaVersion}";
        });
    }

    public void ApplyStartupError(string errorMessage) =>
        _dispatchToUi(() =>
        {
            IsApiRunning = false;
            ApiStatusText = "API: Error";
            StatusMessage = $"Startup error: {errorMessage}";
        });

    public void UpdatePlaceholderBadges()
    {
        ProxiesPlaceholder.SummaryBadge = $"{Dashboard.ProxyCount} saved";
        ExtensionsPlaceholder.SummaryBadge = $"{Dashboard.ExtensionCount} saved";
        BrowserCoresPlaceholder.SummaryBadge = $"{Dashboard.BrowserCoreCount} detected / installed";
        SettingsPlaceholder.SummaryBadge = $"Theme: {CurrentThemeName}";
    }

    public void Dispose()
    {
        Dashboard.Dispose();
        AutomationPage?.Dispose();
    }
}
