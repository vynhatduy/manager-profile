using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Profiles;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed class Task45UxPolishUiTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-ui-task45-{Guid.NewGuid():N}");

    public Task45UxPolishUiTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task AutoProfile_QuickSingle_Batch_BasicAdvancedEditor_EmptyStates_AndThemeIconSync()
    {
        var dbPath = Path.Combine(_tempRoot, "ui45.db");
        var profilesRoot = Path.Combine(_tempRoot, "profiles");
        Directory.CreateDirectory(profilesRoot);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var groups = new SqliteGroupRepository(connFactory);
        var tags = new SqliteTagRepository(connFactory);
        var proxies = new SqliteProxyRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var settings = new SqliteAppSettingsRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesRoot), profiles, extensions);
        var fpGen = new FingerprintGenerator();
        var chromeStub = Path.Combine(_tempRoot, "fake-chrome");
        await File.WriteAllTextAsync(chromeStub, "stub");
        await cores.CreateAsync(new BrowserCore
        {
            Name = "Google Chrome",
            EngineType = BrowserEngineType.Chrome,
            Version = "131.0.0",
            ExecutablePath = chromeStub,
            IsSystemBrowser = true,
            IsDefault = true,
            IsInstalled = true,
        });
        var configurator = new AutoProfileConfigurator(profiles, proxies, cores, storage, fpGen);

        using var dashboard = new ProfilesDashboardViewModel(
            profiles, groups, tags, proxies, cores, extensions, storage, new StubLauncher(),
            settingsRepository: settings,
            fingerprintGenerator: fpGen,
            autoProfileConfigurator: configurator);

        await dashboard.LoadAsync();
        Assert.True(dashboard.HasNoProfiles);
        Assert.True(dashboard.ShowEmptyLibraryState);
        Assert.False(dashboard.ShowEmptyFilterState);

        // 1-click quick create single profile generates a valid UUID name.
        await dashboard.QuickCreateOneProfileCommand.ExecuteAsync(null);
        Assert.Equal(1, dashboard.TotalCount);
        Assert.False(dashboard.ShowEmptyLibraryState);
        Assert.True(Guid.TryParse(dashboard.FilteredProfiles[0].Name, out _));

        // Non-matching search shows filter empty state (not library empty state).
        dashboard.SearchQuery = "non-existent-xyz";
        Assert.True(dashboard.ShowEmptyFilterState);
        Assert.False(dashboard.ShowEmptyLibraryState);
        dashboard.ClearFilters();
        Assert.False(dashboard.ShowEmptyFilterState);

        // Quick batch dialog validates range and creates 3 profiles.
        Assert.NotNull(dashboard.QuickAutoProfile);
        await dashboard.OpenQuickBatchDialogCommand.ExecuteAsync(null);
        Assert.True(dashboard.QuickAutoProfile!.IsOpen);
        dashboard.QuickAutoProfile.Count = 99;
        await dashboard.QuickAutoProfile.CreateBatchCommand.ExecuteAsync(null);
        Assert.NotEmpty(dashboard.QuickAutoProfile.ValidationError);

        dashboard.QuickAutoProfile.Count = 3;
        dashboard.QuickAutoProfile.NamePrefix = string.Empty;
        await dashboard.QuickAutoProfile.CreateBatchCommand.ExecuteAsync(null);
        Assert.False(dashboard.QuickAutoProfile.IsOpen);
        Assert.Equal(4, dashboard.TotalCount);
        Assert.All(dashboard.FilteredProfiles, row => Assert.True(Guid.TryParse(row.Name, out _)));
        Assert.Equal(4, dashboard.FilteredProfiles.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        // ProfileEditor opens in Basic mode (IsAdvancedExpanded == false), pre-fills a UUID name,
        // and RandomFingerprint generates a UUID when Name is cleared.
        Assert.NotNull(dashboard.Editor);
        await dashboard.Editor!.OpenForCreateAsync();
        Assert.False(dashboard.Editor.IsAdvancedExpanded);
        Assert.True(Guid.TryParse(dashboard.Editor.Name, out _));
        dashboard.Editor.Name = string.Empty;
        dashboard.Editor.RandomFingerprintCommand.Execute(null);
        Assert.True(Guid.TryParse(dashboard.Editor.Name, out _));
        dashboard.Editor.IsAdvancedExpanded = true;
        Assert.True(dashboard.Editor.IsAdvancedExpanded);
        await dashboard.Editor.AutoConfigureAllCommand.ExecuteAsync(null);
        Assert.False(string.IsNullOrWhiteSpace(dashboard.Editor.Name));
        Assert.False(string.IsNullOrWhiteSpace(dashboard.Editor.FingerprintSeed));
        Assert.NotEmpty(dashboard.Editor.AutoConfigMessage);

        // Empty state flags on Proxies & Extensions.
        var proxiesVm = new ProxiesViewModel(proxies, groups, profiles, new StubProxyChecker());
        await proxiesVm.LoadAsync();
        Assert.True(proxiesVm.HasNoProxies);

        var extensionsVm = new ExtensionsViewModel(extensions, profiles);
        await extensionsVm.LoadAsync();
        Assert.True(extensionsVm.HasNoExtensions);

        // MainWindowViewModel Dark/Light theme toggle flips Sun/Moon icon path and persists AppSettings.
        using var mainVm = new MainWindowViewModel(dbPath, "Linux", settings, dashboard);
        // Light is the default when no theme choice has been saved.
        Assert.False(mainVm.IsDarkTheme);
        Assert.Equal(AppIconCatalog.Moon, mainVm.ThemeIconPath);

        await mainVm.ToggleThemeCommand.ExecuteAsync(null);
        Assert.True(mainVm.IsDarkTheme);
        Assert.Equal(AppIconCatalog.Sun, mainVm.ThemeIconPath);
        Assert.Equal("Dark", await settings.GetAsync(MainWindowViewModel.ThemeSettingKey));

        // Verify Vietnamese missing-binary error message on Start when launcher throws FileNotFoundException.
        var rowToStart = dashboard.FilteredProfiles[0];
        await dashboard.StartProfileAsync(rowToStart);
        Assert.Equal(ProfileStatus.Error, rowToStart.Status);
        Assert.Contains("Chưa tìm thấy tệp thực thi cho", dashboard.FeedbackMessage);
        Assert.Contains("Gói tài nguyên", dashboard.FeedbackMessage);

        connFactory.ClearPools();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    private sealed class StubProxyChecker : IProxyCheckerService
    {
        public Task<ProxyCheckResult> CheckAsync(ProxyServer proxy, CancellationToken ct = default) =>
            Task.FromResult(new ProxyCheckResult(false, 0, null, null, null, null, "stub", DateTimeOffset.UtcNow));

        public Task<ProxyCheckResult> CheckAndUpdateAsync(ProxyServer proxy, CancellationToken ct = default) =>
            CheckAsync(proxy, ct);
    }

    private sealed class StubLauncher : IBrowserLauncher
    {
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped { add { } remove { } }
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => [];
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default) =>
            throw new FileNotFoundException("Browser executable not found.");
        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(true);
        public Task StopAllAsync(CancellationToken ct = default) => Task.CompletedTask;
        public IBrowserLaunchSession? GetSession(Guid profileId) => null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
