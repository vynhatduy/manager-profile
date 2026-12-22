using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using ManagerProfile.Desktop.Services;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Desktop.Views;

namespace ManagerProfile.Desktop;

public partial class App : Application
{
    private AppServices? _services;
    private MainWindowViewModel? _viewModel;
    private DispatcherTimer? _telemetryTimer;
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
                fingerprintGenerator: services.FingerprintGenerator);

            var proxiesVm = new ProxiesViewModel(
                services.Proxies,
                services.Groups,
                services.Profiles,
                services.ProxyChecker,
                dispatchToUi: action => Dispatcher.UIThread.Post(action));

            var extensionsVm = new ExtensionsViewModel(
                services.Extensions,
                services.Profiles,
                dispatchToUi: action => Dispatcher.UIThread.Post(action));

            var browserCoresVm = new BrowserCoresViewModel(
                services.BrowserDetector,
                services.CoreManager,
                dispatchToUi: action => Dispatcher.UIThread.Post(action));

            var viewModel = new MainWindowViewModel(
                services.SqliteOptions.DatabasePath,
                services.PlatformName,
                services.AppSettings,
                dashboard,
                proxiesVm,
                extensionsVm,
                browserCoresVm,
                dispatchToUi: action => Dispatcher.UIThread.Post(action));

            viewModel.ThemeChanged += OnThemeChanged;

            _services = services;
            _viewModel = viewModel;

            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel,
            };

            desktop.ShutdownRequested += (_, e) => HandleShutdownRequested(desktop, e);

            _telemetryTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(2),
            };
            _telemetryTimer.Tick += (_, _) => dashboard.RefreshTelemetry();
            _telemetryTimer.Start();

            _ = InitializeServicesAsync(services, viewModel);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void OnThemeChanged(object? sender, bool isDarkTheme) =>
        RequestedThemeVariant = isDarkTheme ? ThemeVariant.Dark : ThemeVariant.Light;

    private static async Task InitializeServicesAsync(AppServices services, MainWindowViewModel viewModel)
    {
        try
        {
            var (schemaVersion, isDarkTheme, apiError) = await services.InitializeAsync().ConfigureAwait(false);
            await viewModel.Dashboard.LoadAsync().ConfigureAwait(false);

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
                viewModel.UpdatePlaceholderBadges();
            }
            catch
            {
                // Non-fatal; user can re-scan from Browser Cores view in Task 3.2.
            }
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
        _telemetryTimer?.Stop();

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

            _shutdownCompleted = true;
            await Dispatcher.UIThread.InvokeAsync(() => desktop.Shutdown());
        }
    }
}
