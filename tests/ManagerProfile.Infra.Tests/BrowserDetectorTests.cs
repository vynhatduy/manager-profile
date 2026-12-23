using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Infrastructure.Browsers;
using ManagerProfile.Platform.Browsers;

namespace ManagerProfile.Infra.Tests;

public sealed class BrowserDetectorTests : IAsyncLifetime
{
    private readonly SqliteTestDatabase _db = new();

    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task DetectAllAsync_Linux_FindsChromeEdgeBrave_AndHandlesMissingCocCocGracefully()
    {
        var probe = new FakeFileSystemProbe(
            files:
            [
                "/usr/bin/google-chrome",
                "/opt/microsoft/msedge/msedge",
                "/usr/local/bin/brave-browser",
            ],
            pathDirs: ["/usr/local/bin"]);

        var versions = new FakeVersionReader(new Dictionary<string, string?>
        {
            ["/usr/bin/google-chrome"] = "159.0.8154.107",
            ["/opt/microsoft/msedge/msedge"] = "131.0.2903.51",
            ["/usr/local/bin/brave-browser"] = "130.1.72.10",
        });

        var detector = new BrowserDetector(_db.Settings, _db.BrowserCores, probe, versions, PlatformKind.Linux);
        var results = await detector.DetectAllAsync();

        Assert.Equal(4, results.Count);

        var chrome = results.Single(r => r.EngineType == BrowserEngineType.Chrome);
        Assert.True(chrome.IsFound);
        Assert.Equal("/usr/bin/google-chrome", chrome.ExecutablePath);
        Assert.Equal("159.0.8154.107", chrome.Version);

        var edge = results.Single(r => r.EngineType == BrowserEngineType.Edge);
        Assert.True(edge.IsFound);
        Assert.Equal("/opt/microsoft/msedge/msedge", edge.ExecutablePath);

        var brave = results.Single(r => r.EngineType == BrowserEngineType.Brave);
        Assert.True(brave.IsFound);
        Assert.Equal("/usr/local/bin/brave-browser", brave.ExecutablePath);

        var cocCoc = results.Single(r => r.EngineType == BrowserEngineType.CocCoc);
        Assert.False(cocCoc.IsFound);
        Assert.Null(cocCoc.ExecutablePath);
        Assert.False(cocCoc.IsCustomPath);
    }

    [Theory]
    [InlineData("/usr/bin/coccoc-browser-stable")]
    [InlineData("/usr/bin/coccoc-browser")]
    [InlineData("/opt/coccoc/browser/coccoc-browser")]
    public async Task DetectAsync_Linux_FindsCocCocStandardPaths(string cocCocPath)
    {
        var probe = new FakeFileSystemProbe(files: [cocCocPath]);
        var versions = new FakeVersionReader(new Dictionary<string, string?>
        {
            [cocCocPath] = "156.0.8078.102",
        });

        var detector = new BrowserDetector(_db.Settings, _db.BrowserCores, probe, versions, PlatformKind.Linux);
        var result = await detector.DetectAsync(BrowserEngineType.CocCoc);

        Assert.True(result.IsFound);
        Assert.Equal(cocCocPath, result.ExecutablePath);
        Assert.Equal("156.0.8078.102", result.Version);
    }

