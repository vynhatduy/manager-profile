using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.Services;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Desktop.Views;

namespace ManagerProfile.Desktop;

public partial class App : Application
{
    private AppServices? _services;
    private MainWindowViewModel? _viewModel;
    private DispatcherTimer? _telemetryTimer;
    private CancellationTokenSource? _startupUpdateCts;
    private readonly Dictionary<Guid, VirtualPhoneScreenWindow> _openPhoneWindows = new();
    private bool _shutdownStarted;
    private bool _shutdownCompleted;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = new AppServices();
            MainWindow? mainWindow = null;
            MainWindowViewModel? viewModel = null;
            ProxiesViewModel? proxiesVm = null;
            CloudPhonesViewModel? cloudPhonesVm = null;
            var dashboard = new ProfilesDashboardViewModel(
                services.Profiles,
                services.Groups,
                services.Tags,
                services.Proxies,
                services.BrowserCores,
                services.Extensions,
                services.ProfileStorage,
                services.BrowserLauncher,
                dispatchToUi: action => Dispatcher.UIThread.Post(action),
                settingsRepository: services.AppSettings,
                fingerprintGenerator: services.FingerprintGenerator,
                windowManager: services.WindowManager,
                screenWorkAreaProvider: () =>
                {
                    var area = mainWindow?.Screens.ScreenFromVisual(mainWindow)?.WorkingArea
                        ?? mainWindow?.Screens.Primary?.WorkingArea;
                    return area is { Width: > 0, Height: > 0 } rect
                        ? new ScreenWorkArea(rect.X, rect.Y, rect.Width, rect.Height)
                        : new ScreenWorkArea(0, 0, 1920, 1080);
                },
                windowSynchronizer: services.WindowSynchronizer,
                cloudSyncService: services.CloudSync,
                autoProfileConfigurator: services.AutoProfileConfigurator,
                browserDependencyService: services.BrowserDependencyService,
                clipboardWriter: async text =>
                {
                    var clipboard = mainWindow?.Clipboard;
                    if (clipboard is null)
                    {
                        return false;
                    }

                    await clipboard.SetTextAsync(text);
                    return true;
                },
                proxyChecker: services.ProxyChecker,
                bulkTransfer: services.BulkTransfer,
                cacheCleaner: services.CacheCleaner,
                proxyAutoAssign: services.ProxyAutoAssign,
                bulkImportFilePicker: () => PickFileAsync(
                    mainWindow,
                    "Nhập danh sách hồ sơ (CSV / JSON)",
                    [
                        new FilePickerFileType("Profile Bulk Files (*.csv, *.json)") { Patterns = ["*.csv", "*.json"] },
                        new FilePickerFileType("CSV Files (*.csv)") { Patterns = ["*.csv"] },
                        new FilePickerFileType("JSON Files (*.json)") { Patterns = ["*.json"] },
                    ]),
                bulkExportFilePicker: (suggestedName, ext) => SaveFileAsync(
                    mainWindow,
                    "Xuất danh sách hồ sơ",
                    suggestedName,
                    ext,
                    ext == "json"
                        ? [new FilePickerFileType("JSON Files (*.json)") { Patterns = ["*.json"] }]
                        : [new FilePickerFileType("CSV Files (*.csv)") { Patterns = ["*.csv"] }]),
                cookieOpenFilePicker: () => PickFileAsync(
                    mainWindow,
                    "Chọn tệp Cookie (JSON / Netscape)",
                    [
                        new FilePickerFileType("Cookie Files (*.json, *.txt)") { Patterns = ["*.json", "*.txt"] },
                        new FilePickerFileType("JSON Cookies (*.json)") { Patterns = ["*.json"] },
                        new FilePickerFileType("Netscape Cookies (*.txt)") { Patterns = ["*.txt"] },
                    ]),
                cookieSaveFilePicker: suggestedName => SaveFileAsync(
                    mainWindow,
                    "Xuất Cookie hồ sơ",
                    suggestedName,
                    "json",
                    [
                        new FilePickerFileType("JSON Cookies (*.json)") { Patterns = ["*.json"] },
                        new FilePickerFileType("Netscape Cookies (*.txt)") { Patterns = ["*.txt"] },
                    ]),
                folderPicker: () => PickFolderAsync(mainWindow, "Chọn thư mục xuất Cookie hàng loạt"),
                vpnProfileRepository: services.VpnProfiles,
                vpnChecker: services.VpnChecker,
                singBoxEngineManager: services.SingBoxEngineManager,
                navigateToVpnVaultAction: () => viewModel?.NavigateProxiesToVpnTab(),
                vpnAutoConfigurator: services.VpnAutoConfigurator,
                warpProvisioner: services.CloudflareWarpProvisioner,
                vpnConfigParser: services.VpnConfigParser,
                onVpnVaultChanged: () => proxiesVm is not null ? proxiesVm.LoadVpnsAsync() : Task.CompletedTask,
                openFolderAction: OpenFolderInOsExplorer,
                openSettingsAction: () => viewModel?.NavigateTo(NavigationSection.Settings));

