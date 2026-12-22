using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Desktop.Views;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Platform;

namespace ManagerProfile.Desktop;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var sqliteOptions = new SqliteOptions();
            var viewModel = new MainWindowViewModel(sqliteOptions.DatabasePath, PlatformInfo.CurrentOsName);
            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel,
            };

            _ = InitializeDatabaseAsync(sqliteOptions, viewModel);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task InitializeDatabaseAsync(SqliteOptions options, MainWindowViewModel viewModel)
    {
        try
        {
            var factory = new SqliteConnectionFactory(options);
            var migrator = new DatabaseMigrator(factory);
            await migrator.InitializeAsync().ConfigureAwait(false);

            var schemaVersion = await migrator.GetCurrentSchemaVersionAsync().ConfigureAwait(false);
            var profiles = await new SqliteProfileRepository(factory).GetAllAsync().ConfigureAwait(false);
            var groups = await new SqliteGroupRepository(factory).GetAllAsync().ConfigureAwait(false);
            var proxies = await new SqliteProxyRepository(factory).GetAllAsync().ConfigureAwait(false);
            var cores = await new SqliteBrowserCoreRepository(factory).GetAllAsync().ConfigureAwait(false);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                viewModel.ApplyDatabaseSummary(schemaVersion, profiles, groups.Count, proxies.Count, cores.Count);
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                viewModel.ApplyDatabaseError(ex.Message);
            });
        }
    }
}