    [Fact]
    public async Task DetectAllAsync_Windows_FindsAllFourBrowsers()
    {
        var probe = new FakeFileSystemProbe(
            files:
            [
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Users\dev\AppData\Local\BraveSoftware\Brave-Browser\Application\brave.exe",
                @"C:\Users\dev\AppData\Local\CocCoc\Browser\Application\browser.exe",
            ],
            env: new Dictionary<string, string?>
            {
                ["ProgramFiles"] = @"C:\Program Files",
                ["ProgramFiles(x86)"] = @"C:\Program Files (x86)",
                ["LOCALAPPDATA"] = @"C:\Users\dev\AppData\Local",
            });

        var versions = new FakeVersionReader(new Dictionary<string, string?>
        {
            [@"C:\Program Files\Google\Chrome\Application\chrome.exe"] = "131.0.6778.86",
            [@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"] = "131.0.2903.51",
            [@"C:\Users\dev\AppData\Local\BraveSoftware\Brave-Browser\Application\brave.exe"] = "130.1.72.10",
            [@"C:\Users\dev\AppData\Local\CocCoc\Browser\Application\browser.exe"] = "125.0.6422.142",
        });

        var detector = new BrowserDetector(_db.Settings, _db.BrowserCores, probe, versions, PlatformKind.Windows);
        var results = await detector.DetectAllAsync();

        Assert.All(results, r => Assert.True(r.IsFound));
        Assert.Equal("125.0.6422.142", results.Single(r => r.EngineType == BrowserEngineType.CocCoc).Version);
    }

    [Fact]
    public async Task DetectAllAsync_MacOS_FindsAppBundlesInSystemAndHomeApplications()
    {
        var probe = new FakeFileSystemProbe(
            files:
            [
                "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                "/Users/alice/Applications/Brave Browser.app/Contents/MacOS/Brave Browser",
            ],
            homeDir: "/Users/alice");

        var versions = new FakeVersionReader(new Dictionary<string, string?>
        {
            ["/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"] = "132.0.1",
            ["/Users/alice/Applications/Brave Browser.app/Contents/MacOS/Brave Browser"] = "130.0.2",
        });

        var detector = new BrowserDetector(_db.Settings, _db.BrowserCores, probe, versions, PlatformKind.MacOS);
        var results = await detector.DetectAllAsync();

        Assert.True(results.Single(r => r.EngineType == BrowserEngineType.Chrome).IsFound);
        Assert.True(results.Single(r => r.EngineType == BrowserEngineType.Brave).IsFound);
        Assert.False(results.Single(r => r.EngineType == BrowserEngineType.Edge).IsFound);
        Assert.False(results.Single(r => r.EngineType == BrowserEngineType.CocCoc).IsFound);
    }

    [Fact]
    public async Task ManualPathOverride_PersistsOverridesAutoDetect_AndHandlesDeletionAndClear()
    {
        var probe = new FakeFileSystemProbe(files: ["/usr/bin/google-chrome", "/custom/chrome"]);
        var versions = new FakeVersionReader(new Dictionary<string, string?>
        {
            ["/usr/bin/google-chrome"] = "130.0.0.1",
            ["/custom/chrome"] = "199.0.0.9",
        });

        var detector = new BrowserDetector(_db.Settings, _db.BrowserCores, probe, versions, PlatformKind.Linux);

        await Assert.ThrowsAsync<FileNotFoundException>(() => detector.SetManualPathAsync(BrowserEngineType.Chrome, "/does/not/exist"));

        var manualResult = await detector.SetManualPathAsync(BrowserEngineType.Chrome, "/custom/chrome");
        Assert.True(manualResult.IsFound);
        Assert.True(manualResult.IsCustomPath);
        Assert.Equal("Manual", manualResult.Source);
        Assert.Equal("199.0.0.9", manualResult.Version);

        // Simulate deleted manual path: reports IsFound = false instead of throwing.
        probe.RemoveFile("/custom/chrome");
        var missingManual = await detector.DetectAsync(BrowserEngineType.Chrome);
        Assert.False(missingManual.IsFound);
        Assert.True(missingManual.IsCustomPath);
        Assert.NotNull(missingManual.Message);

        // Clearing manual path falls back to auto-detection.
        await detector.ClearManualPathAsync(BrowserEngineType.Chrome);
        var autoResult = await detector.DetectAsync(BrowserEngineType.Chrome);
        Assert.True(autoResult.IsFound);
        Assert.False(autoResult.IsCustomPath);
        Assert.Equal("/usr/bin/google-chrome", autoResult.ExecutablePath);
    }

    [Fact]
    public async Task DetectAsync_WhenVersionReaderFails_ReturnsFoundWithUnknownVersion()
    {
        var probe = new FakeFileSystemProbe(files: ["/usr/bin/google-chrome"]);
        var detector = new BrowserDetector(
            _db.Settings,
            _db.BrowserCores,
            probe,
            new ThrowingVersionReader(),
            PlatformKind.Linux);

        var result = await detector.DetectAsync(BrowserEngineType.Chrome);
        Assert.True(result.IsFound);
        Assert.Equal("Unknown", result.Version);
    }

    [Fact]
    public async Task DetectAsync_RejectsPortableChromiumEngine()
    {
        var detector = new BrowserDetector(_db.Settings, _db.BrowserCores, new FakeFileSystemProbe(), new FakeVersionReader(), PlatformKind.Linux);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => detector.DetectAsync(BrowserEngineType.PortableChromium));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => detector.SetManualPathAsync(BrowserEngineType.PortableChromium, "/bin/x"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => detector.ClearManualPathAsync(BrowserEngineType.PortableChromium));
    }