            proxiesVm = new ProxiesViewModel(
                services.Proxies,
                services.Groups,
                services.Profiles,
                services.ProxyChecker,
                dispatchToUi: action => Dispatcher.UIThread.Post(action),
                proxyAutoAssign: services.ProxyAutoAssign,
                vpnRepository: services.VpnProfiles,
                vpnChecker: services.VpnChecker,
                vpnParser: services.VpnConfigParser,
                singBoxEngineManager: services.SingBoxEngineManager,
                vpnConfigFilePicker: () => PickFileAsync(
                    mainWindow,
                    "Chọn file cấu hình WireGuard (.conf)",
                    [
                        new FilePickerFileType("WireGuard Config (*.conf)") { Patterns = ["*.conf"] },
                        new FilePickerFileType("All Files (*.*)") { Patterns = ["*.*"] },
                    ]),
                vpnProviderRepository: services.VpnProviders,
                warpProvisioner: services.CloudflareWarpProvisioner,
                vpnProviderSyncService: services.VpnProviderSyncService,
                protonFilePicker: () => PickFileAsync(
                    mainWindow,
                    "Chọn gói cấu hình ProtonVPN (.conf / .zip)",
                    [
                        new FilePickerFileType("ProtonVPN Config (*.conf, *.zip)") { Patterns = ["*.conf", "*.zip"] },
                        new FilePickerFileType("WireGuard Config (*.conf)") { Patterns = ["*.conf"] },
                        new FilePickerFileType("ZIP Archive (*.zip)") { Patterns = ["*.zip"] },
                    ]),
                openUrlAction: OpenExternalHttpUrl);

            var extensionsVm = new ExtensionsViewModel(
                services.Extensions,
                services.Profiles,
                dispatchToUi: action => Dispatcher.UIThread.Post(action),
                folderPicker: () => PickFolderAsync(mainWindow, "Chọn thư mục Extension đã giải nén"));

            var automationVm = new AutomationViewModel(
                services.ScheduledJobs,
                services.Groups,
                services.AutomationScheduler,
                services.RemoteNodes,
                services.RemoteNodeClient,
                dispatchToUi: action => Dispatcher.UIThread.Post(action),
                profileRepository: services.Profiles,
                batchRunner: services.BatchAutomationRunner,
                scriptFilePicker: () => PickFileAsync(
                    mainWindow,
                    "Chọn kịch bản Automation (Python / Node / Shell)",
                    [
                        new FilePickerFileType("Scripts (*.py, *.js, *.sh)") { Patterns = ["*.py", "*.js", "*.mjs", "*.cjs", "*.sh"] },
                        new FilePickerFileType("All Files (*.*)") { Patterns = ["*.*"] },
                    ]),
                clipboardWriter: async text =>
                {
                    var clipboard = mainWindow?.Clipboard;
                    if (clipboard is null) return false;
                    await clipboard.SetTextAsync(text);
                    return true;
                });

            var updateState = new AppUpdateStateViewModel(
                updateService: services.AppUpdater,
                dispatchToUi: action => Dispatcher.UIThread.Post(action),
                openUrlAction: OpenExternalHttpUrl,
                openFolderAction: OpenFolderInOsExplorer,
                requestAppShutdownAction: () => Dispatcher.UIThread.Post(() => desktop.Shutdown()),
                runningWorkloadCountProvider: () => (services.BrowserLauncher.ActiveSessions.Count, cloudPhonesVm?.RunningCount ?? 0));

