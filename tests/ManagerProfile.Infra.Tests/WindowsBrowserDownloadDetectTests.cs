using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Browsers;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Storage;
using ManagerProfile.Platform.Browsers;

namespace ManagerProfile.Infra.Tests;

public sealed class WindowsBrowserDownloadDetectTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-win-deps-{Guid.NewGuid():N}");

    public WindowsBrowserDownloadDetectTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task DownloadsGoToCoresDirDotDownloads_TracksDynamicUpdate_AndNeverHardcodesWrongFolder()
    {
        var dbPath = Path.Combine(_tempRoot, "dynamic-dir.db");
        var coresDirA = Path.Combine(_tempRoot, "cores-a");
        var coresDirB = Path.Combine(_tempRoot, "cores-b");
        var profilesDir = Path.Combine(_tempRoot, "profiles");
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var settings = new SqliteAppSettingsRepository(connFactory);
        var profiles = new SqliteProfileRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);
        var coreOptions = new CoreManagerOptions(coresDirA);
        var catalog = new FixedCatalog(
            "win-x64",
            new BrowserDependencyEntry(
                BrowserEngineType.Edge,
                "win-x64",
                "Microsoft Edge",
                "stable",
                "https://c2rsetup.officeapps.live.com/c2r/downloadEdge.aspx?platform=Default&source=EdgeStablePage&Channel=Stable&language=en",
                PackageKind: BrowserDependencyPackageKind.Installer));

        var payload = Encoding.UTF8.GetBytes("fake-edge-exe-installer");
        var handler = new CountingHttpHandler(payload);
        using var http = new HttpClient(handler);
        var coreManager = new CoreManager(coreOptions, cores, http, legacyDownloadsDirectories: []);
        var detector = new SwitchableDetector();
        var runner = new FakeInstallerRunner(_ => new BrowserInstallerRunResult(BrowserInstallerStatus.UserCancelledUac));
        var service = new BrowserDependencyService(
            catalog,
            coreManager,
            detector,
            cores,
            storage,
            http,
            coreManagerOptions: coreOptions,
            installerRunner: runner,
            legacyDownloadsDirectories: [],
            postInstallRetryDelays: []);

        var edgeProfile = await profiles.CreateAsync(new Profile
        {
            Name = "Edge Win",
            BrowserEngine = BrowserEngineType.Edge,
            UserDataDir = storage.GetUserDataDirectory(Guid.NewGuid(), BrowserEngineType.Edge),
        });

        // 1. Saves inside <coresDirA>/.downloads/edge-stable.exe (NOT .aspx and NOT hardcoded downloads/browsers or dowload).
        var expectedPathA = Path.Combine(coresDirA, ".downloads", "edge-stable.exe");
        var first = await service.EnsureReadyAsync(edgeProfile);
        Assert.False(first.Success);
        Assert.True(first.RequiresManualInstall);
        Assert.Equal(expectedPathA, first.DownloadedFilePath);
        Assert.True(File.Exists(expectedPathA));
        Assert.Equal(1, handler.CallCount);
        Assert.Contains("UAC", first.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(expectedPathA, first.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(Path.Combine(coresDirA, ".downloads"), "*.part"));

        // 2. Re-creating service (simulating app restart) reuses cached file -> 0 extra HTTP calls.
        var restartedService = new BrowserDependencyService(
            catalog,
            coreManager,
            detector,
            cores,
            storage,
            http,
            coreManagerOptions: coreOptions,
            installerRunner: runner,
            legacyDownloadsDirectories: [],
            postInstallRetryDelays: []);
        var second = await restartedService.EnsureReadyAsync(edgeProfile);
        Assert.False(second.Success);
        Assert.True(second.RequiresManualInstall);
        Assert.Equal(expectedPathA, second.DownloadedFilePath);
        Assert.Equal(1, handler.CallCount);

        // 3. Updating CoreManagerOptions.CoresDirectory dynamically shifts downloads dir without restart.
        coreOptions.UpdateCoresDirectory(coresDirB);
        var expectedPathB = Path.Combine(coresDirB, ".downloads", "edge-stable.exe");
        Assert.Equal(Path.Combine(coresDirB, ".downloads"), restartedService.ResolveDownloadsDirectory());
        var third = await restartedService.EnsureReadyAsync(edgeProfile);
        Assert.Equal(expectedPathB, third.DownloadedFilePath);
        Assert.True(File.Exists(expectedPathB));
        Assert.Equal(2, handler.CallCount);

        connFactory.ClearPools();
    }

    [Fact]
    public async Task WindowsInstallerFlow_RunsInstaller_Rescans_DeletesCacheOnSuccess_AndPreservesCacheOnFailure()
    {
        var dbPath = Path.Combine(_tempRoot, "win-installer.db");
        var coresDir = Path.Combine(_tempRoot, "cores-win");
        var legacyDowloadDir = Path.Combine(_tempRoot, "legacy", "dowload");
        var profilesDir = Path.Combine(_tempRoot, "profiles-win");
        Directory.CreateDirectory(legacyDowloadDir);
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);
        var coreOptions = new CoreManagerOptions(coresDir);
        var probe = new AlwaysExistsProbe();

        // Pre-seed installer inside legacy typo folder "dowload/" to verify read-only fallback reuse.
        var legacyInstallerPath = Path.Combine(legacyDowloadDir, "chrome-win-x64.exe");
        await File.WriteAllBytesAsync(legacyInstallerPath, Encoding.UTF8.GetBytes("legacy-chrome-setup"));

        var chromeExePath = Path.Combine(_tempRoot, "installed", "Google", "Chrome", "Application", "chrome.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(chromeExePath)!);
        await File.WriteAllBytesAsync(chromeExePath, Encoding.UTF8.GetBytes("stub-exe"));

        var catalog = new FixedCatalog(
            "win-x64",
            new BrowserDependencyEntry(
                BrowserEngineType.Chrome,
                "win-x64",
                "Google Chrome",
                "stable",
                "https://dl.google.com/chrome/install/latest/chrome_installer.exe",
                PackageKind: BrowserDependencyPackageKind.Installer));

        var handler = new CountingHttpHandler(Encoding.UTF8.GetBytes("should-not-be-fetched"));
        using var http = new HttpClient(handler);
        var coreManager = new CoreManager(coreOptions, cores, http, probe, legacyDownloadsDirectories: [legacyDowloadDir]);

        var detector = new SwitchableDetector(cores);
        var runnerCalls = 0;
        var runner = new FakeInstallerRunner(_ =>
        {
            runnerCalls++;
            // Simulate installer placing chrome.exe on disk before exiting.
            detector.SeedOnNextSync = new BrowserCore
            {
                Name = "Google Chrome",
                EngineType = BrowserEngineType.Chrome,
                Version = "131.0.6778.86",
                ExecutablePath = chromeExePath,
                IsSystemBrowser = true,
                IsInstalled = true,
                IsDefault = true,
            };
            return new BrowserInstallerRunResult(BrowserInstallerStatus.Succeeded, ExitCode: 0);
        });

        var stages = new List<BrowserDependencyStage>();
        var service = new BrowserDependencyService(
            catalog,
            coreManager,
            detector,
            cores,
            storage,
            http,
            probe,
            coreManagerOptions: coreOptions,
            installerRunner: runner,
            legacyDownloadsDirectories: [legacyDowloadDir],
            postInstallRetryDelays: []);

        var profile = await profiles.CreateAsync(new Profile
        {
            Name = "Chrome Auto Install",
            BrowserEngine = BrowserEngineType.Chrome,
            UserDataDir = storage.GetUserDataDirectory(Guid.NewGuid(), BrowserEngineType.Chrome),
        });

        var result = await service.EnsureReadyAsync(profile, new SyncProgress(p => stages.Add(p.Stage)));
        Assert.True(result.Success, result.Message);
        Assert.NotNull(result.Core);
        Assert.Equal(chromeExePath, result.Core!.ExecutablePath);
        Assert.Equal(0, handler.CallCount);
        Assert.Equal(1, runnerCalls);
        Assert.Contains(BrowserDependencyStage.Installing, stages);
        Assert.Contains(BrowserDependencyStage.Checking, stages);
        Assert.Contains(BrowserDependencyStage.Completed, stages);
        // Legacy user file is NOT deleted; only active .downloads cache is cleaned on commit.
        Assert.True(File.Exists(legacyInstallerPath));

        // Now test active .downloads cleanup on successful install for Brave.
        var braveCatalog = new FixedCatalog(
            "win-x64",
            new BrowserDependencyEntry(
                BrowserEngineType.Brave,
                "win-x64",
                "Brave Browser",
                "stable",
                "https://laptop-updates.brave.com/latest/winx64",
                PackageKind: BrowserDependencyPackageKind.Installer));
        var braveExePath = Path.Combine(_tempRoot, "installed", "Brave", "brave.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(braveExePath)!);
        await File.WriteAllBytesAsync(braveExePath, Encoding.UTF8.GetBytes("stub-brave"));

        var braveHandler = new CountingHttpHandler(Encoding.UTF8.GetBytes("brave-setup-bytes"));
        using var braveHttp = new HttpClient(braveHandler);
        var braveDetector = new SwitchableDetector(cores);
        var failThenSucceed = false;
        var braveRunner = new FakeInstallerRunner(_ =>
        {
            if (!failThenSucceed)
            {
                failThenSucceed = true;
                return new BrowserInstallerRunResult(BrowserInstallerStatus.Failed, ExitCode: 1603, ErrorMessage: "MSI error 1603");
            }

            braveDetector.SeedOnNextSync = new BrowserCore
            {
                Name = "Brave Browser",
                EngineType = BrowserEngineType.Brave,
                Version = "1.75.1",
                ExecutablePath = braveExePath,
                IsSystemBrowser = true,
                IsInstalled = true,
                IsDefault = true,
            };
            return new BrowserInstallerRunResult(BrowserInstallerStatus.Succeeded, ExitCode: 0);
        });

        var braveService = new BrowserDependencyService(
            braveCatalog,
            coreManager,
            braveDetector,
            cores,
            storage,
            braveHttp,
            probe,
            coreManagerOptions: coreOptions,
            installerRunner: braveRunner,
            legacyDownloadsDirectories: [],
            postInstallRetryDelays: []);

        var braveProfile = await profiles.CreateAsync(new Profile
        {
            Name = "Brave Retry",
            BrowserEngine = BrowserEngineType.Brave,
            UserDataDir = storage.GetUserDataDirectory(Guid.NewGuid(), BrowserEngineType.Brave),
        });

        var braveCachePath = Path.Combine(coresDir, ".downloads", "brave-stable.exe");
        // Attempt 1: downloads, installer fails (1603) -> keeps cached installer, returns RequiresManualInstall.
        var failed = await braveService.EnsureReadyAsync(braveProfile);
        Assert.False(failed.Success);
        Assert.True(failed.RequiresManualInstall);
        Assert.Equal(braveCachePath, failed.DownloadedFilePath);
        Assert.True(File.Exists(braveCachePath));
        Assert.Equal(1, braveHandler.CallCount);
        Assert.Contains("1603", failed.Message, StringComparison.Ordinal);

        // Attempt 2: reuses cache (0 extra HTTP GET), installer succeeds, verifies binary -> deletes cache!
        var succeeded = await braveService.EnsureReadyAsync(braveProfile);
        Assert.True(succeeded.Success, succeeded.Message);
        Assert.Equal(1, braveHandler.CallCount);
        Assert.False(File.Exists(braveCachePath));

        connFactory.ClearPools();
    }

    [Fact]
    public async Task IncompleteContentLengthDownload_AbortsAndRemovesPartFile()
    {
        var dbPath = Path.Combine(_tempRoot, "incomplete.db");
        var coresDir = Path.Combine(_tempRoot, "cores-inc");
        var profilesDir = Path.Combine(_tempRoot, "profiles-inc");
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);
        var coreOptions = new CoreManagerOptions(coresDir);
        var catalog = new FixedCatalog(
            "win-x64",
            new BrowserDependencyEntry(
                BrowserEngineType.CocCoc,
                "win-x64",
                "Cốc Cốc",
                "stable",
                "https://files.coccoc.com/browser/coccoc_standalone_vi.exe",
                PackageKind: BrowserDependencyPackageKind.Installer));

        // Claim Content-Length = 1000 while sending only 10 bytes.
        var handler = new CountingHttpHandler(Encoding.UTF8.GetBytes("0123456789"), declaredContentLength: 1000);
        using var http = new HttpClient(handler);
        var service = new BrowserDependencyService(
            catalog,
            new CoreManager(coreOptions, cores, http, legacyDownloadsDirectories: []),
            new SwitchableDetector(),
            cores,
            storage,
            http,
            coreManagerOptions: coreOptions,
            installerRunner: new FakeInstallerRunner(_ => new BrowserInstallerRunResult(BrowserInstallerStatus.Succeeded)),
            legacyDownloadsDirectories: []);

        var profile = await profiles.CreateAsync(new Profile
        {
            Name = "CocCoc Truncated",
            BrowserEngine = BrowserEngineType.CocCoc,
            UserDataDir = storage.GetUserDataDirectory(Guid.NewGuid(), BrowserEngineType.CocCoc),
        });

        var result = await service.EnsureReadyAsync(profile);
        Assert.False(result.Success);
        Assert.False(File.Exists(Path.Combine(coresDir, ".downloads", "coccoc-stable.exe")));
        Assert.False(File.Exists(Path.Combine(coresDir, ".downloads", "coccoc-stable.exe.part")));

        connFactory.ClearPools();
    }

    [Fact]
    public async Task NestedWindowsZip_ExtractsToCoresDir_AndOrphanExeInCoresDir_AutoRegistersWhenDbEmpty()
    {
        var dbPath = Path.Combine(_tempRoot, "nested-zip.db");
        var coresDir = Path.Combine(_tempRoot, "cores-nested");
        var profilesDir = Path.Combine(_tempRoot, "profiles-nested");
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var profiles = new SqliteProfileRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);
        var coreOptions = new CoreManagerOptions(coresDir);

        // Include sibling LICENSE file so ResolveContentRoot stops before unwrapping chrome-win64/.
        var zipBytes = CreateZip(
            ("LICENSE", "license text"),
            ("chrome-win64/chrome.exe", "MZ-stub-chrome"));
        var zipSha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var handler = new CountingHttpHandler(zipBytes);
        using var http = new HttpClient(handler);
        var probe = new AlwaysExistsProbe();
        var coreManager = new CoreManager(coreOptions, cores, http, probe, legacyDownloadsDirectories: []);

        var installed = await coreManager.InstallCoreAsync(new CorePackageDescriptor
        {
            Name = "Portable Chromium",
            EngineType = BrowserEngineType.PortableChromium,
            Version = "148.0.7778.215",
            DownloadUrl = "https://mirror.local/ungoogled-chromium_148.0.7778.215-1.1_windows_x64.zip",
            ExpectedSha256 = zipSha,
            ArchiveFormat = CoreArchiveFormat.Zip,
        });

        var expectedExe = Path.Combine(coresDir, "portablechromium-148.0.7778.215", "chrome-win64", "chrome.exe");
        Assert.Equal(expectedExe, installed.ExecutablePath);
        Assert.True(File.Exists(expectedExe));
        Assert.Equal(1, handler.CallCount);

        // Simulate DB wipe: BrowserCores table is completely empty while files remain in storage.cores_dir.
        await cores.DeleteAsync(installed.Id);
        Assert.Empty(await cores.GetAllAsync());

        var depService = new BrowserDependencyService(
            new FixedCatalog("win-x64", null),
            coreManager,
            new SwitchableDetector(),
            cores,
            storage,
            http,
            probe,
            coreManagerOptions: coreOptions,
            legacyDownloadsDirectories: []);

        var ready = await depService.IsEngineReadyAsync(BrowserEngineType.PortableChromium);
        Assert.True(ready.IsReady);
        Assert.NotNull(ready.Core);
        Assert.Equal(expectedExe, ready.Core!.ExecutablePath);
        Assert.Single(await cores.GetByEngineAsync(BrowserEngineType.PortableChromium));

        // Isolation: PortableChromium folder MUST NOT satisfy Chrome.
        var chromeReady = await depService.IsEngineReadyAsync(BrowserEngineType.Chrome);
        Assert.False(chromeReady.IsReady);

        // ReconcileInstalledCoresAsync also discovers orphan chrome-* folders.
        var orphanChromeExe = Path.Combine(coresDir, "chrome-131.0.6778.86", "chrome-win", "chrome.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(orphanChromeExe)!);
        await File.WriteAllBytesAsync(orphanChromeExe, Encoding.UTF8.GetBytes("MZ-chrome"));
        var reconciled = await coreManager.ReconcileInstalledCoresAsync();
        Assert.True(reconciled >= 1);
        var chromeCores = await cores.GetByEngineAsync(BrowserEngineType.Chrome);
        Assert.Contains(chromeCores, c => c.ExecutablePath == orphanChromeExe && c.IsInstalled);

        connFactory.ClearPools();
    }

    [Fact]
    public async Task WindowsAppPathsParser_RegistryCandidates_AndLocalAppDataFallback_WorkCleanlyOffline()
    {
        // 1. Parser handles quoted paths, trailing args, env expansion, Path list, and rejects junk.
        string Expand(string s) => s.Replace("%LOCALAPPDATA%", @"C:\Users\Administrator\AppData\Local", StringComparison.OrdinalIgnoreCase);

        var parsedQuoted = WindowsAppPathsParser.ParseExecutablePath(
            "\"%LOCALAPPDATA%\\CocCoc\\Browser\\Application\\browser.exe\" --profile-directory=Default",
            Expand);
        Assert.Equal(@"C:\Users\Administrator\AppData\Local\CocCoc\Browser\Application\browser.exe", parsedQuoted);

        var parsedUnquoted = WindowsAppPathsParser.ParseExecutablePath(
            @"D:\Apps\Google\Chrome\Application\chrome.exe %1",
            Expand);
        Assert.Equal(@"D:\Apps\Google\Chrome\Application\chrome.exe", parsedUnquoted);

        Assert.Null(WindowsAppPathsParser.ParseExecutablePath(@"C:\NotAnExecutable\readme.txt"));
        Assert.Null(WindowsAppPathsParser.ParseExecutablePath("   "));
        Assert.Null(WindowsAppPathsParser.ParseExecutablePath("\"unterminated.exe"));

        var extracted = WindowsAppPathsParser.ExtractCandidates(
            defaultValue: null,
            pathValue: @"C:\Custom\Bin; %LOCALAPPDATA%\BraveSoftware\Brave-Browser\Application ",
            executableFileName: "brave.exe",
            expandEnvironmentVariables: Expand);
        Assert.Equal(
            [
                @"C:\Custom\Bin\brave.exe",
                @"C:\Users\Administrator\AppData\Local\BraveSoftware\Brave-Browser\Application\brave.exe",
            ],
            extracted);

        // 2. DefaultBrowserPaths uses USERPROFILE\AppData\Local fallback, ProgramW6432, and Registry probe.
        var dbPath = Path.Combine(_tempRoot, "win-detect.db");
        var coresDir = Path.Combine(_tempRoot, "cores-detect");
        Directory.CreateDirectory(coresDir);
        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();
        var settings = new SqliteAppSettingsRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);

        var regChrome = @"E:\PortableApps\Chrome\chrome.exe";
        var adminCocCoc = @"C:\Users\Administrator\AppData\Local\CocCoc\Browser\Application\browser.exe";
        var w64Edge = @"C:\Program Files\Microsoft\Edge\Application\msedge.exe";
        var probe = new FakeProbe(
            files: [regChrome, adminCocCoc, w64Edge],
            env: new Dictionary<string, string?>
            {
                ["ProgramW6432"] = @"C:\Program Files",
                ["USERPROFILE"] = @"C:\Users\Administrator",
            });
        var registryProbe = new FakeRegistryProbe(new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["chrome.exe"] = [regChrome],
        });

        var detector = new BrowserDetector(
            settings,
            cores,
            probe,
            versionReader: new FakeVersionReader(),
            platform: PlatformKind.Windows,
            registryProbe: registryProbe,
            coreManagerOptions: new CoreManagerOptions(coresDir));

        var chrome = await detector.DetectAsync(BrowserEngineType.Chrome);
        Assert.True(chrome.IsFound);
        Assert.Equal(regChrome, chrome.ExecutablePath);

        var cocCoc = await detector.DetectAsync(BrowserEngineType.CocCoc);
        Assert.True(cocCoc.IsFound);
        Assert.Equal(adminCocCoc, cocCoc.ExecutablePath);

        var edge = await detector.DetectAsync(BrowserEngineType.Edge);
        Assert.True(edge.IsFound);
        Assert.Equal(w64Edge, edge.ExecutablePath);

        // 3. Installer launch spec builds passive MSI command and safe EXE args.
        var (msiExe, msiArgs) = SystemBrowserInstallerRunner.BuildLaunchSpec(@"C:\temp\chrome.msi", ".msi", BrowserEngineType.Chrome);
        Assert.Equal("msiexec.exe", msiExe);
        Assert.Equal("/i \"C:\\temp\\chrome.msi\" /passive /norestart", msiArgs);

        var (ccExe, ccArgs) = SystemBrowserInstallerRunner.BuildLaunchSpec(@"C:\temp\coccoc.exe", ".exe", BrowserEngineType.CocCoc);
        Assert.Equal(@"C:\temp\coccoc.exe", ccExe);
        Assert.Equal(string.Empty, ccArgs);

        var (chExe, chArgs) = SystemBrowserInstallerRunner.BuildLaunchSpec(@"C:\temp\chrome.exe", ".exe", BrowserEngineType.Chrome);
        Assert.Equal(@"C:\temp\chrome.exe", chExe);
        Assert.Equal("/silent /install", chArgs);

        connFactory.ClearPools();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    private static byte[] CreateZip(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var s = entry.Open();
                s.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return ms.ToArray();
    }

    private sealed class FixedCatalog(string rid, BrowserDependencyEntry? entry) : IBrowserDependencyCatalog
    {
        public string GetCurrentRuntimeId() => rid;
        public Task<BrowserDependencyEntry?> ResolveAsync(BrowserEngineType engineType, string? runtimeId = null, CancellationToken cancellationToken = default)
            => Task.FromResult(entry is not null && entry.EngineType == engineType ? entry : null);
        public Task<IReadOnlyList<BrowserDependencyEntry>> GetAllEntriesAsync(string? runtimeId = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<BrowserDependencyEntry>>(entry is null ? [] : [entry]);
    }

    private sealed class CountingHttpHandler(byte[] payload, long? declaredContentLength = null) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            };
            response.Content.Headers.ContentLength = declaredContentLength ?? payload.Length;
            return Task.FromResult(response);
        }
    }

    private sealed class FakeInstallerRunner(Func<string, BrowserInstallerRunResult> handler) : IBrowserInstallerRunner
    {
        public Task<BrowserInstallerRunResult> RunInstallerAsync(
            string installerPath,
            BrowserEngineType engineType,
            TimeSpan timeout,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(installerPath));
    }

    private sealed class SwitchableDetector(IBrowserCoreRepository? coreRepository = null) : IBrowserDetector
    {
        public BrowserCore? SeedOnNextSync { get; set; }

        public Task<IReadOnlyList<BrowserDetectionResult>> DetectAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BrowserDetectionResult>>([]);
        public Task<BrowserDetectionResult> DetectAsync(BrowserEngineType engineType, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<BrowserDetectionResult> SetManualPathAsync(BrowserEngineType engineType, string executablePath, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task ClearManualPathAsync(BrowserEngineType engineType, CancellationToken ct = default) =>
            Task.CompletedTask;

        public async Task<IReadOnlyList<BrowserCore>> SyncSystemBrowsersAsync(CancellationToken ct = default)
        {
            if (SeedOnNextSync is not null && coreRepository is not null)
            {
                var created = await coreRepository.CreateAsync(SeedOnNextSync, ct).ConfigureAwait(false);
                SeedOnNextSync = null;
                return [created];
            }

            return [];
        }
    }

    private sealed class AlwaysExistsProbe : IFileSystemProbe
    {
        public bool FileExists(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        public bool DirectoryExists(string path) => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);
        public bool IsExecutable(string path) => FileExists(path);
        public void EnsureExecutable(string path) { }
        public void ApplyUnixPermissions(string path, int mode) { }
        public string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);
        public string? GetHomeDirectory() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public IReadOnlyList<string> GetPathDirectories() => [];
    }

    private sealed class FakeProbe(IEnumerable<string> files, Dictionary<string, string?> env) : IFileSystemProbe
    {
        private readonly HashSet<string> _files = new(files, StringComparer.OrdinalIgnoreCase);
        public bool FileExists(string path) => _files.Contains(path);
        public bool DirectoryExists(string path) => false;
        public bool IsExecutable(string path) => _files.Contains(path);
        public void EnsureExecutable(string path) { }
        public void ApplyUnixPermissions(string path, int mode) { }
        public string? GetEnvironmentVariable(string name) => env.GetValueOrDefault(name);
        public string? GetHomeDirectory() => null;
        public IReadOnlyList<string> GetPathDirectories() => [];
    }

    private sealed class FakeRegistryProbe(Dictionary<string, IReadOnlyList<string>> map) : IWindowsRegistryProbe
    {
        public IReadOnlyList<string> GetAppPathExecutableCandidates(string executableFileName) =>
            map.TryGetValue(executableFileName, out var list) ? list : [];
    }

    private sealed class FakeVersionReader : IBrowserVersionReader
    {
        public Task<string?> ReadVersionAsync(string executablePath, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("131.0.0.1");
    }

    private sealed class SyncProgress(Action<BrowserDependencyProgress> onReport) : IProgress<BrowserDependencyProgress>
    {
        public void Report(BrowserDependencyProgress value) => onReport(value);
    }
}