    [Fact]
    public async Task SyncSystemBrowsersAsync_PreservesPortableCoresAndExistingIds_AndMarksRemovedSystemBrowser()
    {
        var portable = await _db.BrowserCores.CreateAsync(new BrowserCore
        {
            Name = "Portable 130",
            EngineType = BrowserEngineType.PortableChromium,
            Version = "130.0.0",
            ExecutablePath = "/cores/130/chrome",
            IsSystemBrowser = false,
            IsDefault = true,
        });

        var probe = new FakeFileSystemProbe(files: ["/usr/bin/google-chrome"]);
        var versions = new FakeVersionReader(new Dictionary<string, string?>
        {
            ["/usr/bin/google-chrome"] = "159.0.1",
        });

        var detector = new BrowserDetector(_db.Settings, _db.BrowserCores, probe, versions, PlatformKind.Linux);
        await detector.SyncSystemBrowsersAsync();

        var chromeFirst = (await _db.BrowserCores.GetByEngineAsync(BrowserEngineType.Chrome)).Single();
        Assert.True(chromeFirst.IsSystemBrowser);
        Assert.True(chromeFirst.IsInstalled);
        Assert.True(chromeFirst.IsDefault);

        // Resync with updated version keeps the same Id.
        versions.Set("/usr/bin/google-chrome", "160.0.2");
        await detector.SyncSystemBrowsersAsync();
        var chromeUpdated = (await _db.BrowserCores.GetByIdAsync(chromeFirst.Id))!;
        Assert.Equal("160.0.2", chromeUpdated.Version);
        Assert.True(chromeUpdated.IsInstalled);

        // Remove Chrome from disk -> marked IsInstalled = false without deleting row or touching portable core.
        probe.RemoveFile("/usr/bin/google-chrome");
        await detector.SyncSystemBrowsersAsync();
        Assert.False((await _db.BrowserCores.GetByIdAsync(chromeFirst.Id))!.IsInstalled);
        Assert.NotNull(await _db.BrowserCores.GetByIdAsync(portable.Id));
    }

    [Fact]
    public async Task DetectAllAsync_OnCurrentContainer_NeverThrows()
    {
        var detector = new BrowserDetector(_db.Settings, _db.BrowserCores);
        var results = await detector.DetectAllAsync();
        Assert.Equal(4, results.Count);
    }

    private sealed class FakeFileSystemProbe : IFileSystemProbe
    {
        private readonly HashSet<string> _files;
        private readonly Dictionary<string, string?> _env;
        private readonly string? _homeDir;
        private readonly IReadOnlyList<string> _pathDirs;

        public FakeFileSystemProbe(
            IEnumerable<string>? files = null,
            Dictionary<string, string?>? env = null,
            string? homeDir = null,
            IReadOnlyList<string>? pathDirs = null)
        {
            _files = new HashSet<string>(files ?? [], StringComparer.OrdinalIgnoreCase);
            _env = env ?? [];
            _homeDir = homeDir;
            _pathDirs = pathDirs ?? [];
        }

        public void RemoveFile(string path) => _files.Remove(path);
        public bool FileExists(string path) => _files.Contains(path);
        public bool DirectoryExists(string path) => false;
        public bool IsExecutable(string path) => _files.Contains(path);
        public void EnsureExecutable(string path) { }
        public void ApplyUnixPermissions(string path, int mode) { }
        public string? GetEnvironmentVariable(string name) => _env.GetValueOrDefault(name);
        public string? GetHomeDirectory() => _homeDir;
        public IReadOnlyList<string> GetPathDirectories() => _pathDirs;
    }

    private sealed class FakeVersionReader(Dictionary<string, string?>? map = null) : IBrowserVersionReader
    {
        private readonly Dictionary<string, string?> _map = map ?? [];
        public void Set(string path, string? version) => _map[path] = version;
        public Task<string?> ReadVersionAsync(string executablePath, CancellationToken cancellationToken = default)
            => Task.FromResult(_map.GetValueOrDefault(executablePath));
    }

    private sealed class ThrowingVersionReader : IBrowserVersionReader
    {
        public Task<string?> ReadVersionAsync(string executablePath, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Simulated version read failure.");
    }
}
