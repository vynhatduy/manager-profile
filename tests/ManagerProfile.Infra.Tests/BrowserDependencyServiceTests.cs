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

namespace ManagerProfile.Infra.Tests;

public sealed class BrowserDependencyServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-deps-{Guid.NewGuid():N}");

    public BrowserDependencyServiceTests() => Directory.CreateDirectory(_tempRoot);

    [Fact]
    public async Task EnsureReady_DownloadsVerifiesExtractsOnce_SkipsOnSecondStart_AndCleansOnErrorOrCancel()
    {
        var dbPath = Path.Combine(_tempRoot, "deps.db");
        var coresDir = Path.Combine(_tempRoot, "cores");
        var profilesDir = Path.Combine(_tempRoot, "profiles");
        var downloadsDir = Path.Combine(_tempRoot, "downloads");
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var settings = new SqliteAppSettingsRepository(connFactory);
        var profiles = new SqliteProfileRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);
        var catalog = new DefaultBrowserDependencyCatalog(settings);
        var rid = catalog.GetCurrentRuntimeId();

        // Create tiny valid .zip archive containing a stub 'chrome' executable.
        var zipBytes = CreateTinyCoreZip("chrome", "#!/bin/sh\necho ok\n");
        var zipSha256 = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();

        var handler = new MockHttpHandler(zipBytes);
        using var httpClient = new HttpClient(handler);
        var coreManager = new CoreManager(new CoreManagerOptions(coresDir), cores, httpClient);
        var detector = new NoOpDetector();
        var service = new BrowserDependencyService(catalog, coreManager, detector, cores, storage, httpClient, downloadsDirectory: downloadsDir);

        // Configure per-engine AppSettings mirror override for PortableChromium.
        var prefix = $"dependencies.portablechromium.{rid}";
        await settings.SetAsync($"{prefix}.url", "https://mirror.local/portable-core.zip");
        await settings.SetAsync($"{prefix}.sha256", zipSha256);
        await settings.SetAsync($"{prefix}.version", "131.0.1");
        await settings.SetAsync($"{prefix}.format", "Zip");
        await settings.SetAsync($"{prefix}.kind", "PortableArchive");

        var profile = await profiles.CreateAsync(new Profile
        {
            Name = "Auto Dep Profile",
            BrowserEngine = BrowserEngineType.PortableChromium,
            UserDataDir = storage.GetUserDataDirectory(Guid.NewGuid(), BrowserEngineType.PortableChromium),
        });

        // 1. First Start: not ready -> downloads, verifies SHA-256, extracts, registers BrowserCores.
        var statusBefore = await service.IsReadyAsync(profile);
        Assert.False(statusBefore.IsReady);
        Assert.True(statusBefore.RequiresDownload);

        var stages = new List<BrowserDependencyStage>();
        var progress = new SyncProgress(p => stages.Add(p.Stage));
        var first = await service.EnsureReadyAsync(profile, progress);
        Assert.True(first.Success, first.Message);
        Assert.NotNull(first.Core);
        Assert.True(File.Exists(first.Core!.ExecutablePath));
        Assert.Equal(1, handler.CallCount);
        Assert.Contains(BrowserDependencyStage.Downloading, stages);
        Assert.Contains(BrowserDependencyStage.Completed, stages);

        // 2. Second Start: already ready -> 0 extra HTTP requests!
        var second = await service.EnsureReadyAsync(profile);
        Assert.True(second.Success);
        Assert.Equal(1, handler.CallCount);

        // 3. Corrupt SHA-256 on system browser installer override -> fails, deletes .part temp, never ready.
        var sysPrefix = $"dependencies.brave.{rid}";
        await settings.SetAsync($"{sysPrefix}.url", "https://mirror.local/brave-installer.deb");
        await settings.SetAsync($"{sysPrefix}.sha256", new string('f', 64));
        await settings.SetAsync($"{sysPrefix}.kind", "Installer");

        var braveProfile = await profiles.CreateAsync(new Profile
        {
            Name = "Brave Missing",
            BrowserEngine = BrowserEngineType.Brave,
            UserDataDir = storage.GetUserDataDirectory(Guid.NewGuid(), BrowserEngineType.Brave),
        });

        var badResult = await service.EnsureReadyAsync(braveProfile);
        Assert.False(badResult.Success);
        Assert.Contains("SHA-256", badResult.Message);
        if (Directory.Exists(downloadsDir))
        {
            Assert.Empty(Directory.GetFiles(downloadsDir, "*.part-*"));
        }

        // 4. Cancellation mid-download -> returns WasCancelled=true and cleans temp files.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelledResult = await service.EnsureReadyAsync(braveProfile, cancellationToken: cts.Token);
        Assert.False(cancelledResult.Success);
        Assert.True(cancelledResult.WasCancelled);

        connFactory.ClearPools();
    }

    [Fact]
    public async Task DefaultCatalog_UsesPortableZipForChromeLinux_AndValidPinnedPortableChromiumUrls()
    {
        var dbPath = Path.Combine(_tempRoot, "catalog.db");
        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();
        var settings = new SqliteAppSettingsRepository(connFactory);
        var catalog = new DefaultBrowserDependencyCatalog(settings);

        var linuxChrome = await catalog.ResolveAsync(BrowserEngineType.Chrome, "linux-x64");
        Assert.NotNull(linuxChrome);
        Assert.Equal(BrowserDependencyPackageKind.PortableArchive, linuxChrome!.PackageKind);
        Assert.Equal(CoreArchiveFormat.Zip, linuxChrome.ArchiveFormat);
        Assert.StartsWith("https://", linuxChrome.DownloadUrl, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".zip", linuxChrome.DownloadUrl, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".deb", linuxChrome.DownloadUrl, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(linuxChrome.ExpectedSha256);
        Assert.Equal(64, linuxChrome.ExpectedSha256!.Length);

        foreach (var rid in new[] { "linux-x64", "win-x64", "osx-arm64" })
        {
            var portable = await catalog.ResolveAsync(BrowserEngineType.PortableChromium, rid);
            Assert.NotNull(portable);
            Assert.DoesNotContain("131.0.6778.85", portable!.DownloadUrl, StringComparison.Ordinal);
            Assert.DoesNotContain("131.0.6778.85", portable.Version, StringComparison.Ordinal);
            Assert.StartsWith("https://", portable.DownloadUrl, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(portable.ExpectedSha256);
            Assert.Equal(64, portable.ExpectedSha256!.Length);
        }

        connFactory.ClearPools();
    }

    [Fact]
    public async Task EnsureReady_ReusesExistingInstaller_AndFormatsVietnameseHttp404Error()
    {
        var dbPath = Path.Combine(_tempRoot, "reuse.db");
        var coresDir = Path.Combine(_tempRoot, "cores2");
        var profilesDir = Path.Combine(_tempRoot, "profiles2");
        var downloadsDir = Path.Combine(_tempRoot, "downloads2");
        Directory.CreateDirectory(profilesDir);
        Directory.CreateDirectory(downloadsDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var settings = new SqliteAppSettingsRepository(connFactory);
        var profiles = new SqliteProfileRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);
        var catalog = new DefaultBrowserDependencyCatalog(settings);
        var rid = catalog.GetCurrentRuntimeId();

        // 1. Pre-existing installer matching ExpectedSha256 is reused without making an HTTP call.
        var installerBytes = Encoding.UTF8.GetBytes("fake-installer-payload");
        var installerSha = Convert.ToHexString(SHA256.HashData(installerBytes)).ToLowerInvariant();
        var cachedPath = Path.Combine(downloadsDir, $"edge-{rid}.deb");
        await File.WriteAllBytesAsync(cachedPath, installerBytes);

        var edgePrefix = $"dependencies.edge.{rid}";
        await settings.SetAsync($"{edgePrefix}.url", "https://mirror.local/edge.deb");
        await settings.SetAsync($"{edgePrefix}.sha256", installerSha);
        await settings.SetAsync($"{edgePrefix}.kind", "Installer");

        var counterHandler = new CountingStatusHandler(HttpStatusCode.NotFound);
        using var httpClient = new HttpClient(counterHandler);
        var coreManager = new CoreManager(new CoreManagerOptions(coresDir), cores, httpClient);
        var service = new BrowserDependencyService(catalog, coreManager, new NoOpDetector(), cores, storage, httpClient, downloadsDirectory: downloadsDir);

        var edgeProfile = await profiles.CreateAsync(new Profile
        {
            Name = "Cached Installer Edge",
            BrowserEngine = BrowserEngineType.Edge,
            UserDataDir = storage.GetUserDataDirectory(Guid.NewGuid(), BrowserEngineType.Edge),
        });

        var reused = await service.EnsureReadyAsync(edgeProfile);
        Assert.False(reused.Success);
        Assert.True(reused.RequiresManualInstall);
        Assert.Equal(cachedPath, reused.DownloadedFilePath);
        Assert.Contains("đã có sẵn", reused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, counterHandler.CallCount);

        // 2. HTTP 404 on PortableArchive produces clear Vietnamese message mentioning HTTP 404.
        var portablePrefix = $"dependencies.portablechromium.{rid}";
        await settings.SetAsync($"{portablePrefix}.url", "https://mirror.local/missing-core.tar.xz");
        await settings.SetAsync($"{portablePrefix}.format", "TarXz");
        await settings.SetAsync($"{portablePrefix}.kind", "PortableArchive");

        var portableProfile = await profiles.CreateAsync(new Profile
        {
            Name = "Missing 404 Portable",
            BrowserEngine = BrowserEngineType.PortableChromium,
            UserDataDir = storage.GetUserDataDirectory(Guid.NewGuid(), BrowserEngineType.PortableChromium),
        });

        var notFound = await service.EnsureReadyAsync(portableProfile);
        Assert.False(notFound.Success);
        Assert.Contains("HTTP 404", notFound.Message, StringComparison.Ordinal);
        Assert.Equal(1, counterHandler.CallCount);

        connFactory.ClearPools();
    }

    [Fact]
    public async Task CocCoc_Edge_Brave_OnLinux_AreSupportedPortablePackages_AndParsersAndErrorGuardsWork()
    {
        var dbPath = Path.Combine(_tempRoot, "linux-all.db");
        var coresDir = Path.Combine(_tempRoot, "cores-all");
        var profilesDir = Path.Combine(_tempRoot, "profiles-all");
        var downloadsDir = Path.Combine(_tempRoot, "downloads-all");
        Directory.CreateDirectory(coresDir);
        Directory.CreateDirectory(profilesDir);

        var connFactory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        await new DatabaseMigrator(connFactory).InitializeAsync();

        var settings = new SqliteAppSettingsRepository(connFactory);
        var cores = new SqliteBrowserCoreRepository(connFactory);
        var profiles = new SqliteProfileRepository(connFactory);
        var extensions = new SqliteExtensionRepository(connFactory);
        var storage = new ProfileStorageService(new ProfileStorageOptions(profilesDir), profiles, extensions);
        var catalog = new DefaultBrowserDependencyCatalog(settings);
        using var http = new HttpClient(new CountingStatusHandler(HttpStatusCode.NotFound));
        var coreManager = new CoreManager(new CoreManagerOptions(coresDir), cores, http);

        // 1. All three engines now have Linux portable packages in the catalog.
        var brave = await catalog.ResolveAsync(BrowserEngineType.Brave, "linux-x64");
        Assert.NotNull(brave);
        Assert.Equal(BrowserDependencyPackageKind.PortableArchive, brave!.PackageKind);
        Assert.Equal(CoreArchiveFormat.Zip, brave.ArchiveFormat);
        Assert.EndsWith(".zip", brave.DownloadUrl, StringComparison.OrdinalIgnoreCase);

        var edge = await catalog.ResolveAsync(BrowserEngineType.Edge, "linux-x64");
        Assert.NotNull(edge);
        Assert.Equal(BrowserDependencyPackageKind.PortableArchive, edge!.PackageKind);
        Assert.Equal(CoreArchiveFormat.Deb, edge.ArchiveFormat);
        Assert.EndsWith(".deb", edge.DownloadUrl, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("opt/microsoft/msedge/msedge", edge.RelativeExecutablePath);

        var cocCoc = await catalog.ResolveAsync(BrowserEngineType.CocCoc, "linux-x64");
        Assert.NotNull(cocCoc);
        Assert.Equal(BrowserDependencyPackageKind.PortableArchive, cocCoc!.PackageKind);
        Assert.Equal(CoreArchiveFormat.Deb, cocCoc.ArchiveFormat);
        Assert.EndsWith(".deb", cocCoc.DownloadUrl, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("opt/coccoc/browser/coccoc-browser", cocCoc.RelativeExecutablePath);

        // 2. Dynamic fallback parsers work offline.
        const string edgeIndex = """
            Package: microsoft-edge-beta
            Version: 156.0.0.1-1
            Filename: pool/main/m/microsoft-edge-beta/microsoft-edge-beta_156.0.0.1-1_amd64.deb

            Package: microsoft-edge-stable
            Version: 155.0.4283.62-1
            Filename: pool/main/m/microsoft-edge-stable/microsoft-edge-stable_155.0.4283.62-1_amd64.deb
            """;
        var parsedEdge = BrowserDependencyService.ParseEdgePackagesIndex(edge, edgeIndex);
        Assert.NotNull(parsedEdge);
        Assert.Equal("155.0.4283.62-1", parsedEdge!.Version);
        Assert.Equal("https://packages.microsoft.com/repos/edge/pool/main/m/microsoft-edge-stable/microsoft-edge-stable_155.0.4283.62-1_amd64.deb", parsedEdge.DownloadUrl);

        const string cocCocHtml = """
            <a href="coccoc-browser-stable_154.0.8037.106-1_amd64.deb">old</a>
            <a href="coccoc-browser-stable_156.0.8078.102-1_amd64.deb">new</a>
            """;
        var parsedCocCoc = BrowserDependencyService.ParseCocCocPoolIndex(cocCoc, cocCocHtml);
        Assert.NotNull(parsedCocCoc);
        Assert.Equal("156.0.8078.102-1", parsedCocCoc!.Version);
        Assert.Equal("https://browser-linux.coccoc.com/deb/pool/main/coccoc-browser-stable_156.0.8078.102-1_amd64.deb", parsedCocCoc.DownloadUrl);

        // 3. On Linux, IsEngineReadyAsync marks CocCoc as downloadable (RequiresDownload = true).
        var service = new BrowserDependencyService(catalog, coreManager, new NoOpDetector(), cores, storage, http, downloadsDirectory: downloadsDir);
        var cocCocStatus = await service.IsEngineReadyAsync(BrowserEngineType.CocCoc);
        Assert.False(cocCocStatus.IsReady);
        Assert.True(cocCocStatus.RequiresDownload);

        // 4. Unexpected exception thrown by catalog must never escape EnsureReadyAsync or IsEngineReadyAsync.
        var cocCocProfile = await profiles.CreateAsync(new Profile
        {
            Name = "CocCoc Linux",
            BrowserEngine = BrowserEngineType.CocCoc,
            UserDataDir = storage.GetUserDataDirectory(Guid.NewGuid(), BrowserEngineType.CocCoc),
        });
        var throwingService = new BrowserDependencyService(new ThrowingCatalog(), coreManager, new NoOpDetector(), cores, storage, http, downloadsDirectory: downloadsDir);
        var errStatus = await throwingService.IsEngineReadyAsync(BrowserEngineType.CocCoc);
        Assert.False(errStatus.IsReady);
        Assert.False(errStatus.RequiresDownload);
        Assert.Contains("simulated catalog crash", errStatus.Message, StringComparison.Ordinal);

        var errEnsure = await throwingService.EnsureReadyAsync(cocCocProfile);
        Assert.False(errEnsure.Success);
        Assert.False(errEnsure.Status.IsReady);
        Assert.Contains("simulated catalog crash", errEnsure.Message, StringComparison.Ordinal);

        connFactory.ClearPools();
    }

    private sealed class ThrowingCatalog : IBrowserDependencyCatalog
    {
        public string GetCurrentRuntimeId() => "linux-x64";

        public Task<BrowserDependencyEntry?> ResolveAsync(BrowserEngineType engineType, string? runtimeId = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("simulated catalog crash");

        public Task<IReadOnlyList<BrowserDependencyEntry>> GetAllEntriesAsync(string? runtimeId = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("simulated catalog crash");
    }

    private sealed class CountingStatusHandler(HttpStatusCode statusCode) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new HttpResponseMessage(statusCode));
        }
    }

    private static byte[] CreateTinyCoreZip(string entryName, string content)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry(entryName);
            using var s = entry.Open();
            s.Write(Encoding.UTF8.GetBytes(content));
        }

        return ms.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    private sealed class SyncProgress(Action<BrowserDependencyProgress> handler) : IProgress<BrowserDependencyProgress>
    {
        public void Report(BrowserDependencyProgress value) => handler(value);
    }

    private sealed class MockHttpHandler(byte[] payload) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            };
            resp.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(resp);
        }
    }

    private sealed class NoOpDetector : IBrowserDetector
    {
        public Task<IReadOnlyList<BrowserDetectionResult>> DetectAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BrowserDetectionResult>>([]);
        public Task<BrowserDetectionResult> DetectAsync(BrowserEngineType engineType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BrowserDetectionResult> SetManualPathAsync(BrowserEngineType engineType, string executablePath, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ClearManualPathAsync(BrowserEngineType engineType, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<BrowserCore>> SyncSystemBrowsersAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BrowserCore>>([]);
    }
}