            var settingsVm = new SettingsViewModel(
                services.AppSettings,
                services.ProfileStorageOptions.ProfilesRootDirectory,
                services.CoreManagerOptions.CoresDirectory,
                onThemeChanged: isDark => viewModel?.ApplyTheme(isDark),
                dispatchToUi: action => Dispatcher.UIThread.Post(action),
                cloudSyncService: services.CloudSync,
                profilesFolderPicker: () => PickFolderAsync(mainWindow, "Chọn thư mục lưu hồ sơ"),
                coresFolderPicker: () => PickFolderAsync(mainWindow, "Chọn thư mục gói tài nguyên trình duyệt"),
                onCoresDirectoryChanged: dir => services.CoreManagerOptions.UpdateCoresDirectory(dir),
                onApiAuthChanged: (requireAuth, apiKey) =>
                {
                    services.LocalApiServer.UpdateAuthConfiguration(requireAuth, apiKey);
                    services.UpdateCachedApiKey(apiKey);
                },
                clipboardWriter: async text =>
                {
                    var clipboard = mainWindow?.Clipboard;
                    if (clipboard is null)
                    {
                        return false;
                    }

                    await clipboard.SetTextAsync(text);
                    return true;
                },
                cacheCleaner: services.CacheCleaner,
                diagnosticsService: services.Diagnostics,
                updateService: services.AppUpdater,
                apiStatusProvider: () => viewModel?.ApiStatusText ?? "—",
                openUrlAction: OpenExternalHttpUrl,
                openFolderAction: OpenFolderInOsExplorer,
                requestAppShutdownAction: () => Dispatcher.UIThread.Post(() => desktop.Shutdown()),
                runningWorkloadCountProvider: () => (services.BrowserLauncher.ActiveSessions.Count, cloudPhonesVm?.RunningCount ?? 0),
                updateState: updateState,
                browserDetector: services.BrowserDetector,
                browserExecutablePicker: engine => PickFileAsync(
                    mainWindow,
                    $"Chọn file thực thi cho {ManagerProfile.Core.Models.BrowserCoreAvailabilityMessages.GetEngineDisplayName(engine)}",
                    OperatingSystem.IsWindows()
                        ? [
                            new FilePickerFileType("Executable (*.exe)") { Patterns = ["*.exe"] },
                            new FilePickerFileType("All Files (*.*)") { Patterns = ["*.*"] },
                          ]
                        : [new FilePickerFileType("All Files (*.*)") { Patterns = ["*.*"] }]));

            cloudPhonesVm = new CloudPhonesViewModel(
                services.PhoneManager,
                services.MobileDeviceSpecGenerator,
                services.Proxies,
                services.Groups,
                services.Tags,
                dispatchToUi: action => Dispatcher.UIThread.Post(action),
                providerRepository: services.PhoneProviders,
                scrcpyLauncher: services.ScrcpyLauncher,
                appCatalogService: services.PhoneAppCatalog,
                apkFilePicker: async () =>
                {
                    if (mainWindow is null) return null;
                    var files = await mainWindow.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        Title = "Chọn file Android APK / XAPK / APKM cục bộ",
                        AllowMultiple = false,
                        FileTypeFilter = [new FilePickerFileType("Android Package (*.apk, *.xapk, *.apkm)") { Patterns = ["*.apk", "*.xapk", "*.apkm"] }],
                    }).ConfigureAwait(true);

