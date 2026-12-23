using System.Text.RegularExpressions;
using System.Xml.Linq;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.Services;
using ManagerProfile.Desktop.ViewModels;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.Tests;

public sealed partial class Task50UiAlignmentValidationTests
{
    [Fact]
    public void SettingsView_AndAppWiring_HaveNoDefaultWindowTilingSection()
    {
        var desktopDir = FindDesktopDirectory();
        var settingsXaml = File.ReadAllText(Path.Combine(desktopDir, "Views", "SettingsView.axaml"));
        var appCs = File.ReadAllText(Path.Combine(desktopDir, "App.axaml.cs"));
        var mainWindowXaml = File.ReadAllText(Path.Combine(desktopDir, "Views", "MainWindow.axaml"));

        Assert.DoesNotContain("Mặc định xếp cửa sổ", settingsXaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Mặc định sắp xếp cửa sổ", settingsXaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TilingRows", settingsXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("TilingColumns", settingsXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("TilingPadding", settingsXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("TilingGap", settingsXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("CascadeOffset", settingsXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SelectedTilingModeOption", settingsXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("onTilingOptionsChanged", appCs, StringComparison.Ordinal);
        Assert.DoesNotContain("Window Tiling", mainWindowXaml, StringComparison.OrdinalIgnoreCase);

        var tilingProps = typeof(SettingsViewModel).GetProperties()
            .Select(p => p.Name)
            .Where(n => n.Contains("Tiling", StringComparison.OrdinalIgnoreCase) ||
                        n.Contains("Cascade", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Empty(tilingProps);
    }

    [Fact]
    public void InputValidationHelper_SanitizesAndValidatesEdgeCasesWithoutThrowing()
    {
        // Integer sanitization
        Assert.True(InputValidationHelper.IsDigitsOnly("8080"));
        Assert.False(InputValidationHelper.IsDigitsOnly("80a0"));
        Assert.False(InputValidationHelper.IsDigitsOnly("-10"));
        Assert.False(InputValidationHelper.IsDigitsOnly("12.3"));
        Assert.Equal("12345", InputValidationHelper.FilterDigitsOnly("ab12-3.4!5"));
        Assert.Equal(string.Empty, InputValidationHelper.FilterDigitsOnly("abc!@#"));

        // Non-negative decimal sanitization
        Assert.True(InputValidationHelper.IsValidDecimalEdit("0.", 2, 0, "5"));
        Assert.False(InputValidationHelper.IsValidDecimalEdit("0.5", 3, 0, "."));
        Assert.False(InputValidationHelper.IsValidDecimalEdit("0.5", 3, 0, "a"));
        Assert.False(InputValidationHelper.IsValidDecimalEdit("", 0, 0, "-"));
        Assert.Equal("0.51", InputValidationHelper.FilterNonNegativeDecimal("", 0, 0, "0.5.1abc"));

        // Ports
        Assert.NotEmpty(InputValidationHelper.ValidateApiPort(-1));
        Assert.NotEmpty(InputValidationHelper.ValidateApiPort(0));
        Assert.NotEmpty(InputValidationHelper.ValidateApiPort(80));
        Assert.NotEmpty(InputValidationHelper.ValidateApiPort(1023));
        Assert.NotEmpty(InputValidationHelper.ValidateApiPort(65536));
        Assert.Empty(InputValidationHelper.ValidateApiPort(1024));
        Assert.Empty(InputValidationHelper.ValidateApiPort(19995));
        Assert.Empty(InputValidationHelper.ValidateApiPort(65535));

        Assert.NotEmpty(InputValidationHelper.ValidateProxyPort("", out _));
        Assert.NotEmpty(InputValidationHelper.ValidateProxyPort("abc", out _));
        Assert.NotEmpty(InputValidationHelper.ValidateProxyPort("0", out _));
        Assert.NotEmpty(InputValidationHelper.ValidateProxyPort("-5", out _));
        Assert.NotEmpty(InputValidationHelper.ValidateProxyPort("65536", out _));
        Assert.Empty(InputValidationHelper.ValidateProxyPort("8080", out var parsedPort));
        Assert.Equal(8080, parsedPort);

        // Proxy host + port
        Assert.NotEmpty(InputValidationHelper.ValidateProxyHostPort("bad host", "8080", out _));
        Assert.NotEmpty(InputValidationHelper.ValidateProxyHostPort("1.2.3.4/path", "8080", out _));
        Assert.Empty(InputValidationHelper.ValidateProxyHostPort("1.2.3.4", "3128", out _));

        // Page jump clamping
        Assert.False(InputValidationHelper.ValidatePageJump("abc", 5, 2, out var p1, out var e1));
        Assert.Equal(2, p1);
        Assert.NotEmpty(e1);

        Assert.False(InputValidationHelper.ValidatePageJump("0", 5, 2, out var p2, out _));
        Assert.Equal(1, p2);

        Assert.False(InputValidationHelper.ValidatePageJump("999", 5, 2, out var p3, out _));
        Assert.Equal(5, p3);

        Assert.True(InputValidationHelper.ValidatePageJump("3", 5, 2, out var p4, out var e4));
        Assert.Equal(3, p4);
        Assert.Empty(e4);

        // URLs & Cron
        Assert.NotEmpty(InputValidationHelper.ValidateHttpUrl("ftp://invalid.host", "URL"));
        Assert.NotEmpty(InputValidationHelper.ValidateHttpUrl("not-a-url", "URL"));
        Assert.Empty(InputValidationHelper.ValidateHttpUrl("https://node.example.com:19995", "URL"));
        Assert.NotEmpty(InputValidationHelper.ValidateCronExpression("invalid cron"));
        Assert.Empty(InputValidationHelper.ValidateCronExpression("*/15 * * * *"));
    }

    [Fact]
    public async Task ViewModels_ExposeInlineErrors_DisableSave_AndHandleInvalidInputsGracefully()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileT50Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var factory = new SqliteConnectionFactory(new SqliteOptions(Path.Combine(tempDir, "t50.db")));
        try
        {
            await new DatabaseMigrator(factory).InitializeAsync();
            var profiles = new SqliteProfileRepository(factory);
            var groups = new SqliteGroupRepository(factory);
            var tags = new SqliteTagRepository(factory);
            var proxies = new SqliteProxyRepository(factory);
            var cores = new SqliteBrowserCoreRepository(factory);
            var extensions = new SqliteExtensionRepository(factory);
            var settings = new SqliteAppSettingsRepository(factory);
            var jobs = new SqliteScheduledJobRepository(factory);
            var nodes = new SqliteAppSettingsRemoteNodeRepository(settings);
            var storage = new ProfileStorageService(new ProfileStorageOptions(Path.Combine(tempDir, "profiles")), profiles, extensions);

            // ProfileEditorViewModel inline validation
            var editor = new ProfileEditorViewModel(
                profiles, groups, tags, proxies, cores, extensions, settings, storage, new FingerprintGenerator());
            await editor.OpenForCreateAsync();
            Assert.True(editor.CanSave);

            editor.Name = "   ";
            Assert.True(editor.HasNameError);
            Assert.False(editor.CanSave);

            editor.Name = new string('a', 105);
            Assert.True(editor.HasNameError);
            Assert.False(editor.CanSave);

            editor.Name = "Valid Profile";
            editor.StartupUrlsText = "ftp://not-http.example";
            Assert.True(editor.HasStartupUrlsError);
            Assert.False(editor.CanSave);

            editor.StartupUrlsText = "https://ok.example";
            editor.ProxyMode = ProxyInputMode.QuickManual;
            editor.QuickProxyHost = "bad host";
            editor.QuickProxyPortText = "abc";
            Assert.True(editor.HasQuickProxyHostError);
            Assert.True(editor.HasQuickProxyPortError);
            Assert.False(editor.CanSave);
            await editor.SaveCommand.ExecuteAsync(null);
            Assert.NotEmpty(editor.ValidationError);

            editor.QuickProxyHost = "127.0.0.1";
            editor.QuickProxyPortText = "8080";
            editor.MaxMemoryMb = -10;
            Assert.True(editor.HasMaxMemoryMbError);
            Assert.False(editor.CanSave);

            editor.MaxMemoryMb = 512;
            Assert.True(editor.CanSave);

            // QuickAutoProfileViewModel
            var quickVm = new QuickAutoProfileViewModel(new NoOpAutoProfileConfigurator(), groups);
            quickVm.Count = 0;
            Assert.True(quickVm.HasCountError);
            Assert.False(quickVm.CanCreate);
            await quickVm.CreateBatchCommand.ExecuteAsync(null);
            Assert.NotEmpty(quickVm.ValidationError);

            quickVm.Count = 99;
            Assert.True(quickVm.HasCountError);
            Assert.False(quickVm.CanCreate);

            quickVm.Count = 5;
            Assert.True(quickVm.CanCreate);

            // WindowSyncViewModel
            using var syncVm = new WindowSyncViewModel(new NoOpWindowSynchronizer(), new NoOpLauncher(), () => []);
            syncVm.JitterMinMs = 200;
            syncVm.JitterMaxMs = 100;
            Assert.True(syncVm.HasJitterError);
            Assert.False(syncVm.CanStartOrStop);

            syncVm.JitterMinMs = -5;
            Assert.True(syncVm.HasJitterError);
            Assert.False(syncVm.CanStartOrStop);

            syncVm.JitterMinMs = 10;
            syncVm.JitterMaxMs = 100;
            Assert.True(syncVm.CanStartOrStop);

            // AutomationViewModel
            using var autoVm = new AutomationViewModel(jobs, groups, new NoOpSchedulerService(), nodes, new NoOpRemoteNodeClient());
            autoVm.JobName = "";
            autoVm.JobCronExpression = "bad cron";
            autoVm.JobExecutablePath = "";
            Assert.True(autoVm.HasJobNameError);
            Assert.True(autoVm.HasJobCronError);
            Assert.True(autoVm.HasJobExecutableError);
            Assert.False(autoVm.CanSaveJob);

            autoVm.JobName = "Daily";
            autoVm.JobCronExpression = "0 9 * * *";
            autoVm.JobExecutablePath = "python3";
            Assert.True(autoVm.CanSaveJob);

            autoVm.NodeName = "";
            autoVm.NodeBaseUrl = "ftp://vps";
            Assert.True(autoVm.HasNodeNameError);
            Assert.True(autoVm.HasNodeBaseUrlError);
            Assert.False(autoVm.CanSaveNode);

            autoVm.NodeName = "VPS-01";
            autoVm.NodeBaseUrl = "http://203.0.113.10:19995";
            Assert.True(autoVm.CanSaveNode);

            // Dashboard GoToPage safe handling
            using var dashboard = new ProfilesDashboardViewModel(
                profiles, groups, tags, proxies, cores, extensions, storage, new NoOpLauncher());
            dashboard.GoToPageText = "abc";
            dashboard.GoToPageCommand.Execute(null);
            Assert.Equal(1, dashboard.CurrentPage);
            Assert.Equal("1", dashboard.GoToPageText);
            Assert.NotEmpty(dashboard.FeedbackMessage);
        }
        finally
        {
            factory.ClearPools();
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AppAxaml_AndAllViews_EnforceAlignment_HorizontalNumericUpDown_AndZeroHardcodedColors()
    {
        var desktopDir = FindDesktopDirectory();
        var appPath = Path.Combine(desktopDir, "App.axaml");
        var appXml = File.ReadAllText(appPath);

        // Input & Button global alignment
        Assert.Contains("Property=\"VerticalContentAlignment\" Value=\"Center\"", appXml, StringComparison.Ordinal);
        Assert.Contains("Property=\"HorizontalContentAlignment\" Value=\"Center\"", appXml, StringComparison.Ordinal);
        Assert.Contains("Property=\"MinHeight\" Value=\"36\"", appXml, StringComparison.Ordinal);
        Assert.Contains("Property=\"Padding\" Value=\"12,0\"", appXml, StringComparison.Ordinal);
        Assert.Contains("Selector=\"TextBox[AcceptsReturn=True]\"", appXml, StringComparison.Ordinal);
        Assert.Contains("Property=\"VerticalContentAlignment\" Value=\"Top\"", appXml, StringComparison.Ordinal);
        Assert.Contains("Property=\"Padding\" Value=\"12,8\"", appXml, StringComparison.Ordinal);
        Assert.Contains("Selector=\"ComboBox\"", appXml, StringComparison.Ordinal);
        Assert.Contains("Selector=\"AutoCompleteBox\"", appXml, StringComparison.Ordinal);

        // Horizontal NumericUpDown template with side-by-side − / + buttons
        var appDoc = XDocument.Parse(appXml);
        var buttons = appDoc.Descendants()
            .Where(e => e.Name.LocalName == "RepeatButton")
            .ToDictionary(e => e.Attribute("Name")?.Value ?? string.Empty);
        Assert.True(buttons.ContainsKey("PART_DecreaseButton"));
        Assert.True(buttons.ContainsKey("PART_IncreaseButton"));
        Assert.Equal("1", buttons["PART_DecreaseButton"].Attribute("Grid.Column")?.Value);
        Assert.Equal("2", buttons["PART_IncreaseButton"].Attribute("Grid.Column")?.Value);

        // Every NumericUpDown across Views must have Minimum, Maximum, ClipValueToMinMax="True", AllowSpin="True"
        // And zero hardcoded hex colors on Foreground/Background/BorderBrush (only BoxShadow allowed)
        var viewsDir = Path.Combine(desktopDir, "Views");
        var filesToScan = Directory.EnumerateFiles(viewsDir, "*.axaml").Append(appPath).ToList();
        var colorAttrRegex = HardcodedColorAttributeRegex();

        foreach (var file in filesToScan)
        {
            var content = File.ReadAllText(file);
            var doc = XDocument.Parse(content);

            foreach (var nud in doc.Descendants().Where(e => e.Name.LocalName == "NumericUpDown"))
            {
                var fileName = Path.GetFileName(file);
                Assert.True(nud.Attribute("Minimum") is not null, $"{fileName}: NumericUpDown missing Minimum");
                Assert.True(nud.Attribute("Maximum") is not null, $"{fileName}: NumericUpDown missing Maximum");
                Assert.True(nud.Attribute("ClipValueToMinMax")?.Value == "True", $"{fileName}: NumericUpDown missing ClipValueToMinMax=\"True\"");
                Assert.True(nud.Attribute("AllowSpin")?.Value == "True", $"{fileName}: NumericUpDown missing AllowSpin=\"True\"");
            }

            var match = colorAttrRegex.Match(content);
            Assert.False(match.Success, $"Hardcoded color found in {Path.GetFileName(file)}: {match.Value}");
        }
    }

    private static string FindDesktopDirectory()
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(Task50UiAlignmentValidationTests).Assembly.Location)!);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "ManagerProfile.Desktop");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/ManagerProfile.Desktop.");
    }

    [GeneratedRegex(@"(?:Background|Foreground|BorderBrush|Fill|Stroke)\s*=\s*""#[0-9A-Fa-f]{3,8}""")]
    private static partial Regex HardcodedColorAttributeRegex();

    private sealed class NoOpAutoProfileConfigurator : IAutoProfileConfigurator
    {
        public Task<Profile> BuildDraftAsync(AutoProfileRequest? request = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AutoProfileCreationResult> CreateQuickProfilesAsync(AutoProfileRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class NoOpWindowSynchronizer : IWindowSynchronizer
    {
        public bool IsActive => false;
        public bool IsPlatformSupported => false;
        public string? PlatformNote => "Test";
        public Guid? MasterProfileId => null;
        public int SlaveCount => 0;
        public event EventHandler<WindowSyncStatusChangedEventArgs>? StatusChanged { add { } remove { } }
        public Task<WindowSyncResult> StartAsync(WindowSyncSessionConfig config, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WindowSyncResult(false, "noop"));
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoOpLauncher : IBrowserLauncher
    {
        public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped { add { } remove { } }
        public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => [];
        public IBrowserLaunchSession? GetSession(Guid profileId) => null;
        public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId) => null;
        public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots() => [];
        public Task<IBrowserLaunchSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<bool> StopAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(false);
        public Task StopAllAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoOpSchedulerService : IAutomationSchedulerService
    {
        public bool IsRunning => false;
        public event EventHandler<JobCompletedEventArgs>? JobCompleted { add { } remove { } }
        public void Start() { }
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task TickAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<JobExecutionLog> RunJobNowAsync(Guid jobId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoOpRemoteNodeClient : IRemoteNodeClient
    {
        public Task<RemoteNodeHealthResult> CheckHealthAsync(RemoteNode node, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteNodeHealthResult(true, "ok"));
        public Task<(bool Success, string Message, IReadOnlyList<RemoteProfileSummary> Profiles, int StatusCode)> ListProfilesAsync(RemoteNode node, CancellationToken cancellationToken = default) =>
            Task.FromResult((true, "ok", (IReadOnlyList<RemoteProfileSummary>)[], 200));
        public Task<RemoteActionResult> StartProfileAsync(RemoteNode node, Guid profileId, bool headless = true, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteActionResult(true, "ok"));
        public Task<RemoteActionResult> StopProfileAsync(RemoteNode node, Guid profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteActionResult(true, "ok"));
    }
}
