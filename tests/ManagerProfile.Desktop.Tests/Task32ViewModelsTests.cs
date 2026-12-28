using System.Collections.Concurrent;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Proxies;
using ManagerProfile.Desktop.Services;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed class Task32ViewModelsTests
{
    [Fact]
    public async Task ProfileEditor_EngineVisibility_ShowsCppOnlyForPortable_AndBraveFlagOnlyForBrave()
    {
        await using var ctx = await Task32TestContext.CreateAsync();
        await ctx.Editor.OpenForCreateAsync();

        // Default Chrome: hides both C++ antidetect and Brave shields option.
        Assert.Equal(BrowserEngineType.Chrome, ctx.Editor.SelectedEngine);
        Assert.False(ctx.Editor.IsPortableCoreSelected);
        Assert.False(ctx.Editor.IsBraveSelected);

        // Brave: shows Brave option, hides C++ antidetect.
        ctx.Editor.SelectedEngineOption = ctx.Editor.EngineOptions.Single(o => o.Value == BrowserEngineType.Brave);
        Assert.True(ctx.Editor.IsBraveSelected);
        Assert.False(ctx.Editor.IsPortableCoreSelected);

        // PortableChromium: shows C++ antidetect, hides Brave option.
        ctx.Editor.SelectedEngineOption = ctx.Editor.EngineOptions.Single(o => o.Value == BrowserEngineType.PortableChromium);
        Assert.True(ctx.Editor.IsPortableCoreSelected);
        Assert.False(ctx.Editor.IsBraveSelected);

        // Edge & CocCoc: hide both.
        ctx.Editor.SelectedEngineOption = ctx.Editor.EngineOptions.Single(o => o.Value == BrowserEngineType.Edge);
        Assert.False(ctx.Editor.IsPortableCoreSelected);
        Assert.False(ctx.Editor.IsBraveSelected);

        ctx.Editor.SelectedEngineOption = ctx.Editor.EngineOptions.Single(o => o.Value == BrowserEngineType.CocCoc);
        Assert.False(ctx.Editor.IsPortableCoreSelected);
        Assert.False(ctx.Editor.IsBraveSelected);
    }

    [Fact]
    public async Task ProfileEditor_RandomFingerprint_Create_Edit_AndClone_WorkEndToEnd()
    {
        await using var ctx = await Task32TestContext.CreateAsync();
        var group = await ctx.Groups.CreateAsync(new ProfileGroup { Name = "E-Commerce" });
        var tag = await ctx.Tags.CreateAsync(new Tag { Name = "vip" });
        var proxy = await ctx.Proxies.CreateAsync(new ProxyServer { ProxyType = ProxyType.Socks5, Host = "10.0.0.1", Port = 1080, CountryCode = "US" });
        var ext = await ctx.Extensions.CreateAsync(new BrowserExtension { Name = "uBlock", Path = ctx.CreateTempDir("ext-ublock") });
        var core = await ctx.Cores.CreateAsync(new BrowserCore { Name = "FP Chromium", EngineType = BrowserEngineType.PortableChromium, Version = "131.0", ExecutablePath = "/cores/fp/chrome", IsDefault = true });

        // 1. Create Portable Chromium profile.
        await ctx.Editor.OpenForCreateAsync();
        ctx.Editor.Name = "Stealth Shop";
        ctx.Editor.SelectedEngineOption = ctx.Editor.EngineOptions.Single(o => o.Value == BrowserEngineType.PortableChromium);
        ctx.Editor.SelectedPortableCoreOption = ctx.Editor.PortableCoreOptions.Single(o => o.Value == core.Id);
        ctx.Editor.SelectedGroupOption = ctx.Editor.GroupOptions.Single(o => o.Value == group.Id);
        ctx.Editor.SelectedProxyOption = ctx.Editor.ProxyOptions.Single(o => o.Value == proxy.Id);
        ctx.Editor.TagOptions.Single(t => t.Value == tag.Id).IsSelected = true;
        ctx.Editor.ExtensionOptions.Single(e => e.Value == ext.Id).IsSelected = true;

        var oldSeed = ctx.Editor.FingerprintSeed;
        ctx.Editor.RandomFingerprintCommand.Execute(null);
        Assert.NotEqual(oldSeed, ctx.Editor.FingerprintSeed);

        await ctx.Editor.SaveCommand.ExecuteAsync(null);
        Assert.False(ctx.Editor.IsOpen);
        Assert.Equal(string.Empty, ctx.Editor.ValidationError);

        var created = (await ctx.Profiles.GetAllAsync()).Single();
        Assert.Equal("Stealth Shop", created.Name);
        Assert.Equal(BrowserEngineType.PortableChromium, created.BrowserEngine);
        Assert.Equal(core.Id, created.BrowserCoreId);
        Assert.Equal(proxy.Id, created.ProxyId);
        Assert.True(Directory.Exists(created.UserDataDir));
        Assert.Contains(tag.Id, await ctx.Profiles.GetTagIdsAsync(created.Id));
        Assert.Contains(ext.Id.ToString(), created.ExtensionIdsJson);

        // 2. Edit profile and switch to Brave (saves Brave shields flag in AppSettings).
        await ctx.Editor.OpenForEditAsync(created.Id);
        Assert.True(ctx.Editor.CanManageCookiesNow);
        ctx.Editor.Name = "Stealth Brave";
        ctx.Editor.SelectedEngineOption = ctx.Editor.EngineOptions.Single(o => o.Value == BrowserEngineType.Brave);
        ctx.Editor.DisableBraveShieldsAndRewards = false;
        await ctx.Editor.SaveCommand.ExecuteAsync(null);

        var edited = await ctx.Profiles.GetByIdAsync(created.Id);
        Assert.NotNull(edited);
        Assert.Equal("Stealth Brave", edited.Name);
        Assert.Equal(BrowserEngineType.Brave, edited.BrowserEngine);
        Assert.Equal("false", await ctx.Settings.GetAsync(ProfileEditorViewModel.GetBraveShieldsSettingKey(created.Id)));

        // 3. Clone profile skips cache/lock junk files via ProfileStorageService.
        var cacheDir = Path.Combine(edited.UserDataDir, "Cache");
        Directory.CreateDirectory(cacheDir);
        await File.WriteAllTextAsync(Path.Combine(cacheDir, "trash.bin"), "junk");
        await File.WriteAllTextAsync(Path.Combine(edited.UserDataDir, "SingletonLock"), "lock");
        await File.WriteAllTextAsync(Path.Combine(edited.UserDataDir, "Default", "Preferences"), "{}");

        await ctx.Editor.OpenForCloneAsync(created.Id);
        Assert.Equal("Stealth Brave (Bản sao)", ctx.Editor.Name);
        await ctx.Editor.SaveCommand.ExecuteAsync(null);

        var allProfiles = await ctx.Profiles.GetAllAsync();
        Assert.Equal(2, allProfiles.Count);
        var cloned = allProfiles.Single(p => p.Id != created.Id);
        Assert.True(File.Exists(Path.Combine(cloned.UserDataDir, "Default", "Preferences")));
        Assert.False(Directory.Exists(Path.Combine(cloned.UserDataDir, "Cache")));
        Assert.False(File.Exists(Path.Combine(cloned.UserDataDir, "SingletonLock")));
    }

    [Fact]
    public async Task ProfileEditor_ValidatesName_DeviceMemory_Noise_AndFingerprintConsistency()
    {
        await using var ctx = await Task32TestContext.CreateAsync();
        await ctx.Editor.OpenForCreateAsync();

        // Empty name.
        ctx.Editor.Name = "   ";
        await ctx.Editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("không được để trống", ctx.Editor.ValidationError, StringComparison.OrdinalIgnoreCase);

        // Portable Core invalid DeviceMemory.
        ctx.Editor.Name = "Valid Name";
        ctx.Editor.SelectedEngineOption = ctx.Editor.EngineOptions.Single(o => o.Value == BrowserEngineType.PortableChromium);
        ctx.Editor.DeviceMemoryGb = 3;
        await ctx.Editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("2, 4, 8 hoặc 16", ctx.Editor.ValidationError);

        // Invalid Canvas noise.
        ctx.Editor.DeviceMemoryGb = 8;
        ctx.Editor.CanvasNoiseText = "1.5";
        await ctx.Editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("Canvas", ctx.Editor.ValidationError);

        // Contradictory Windows UA + Apple Silicon GPU.
        ctx.Editor.CanvasNoiseText = "0.42";
        ctx.Editor.SelectedOsOption = ctx.Editor.OsOptions.Single(o => o.Value == FingerprintOs.Windows);
        ctx.Editor.RandomFingerprintCommand.Execute(null);
        ctx.Editor.WebGlVendor = "Apple Inc.";
        ctx.Editor.WebGlRenderer = "Apple M3 Pro";
        await ctx.Editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("không nhất quán", ctx.Editor.ValidationError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProxyBulkParser_ParsesValidFormats_AndReportsInvalidLines()
    {
        const string input = """
            # comment line

            http://1.2.3.4:8080:user1:pass:with:colon
            https://alice:p%40ss@5.6.7.8:8443
            socks5://9.10.11.12:1080
            socks5://[::1]:1081:ipv6u:ipv6p
            ftp://1.2.3.4:21
            http://no-port
            http://1.2.3.4:99999
            missing-scheme:8080
            """;

        var result = ProxyBulkParser.Parse(input);
        // "missing-scheme:8080" is accepted as schemeless host:port (HTTP default).
        Assert.Equal(5, result.ValidProxies.Count);
        Assert.Equal(3, result.Errors.Count);

        Assert.Equal(ProxyType.Http, result.ValidProxies[0].ProxyType);
        Assert.Equal("1.2.3.4", result.ValidProxies[0].Host);
        Assert.Equal(8080, result.ValidProxies[0].Port);
        Assert.Equal("user1", result.ValidProxies[0].Username);
        Assert.Equal("pass:with:colon", result.ValidProxies[0].Password);

        Assert.Equal(ProxyType.Https, result.ValidProxies[1].ProxyType);
        Assert.Equal("alice", result.ValidProxies[1].Username);
        Assert.Equal("p@ss", result.ValidProxies[1].Password);

        Assert.Equal(ProxyType.Socks5, result.ValidProxies[2].ProxyType);
        Assert.Null(result.ValidProxies[2].Username);

        Assert.Equal("::1", result.ValidProxies[3].Host);
        Assert.Equal(1081, result.ValidProxies[3].Port);
        Assert.Equal("ipv6u", result.ValidProxies[3].Username);

        Assert.Equal(ProxyType.Http, result.ValidProxies[4].ProxyType);
        Assert.Equal("missing-scheme", result.ValidProxies[4].Host);
        Assert.Equal(8080, result.ValidProxies[4].Port);
    }

    [Fact]
    public async Task ProxiesViewModel_BulkImport_CheckLiveConcurrency_AndQuickAssignToGroup()
    {
        await using var ctx = await Task32TestContext.CreateAsync();
        var group = await ctx.Groups.CreateAsync(new ProfileGroup { Name = "Assign Group" });
        await ctx.Profiles.CreateAsync(new Profile { Name = "P1", GroupId = group.Id, UserDataDir = "/tmp/p1" });
        await ctx.Profiles.CreateAsync(new Profile { Name = "P2", GroupId = group.Id, UserDataDir = "/tmp/p2" });
        await ctx.Profiles.CreateAsync(new Profile { Name = "P3", GroupId = group.Id, UserDataDir = "/tmp/p3" });

        var checker = new FakeProxyCheckerService(delayMs: 35);
        var vm = new ProxiesViewModel(ctx.Proxies, ctx.Groups, ctx.Profiles, checker, maxConcurrency: 2);

        vm.BulkImportText = """
            http://10.0.0.1:8080:u1:p1
            socks5://u2:p2@10.0.0.2:1080
            https://10.0.0.3:8443
            bad-line
            """;

        await vm.ImportBulkCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.TotalCount);
        Assert.Contains("Đã nhập 3 Proxy", vm.FeedbackMessage);
        Assert.Contains("1 dòng không hợp lệ", vm.FeedbackMessage);
        Assert.NotEmpty(vm.ImportErrorDetails);

        // Live check bounded to maxConcurrency = 2.
        await vm.CheckAllCommand.ExecuteAsync(null);
        Assert.True(checker.PeakConcurrency <= 2, $"Expected concurrency <= 2, got {checker.PeakConcurrency}.");
        Assert.Equal(2, vm.OnlineCount);
        Assert.Equal(1, vm.OfflineCount);
        Assert.Equal(100, vm.CheckProgressPercent);

        // Round-Robin assign 2 selected proxies to 3 profiles in group.
        vm.Proxies[0].IsSelected = true;
        vm.Proxies[1].IsSelected = true;
        vm.SelectedTargetGroup = vm.TargetGroups.Single(g => g.Value == group.Id);
        vm.SelectedAssignMode = vm.AssignModes.Single(m => m.Value == ProxyAssignMode.RoundRobin);

        await vm.AssignSelectedToGroupCommand.ExecuteAsync(null);
        var assignedUsage = vm.Proxies.Select(p => p.UsageCount).OrderByDescending(c => c).ToArray();
        Assert.Equal([2, 1, 0], assignedUsage);
    }

    [Fact]
    public async Task ExtensionsViewModel_AddReadsManifestJson_ToggleEnabled_AndDelete()
    {
        await using var ctx = await Task32TestContext.CreateAsync();
        var extDir = ctx.CreateTempDir("my-ext");
        await File.WriteAllTextAsync(
            Path.Combine(extDir, "manifest.json"),
            """{"manifest_version":3,"name":"Demo Helper","version":"2.4.1","description":"Test extension"}""");

        var vm = new ExtensionsViewModel(ctx.Extensions, ctx.Profiles);
        vm.ExtensionPathInput = extDir;
        vm.EnabledByDefaultInput = true;
        await vm.AddExtensionCommand.ExecuteAsync(null);

        Assert.Single(vm.Extensions);
        var row = vm.Extensions[0];
        Assert.Equal("Demo Helper", row.Name);
        Assert.Equal("2.4.1", row.VersionDisplay);
        Assert.True(row.IsEnabledByDefault);

        // Toggle disabled persists to SQLite.
        await row.ToggleDefaultCommand.ExecuteAsync(null);
        Assert.False(row.IsEnabledByDefault);
        var persisted = await ctx.Extensions.GetByIdAsync(row.Id);
        Assert.False(persisted!.IsEnabledByDefault);

        // Delete removes DB record only; folder remains on disk.
        await row.DeleteCommand.ExecuteAsync(null);
        Assert.Empty(vm.Extensions);
        Assert.True(Directory.Exists(extDir));
    }

    [Fact]
    public async Task MainWindowViewModel_RoutesToRealTask32Views()
    {
        await using var ctx = await Task32TestContext.CreateAsync();
        var dashboard = new ProfilesDashboardViewModel(
            ctx.Profiles, ctx.Groups, ctx.Tags, ctx.Proxies, ctx.Cores, ctx.Extensions, ctx.Storage, new NoopBrowserLauncher(),
            settingsRepository: ctx.Settings, fingerprintGenerator: ctx.FingerprintGenerator);
        var proxies = new ProxiesViewModel(ctx.Proxies, ctx.Groups, ctx.Profiles, new FakeProxyCheckerService());
        var extensions = new ExtensionsViewModel(ctx.Extensions, ctx.Profiles);
        using var mainVm = new MainWindowViewModel("/tmp/db", "Linux", ctx.Settings, dashboard, proxies, extensions);
        mainVm.NavigateProxiesCommand.Execute(null);
        Assert.Same(proxies, mainVm.CurrentPage);

        mainVm.NavigateExtensionsCommand.Execute(null);
        Assert.Same(extensions, mainVm.CurrentPage);

        mainVm.NavigateSettingsCommand.Execute(null);
        Assert.Same(mainVm.SettingsPlaceholder, mainVm.CurrentPage);
    }

    private sealed class Task32TestContext : IAsyncDisposable
    {
        private readonly string _tempDir;
        public SqliteConnectionFactory ConnectionFactory { get; }
        public SqliteProfileRepository Profiles { get; }
        public SqliteGroupRepository Groups { get; }
        public SqliteTagRepository Tags { get; }
        public SqliteProxyRepository Proxies { get; }
        public SqliteBrowserCoreRepository Cores { get; }
        public SqliteExtensionRepository Extensions { get; }
        public SqliteAppSettingsRepository Settings { get; }
        public ProfileStorageService Storage { get; }
        public FingerprintGenerator FingerprintGenerator { get; }
        public ProfileEditorViewModel Editor { get; }

        private Task32TestContext(string tempDir)
        {
            _tempDir = tempDir;
            ConnectionFactory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "t32.db")));
            Profiles = new SqliteProfileRepository(ConnectionFactory);
            Groups = new SqliteGroupRepository(ConnectionFactory);
            Tags = new SqliteTagRepository(ConnectionFactory);
            Proxies = new SqliteProxyRepository(ConnectionFactory);
            Cores = new SqliteBrowserCoreRepository(ConnectionFactory);
            Extensions = new SqliteExtensionRepository(ConnectionFactory);
            Settings = new SqliteAppSettingsRepository(ConnectionFactory);
            Storage = new ProfileStorageService(new ProfileStorageOptions(Path.Combine(tempDir, "profiles")), Profiles, Extensions);
            FingerprintGenerator = new FingerprintGenerator();
            Editor = new ProfileEditorViewModel(
                Profiles, Groups, Tags, Proxies, Cores, Extensions, Settings, Storage, FingerprintGenerator);
        }

        public static async Task<Task32TestContext> CreateAsync()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileTask32Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var ctx = new Task32TestContext(tempDir);
            await new DatabaseMigrator(ctx.ConnectionFactory).InitializeAsync();
            return ctx;
        }

        public string CreateTempDir(string name)
        {
            var dir = Path.Combine(_tempDir, name);
            Directory.CreateDirectory(dir);
            return dir;
        }

        public ValueTask DisposeAsync()
        {
            ConnectionFactory.ClearPools();
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch
            {
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeProxyCheckerService(int delayMs = 0) : IProxyCheckerService
    {
        private int _current;
        private int _peak;
        public int PeakConcurrency => _peak;

        public async Task<ProxyCheckResult> CheckAsync(ProxyServer proxy, CancellationToken cancellationToken = default)
        {
            var active = Interlocked.Increment(ref _current);
            int prevPeak;
            while (active > (prevPeak = Volatile.Read(ref _peak)))
            {
                Interlocked.CompareExchange(ref _peak, active, prevPeak);
            }

            try
            {
                if (delayMs > 0)
                {
                    await Task.Delay(delayMs, cancellationToken);
                }

                var online = proxy.Host != "10.0.0.3";
                return new ProxyCheckResult(online, online ? 42 : null, online ? proxy.Host : null, online ? "US" : null, online ? "America/New_York" : null, online ? "en-US" : null, online ? null : "Dead", DateTimeOffset.UtcNow);
            }
            finally
            {
                Interlocked.Decrement(ref _current);
            }
        }

        public async Task<ProxyCheckResult> CheckAndUpdateAsync(ProxyServer proxy, CancellationToken cancellationToken = default)
        {
            var result = await CheckAsync(proxy, cancellationToken);
            proxy.Status = result.IsOnline ? ProxyStatus.Online : ProxyStatus.Offline;
            proxy.LatencyMs = result.LatencyMs;
            proxy.CountryCode = result.CountryCode;
            proxy.Timezone = result.Timezone;
            proxy.LastIp = result.ExitIp;
            proxy.LastCheckedAt = result.CheckedAt;
            return result;
        }
    }

    private sealed class NoopBrowserLauncher : IBrowserLauncher
    {
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped
        {
            add { }
            remove { }
        }
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => [];
        public IBrowserLaunchSession? GetSession(Guid profileId) => null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(false);
        public Task StopAllAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