                    return files.Count > 0 ? files[0].TryGetLocalPath() : null;
                },
                appPackageManager: services.PhoneAppPackageManager,
                openSharedApkFolder: () => OpenFolderInOsExplorer(services.PhoneAppPackageManager.SharedApkRootDirectory),
                vpnProfileRepository: services.VpnProfiles,
                vpnAutoConfigurator: services.VpnAutoConfigurator,
                warpProvisioner: services.CloudflareWarpProvisioner,
                vpnChecker: services.VpnChecker,
                onVpnVaultChanged: () => proxiesVm is not null ? proxiesVm.LoadVpnsAsync() : Task.CompletedTask,
                navigateToVpnVaultAction: () => viewModel?.NavigateProxiesToVpnTab(),
                redroidEnvironmentService: services.RedroidEnvironmentService);

            services.RedroidProvider.SetupStageChanged += (_, args) =>
                cloudPhonesVm.ReportSetupStage(args.PhoneId, args.Stage, args.Message);

            cloudPhonesVm.ScreenRequested += (_, phone) =>
                Dispatcher.UIThread.Post(() => OpenOrFocusPhoneScreen(mainWindow, services, phone));
            cloudPhonesVm.PhoneStopped += (_, phoneId) =>
                Dispatcher.UIThread.Post(() => ClosePhoneScreen(phoneId));

            viewModel = new MainWindowViewModel(
                services.SqliteOptions.DatabasePath,
                services.PlatformName,
                services.AppSettings,
                dashboard,
                proxiesVm,
                extensionsVm,
                settingsVm,
                dispatchToUi: action => Dispatcher.UIThread.Post(action),
                automationViewModel: automationVm,
                cloudPhonesViewModel: cloudPhonesVm,
                appUpdateService: services.AppUpdater,
                updateState: updateState);

            viewModel.ThemeChanged += OnThemeChanged;

            _services = services;
            _viewModel = viewModel;

            mainWindow = new MainWindow
            {
                DataContext = viewModel,
            };
            desktop.MainWindow = mainWindow;

            desktop.ShutdownRequested += (_, e) => HandleShutdownRequested(desktop, e);

            _telemetryTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(2),
            };
            _telemetryTimer.Tick += (_, _) =>
            {
                dashboard.RefreshTelemetry();
                if (cloudPhonesVm.RunningCount > 0)
                {
                    _ = cloudPhonesVm.RefreshTelemetryAsync();
                }
            };
            _telemetryTimer.Start();

            _startupUpdateCts?.Cancel();
            _startupUpdateCts?.Dispose();
            _startupUpdateCts = new CancellationTokenSource();
            _ = InitializeServicesAsync(desktop, mainWindow, services, viewModel, _startupUpdateCts.Token);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void OnThemeChanged(object? sender, bool isDarkTheme) =>
        RequestedThemeVariant = isDarkTheme ? ThemeVariant.Dark : ThemeVariant.Light;

    private void OpenOrFocusPhoneScreen(MainWindow? owner, AppServices services, ManagerProfile.Core.Entities.PhoneProfile phone)
    {
        if (_openPhoneWindows.TryGetValue(phone.Id, out var existing))
        {
            existing.Activate();
            return;
        }

        VirtualPhoneScreenWindow? window = null;
        var screenVm = new VirtualPhoneScreenViewModel(
            phone,
            services.PhoneManager,
            dispatchToUi: action => Dispatcher.UIThread.Post(action),
            clipboardWriter: async text =>
            {
                var clipboard = window?.Clipboard ?? owner?.Clipboard;
                if (clipboard is null) return false;
                await clipboard.SetTextAsync(text);
                return true;
            },
            pngFileSaver: async (bytes, suggestedFileName) =>
            {
                var target = window ?? (Avalonia.Controls.Window?)owner;
                if (target is null) return false;
                var file = await target.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Lưu ảnh chụp màn hình điện thoại ảo",
                    SuggestedFileName = suggestedFileName,
                    DefaultExtension = "png",
                    FileTypeChoices = [new FilePickerFileType("PNG Image") { Patterns = ["*.png"] }],
                }).ConfigureAwait(true);

                if (file is null) return false;
                await using var stream = await file.OpenWriteAsync().ConfigureAwait(true);
                await stream.WriteAsync(bytes).ConfigureAwait(true);
                return true;
            },
            enableAutoPolling: true,
            apkFilePicker: async () =>
            {
                var target = window ?? (Avalonia.Controls.Window?)owner;
                if (target is null) return null;
                var files = await target.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Chọn file Android APK để cài vào Redroid",
                    AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("Android Package (*.apk)") { Patterns = ["*.apk"] }],
                }).ConfigureAwait(true);

                return files.Count > 0 ? files[0].TryGetLocalPath() : null;
            },
            scrcpyLauncher: services.ScrcpyLauncher);

        window = new VirtualPhoneScreenWindow
        {
            DataContext = screenVm,
        };
        _openPhoneWindows[phone.Id] = window;
        window.Closed += (_, _) => _openPhoneWindows.Remove(phone.Id);
        window.Show();
    }

    private void ClosePhoneScreen(Guid phoneId)
    {
        if (_openPhoneWindows.TryGetValue(phoneId, out var window))
        {
            _openPhoneWindows.Remove(phoneId);
            window.Close();
        }
    }

    private static void OpenExternalHttpUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.ToString())
                {
                    UseShellExecute = true,
                });
            }
            else if (OperatingSystem.IsMacOS())
            {
                var info = new System.Diagnostics.ProcessStartInfo("open") { UseShellExecute = false };
                info.ArgumentList.Add(uri.ToString());
                System.Diagnostics.Process.Start(info);
            }
            else if (OperatingSystem.IsLinux())
            {
                var info = new System.Diagnostics.ProcessStartInfo("xdg-open") { UseShellExecute = false };
                info.ArgumentList.Add(uri.ToString());
                System.Diagnostics.Process.Start(info);
            }
        }
        catch
        {
            // Safe no-op on headless environments.
        }
    }

    private static void OpenFolderInOsExplorer(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(folderPath);
            if (OperatingSystem.IsWindows())
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", folderPath)
                {
                    UseShellExecute = true,
                });
            }
            else if (OperatingSystem.IsMacOS())
            {
                var info = new System.Diagnostics.ProcessStartInfo("open") { UseShellExecute = false };
                info.ArgumentList.Add(folderPath);
                System.Diagnostics.Process.Start(info);
            }
            else if (OperatingSystem.IsLinux())
            {
                var info = new System.Diagnostics.ProcessStartInfo("xdg-open") { UseShellExecute = false };
                info.ArgumentList.Add(folderPath);
                System.Diagnostics.Process.Start(info);
            }
        }
        catch
        {
            // Safe no-op on headless environments without a desktop file manager.
        }
    }

    private static async Task<string?> PickFolderAsync(MainWindow? owner, string title)
    {
        if (owner is null)
        {
            return null;
        }

        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
        }).ConfigureAwait(true);

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private static async Task<string?> PickFileAsync(
        MainWindow? owner,
        string title,
        IReadOnlyList<FilePickerFileType> fileTypes)
    {
        if (owner is null)
        {
            return null;
        }

        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = fileTypes,
        }).ConfigureAwait(true);

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private static async Task<string?> SaveFileAsync(
        MainWindow? owner,
        string title,
        string suggestedFileName,
        string defaultExtension,
        IReadOnlyList<FilePickerFileType> fileTypes)
    {
        if (owner is null)
        {
            return null;
        }

        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            DefaultExtension = defaultExtension,
            FileTypeChoices = fileTypes,
        }).ConfigureAwait(true);

        return file?.TryGetLocalPath();
    }

    private static async Task InitializeServicesAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindow mainWindow,
        AppServices services,
        MainWindowViewModel viewModel,
        CancellationToken startupUpdateToken)
    {
        try
        {
            var (schemaVersion, isDarkTheme, apiError) = await services.InitializeAsync().ConfigureAwait(false);

            var (isConfigured, savedPath, issue) = await ManagerProfile.Infrastructure.Storage.ProfileStoragePathProvider
                .LoadAndCheckConfiguredAsync(services.AppSettings)
                .ConfigureAwait(false);

            if (!isConfigured)
            {
                var confirmed = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    mainWindow.IsEnabled = false;
                    var dialog = new FirstRunSetupDialog();
                    var setupVm = new FirstRunSetupViewModel(
                        services.AppSettings,
                        services.ProfileStoragePathProvider,
                        initialPath: savedPath,
                        initialNotice: issue,
                        folderPicker: dialog.PickFolderAsync,
                        onCompleted: _ => dialog.Close());
                    dialog.AttachViewModel(setupVm);
                    await dialog.ShowDialog(mainWindow).ConfigureAwait(true);
                    mainWindow.IsEnabled = setupVm.IsConfirmed;
                    return setupVm.IsConfirmed;
                }).ConfigureAwait(false);

                if (!confirmed)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => desktop.Shutdown());
                    return;
                }
            }

            await viewModel.Dashboard.LoadAsync().ConfigureAwait(false);
            if (viewModel.SettingsPage is not null)
            {
                await viewModel.SettingsPage.LoadAsync().ConfigureAwait(false);
            }

            viewModel.ApplyStartupStatus(
                schemaVersion,
                isDarkTheme,
                services.LocalApiServer.ListeningUrl,
                services.LocalApiServer.ListeningPort,
                apiError);

            // Sync system browsers in the background after initial dashboard render.
            try
            {
                await services.BrowserDetector.SyncSystemBrowsersAsync().ConfigureAwait(false);
                await viewModel.Dashboard.LoadAsync().ConfigureAwait(false);
                if (viewModel.CloudPhonesPage is not null)
                {
                    await viewModel.CloudPhonesPage.LoadAsync().ConfigureAwait(false);
                }
                if (viewModel.SettingsPage is not null)
                {
                    await viewModel.SettingsPage.LoadAsync().ConfigureAwait(false);
                }
                viewModel.UpdatePlaceholderBadges();
            }
            catch
            {
                // Non-fatal; system browsers are re-scanned before a profile first launches.
            }

            // Gentle background check for newer GitHub releases (delayed slightly so startup stays snappy).
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), startupUpdateToken).ConfigureAwait(false);
                    var autoCheckRaw = await services.AppSettings
                        .GetAsync(UpdateSettings.AutoCheckEnabledSettingKey, startupUpdateToken)
                        .ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(autoCheckRaw))
                    {
                        autoCheckRaw = await services.AppSettings
                            .GetAsync(UpdateSettings.LegacyAutoCheckEnabledSettingKey, startupUpdateToken)
                            .ConfigureAwait(false);
                    }

                    if (string.Equals(autoCheckRaw, "false", StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    var autoApplyRaw = await services.AppSettings
                        .GetAsync(UpdateSettings.AutoApplyAfterDownloadSettingKey, startupUpdateToken)
                        .ConfigureAwait(false);
                    viewModel.UpdateState.AutoApplyAfterDownload = !string.Equals(autoApplyRaw, "false", StringComparison.OrdinalIgnoreCase);

                    var updateResult = await services.AppUpdater
                        .CheckForUpdateAsync(ignoreSkippedVersion: false, startupUpdateToken)
                        .ConfigureAwait(false);
                    viewModel.UpdateState.ApplyCheckResult(updateResult);
                }
                catch
                {
                }
            }, startupUpdateToken);
        }
        catch (Exception ex)
        {
            viewModel.ApplyStartupError(ex.Message);
        }
    }

    private void HandleShutdownRequested(IClassicDesktopStyleApplicationLifetime desktop, ShutdownRequestedEventArgs e)
    {
        if (_shutdownCompleted)
        {
            return;
        }

        e.Cancel = true;
        if (_shutdownStarted)
        {
            return;
        }

        _shutdownStarted = true;
        _startupUpdateCts?.Cancel();
        _telemetryTimer?.Stop();
        foreach (var openWindow in _openPhoneWindows.Values.ToArray())
        {
            try
            {
                openWindow.Close();
            }
            catch
            {
            }
        }
        _openPhoneWindows.Clear();

        _ = CompleteShutdownAsync(desktop);
    }

    private async Task CompleteShutdownAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            if (_services is not null)
            {
                await _services.ShutdownAsync(timeoutCts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
        }
        finally
        {
            if (_viewModel is not null)
            {
                _viewModel.ThemeChanged -= OnThemeChanged;
                _viewModel.Dispose();
            }

            _startupUpdateCts?.Dispose();
            _startupUpdateCts = null;
            _shutdownCompleted = true;
            await Dispatcher.UIThread.InvokeAsync(() => desktop.Shutdown());
        }
    }
}
