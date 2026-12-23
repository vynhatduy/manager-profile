using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Browsers;

namespace ManagerProfile.Infra.Tests;

public sealed class CoreManagerTests : IAsyncLifetime
{
    // Valid 200-byte .tar.xz fixture containing "chromium-130/chrome" (mode 0755).
    private const string MinimalTarXzBase64 =
        "/Td6WFoAAATm1rRGAgAhARYAAAB0L+Wj4Cf/AIVdADGaCqu2glECdxJfJl1cnH3EMe2RotPPNk8R6HUrITGrMoqjJOMt/O457UJdpCFbw27dEIj/5wEg5nOFxYsj7hn3PvR39NxPn3KomAEkt3BeyuK7CMgwPlYXFBpjM7oMi3uavK/j7tFBLlyrx23CGqgMgLEUnPE+j6IASuKngeTGLqQO4gAAAAAAApNmMLREo2cAAaEBgFAAAK2nkK2xxGf7AgAAAAAEWVo=";

    private readonly SqliteTestDatabase _db = new();
    private string _coresDir = string.Empty;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _coresDir = Path.Combine(_db.TempDirectory, "cores");
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task InstallCoreAsync_Zip_VerifiesChecksum_UnwrapsRoot_SetsExecutable_AndSyncsDb()
    {
        var archive = CreateZip(("chromium-130/chrome", "#!/bin/sh\necho ok\n", UnixMode: 0b111_101_101));
        var sha256 = ComputeSha256Hex(archive);

        using var httpClient = CreateMockHttpClient("https://mock.local/chromium-130.zip", archive);
        var manager = new CoreManager(new CoreManagerOptions(_coresDir), _db.BrowserCores, httpClient);
        var progress = new SyncProgressCollector();

        var installed = await manager.InstallCoreAsync(new CorePackageDescriptor
        {
            Name = "Ungoogled Chromium",
            Version = "130.0.0",
            DownloadUrl = "https://mock.local/chromium-130.zip",
            ExpectedSha256 = "sha256:" + sha256.ToUpperInvariant(),
        }, progress);

        Assert.False(installed.IsSystemBrowser);
        Assert.True(installed.IsDefault);
        Assert.True(installed.IsInstalled);
        Assert.Equal(sha256, installed.ChecksumSha256);
        Assert.True(File.Exists(installed.ExecutablePath));
        Assert.Equal(Path.Combine(_coresDir, "portablechromium-130.0.0", "chrome"), installed.ExecutablePath);

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            var mode = File.GetUnixFileMode(installed.ExecutablePath);
            Assert.True((mode & UnixFileMode.UserExecute) != 0);
        }

        Assert.Contains(progress.Events, e => e.Stage == CoreDownloadStage.Downloading);
        Assert.Contains(progress.Events, e => e.Stage == CoreDownloadStage.VerifyingChecksum);
        Assert.Contains(progress.Events, e => e.Stage == CoreDownloadStage.Extracting);
        Assert.Contains(progress.Events, e => e.Stage == CoreDownloadStage.Completed);
        Assert.False(Directory.Exists(Path.Combine(_coresDir, ".tmp")));
        Assert.True(await manager.VerifyChecksumAsync(
            WriteTempFile("verify.bin", archive), sha256));
    }

    [Fact]
    public async Task InstallCoreAsync_TarGz_InstallsAndPersistsInSqlite()
    {
        var archive = CreateTarGz([("fp-chromium-131/chrome", "#!/bin/sh\necho 131\n", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute)]);
        var sha256 = ComputeSha256Hex(archive);

        using var httpClient = CreateMockHttpClient("https://mock.local/fp-131.tar.gz", archive);
        var manager = new CoreManager(new CoreManagerOptions(_coresDir), _db.BrowserCores, httpClient);

        var installed = await manager.InstallCoreAsync(new CorePackageDescriptor
        {
            Name = "Fingerprint Chromium",
            Version = "131.0.0",
            DownloadUrl = "https://mock.local/fp-131.tar.gz",
            ExpectedSha256 = sha256,
        });

        Assert.True(File.Exists(installed.ExecutablePath));
        Assert.Equal("131.0.0", (await _db.BrowserCores.GetByIdAsync(installed.Id))!.Version);
    }

    [Fact]
    public async Task InstallCoreAsync_TarXz_InstallsWithoutExternalXzTool()
    {
        var archive = Convert.FromBase64String(MinimalTarXzBase64);
        var sha256 = ComputeSha256Hex(archive);

        using var httpClient = CreateMockHttpClient("https://mock.local/chromium-130.tar.xz?sig=1", archive);
        var manager = new CoreManager(new CoreManagerOptions(_coresDir), _db.BrowserCores, httpClient);

        var installed = await manager.InstallCoreAsync(new CorePackageDescriptor
        {
            Name = "Portable Chromium XZ",
            Version = "130.0.6723.58",
            DownloadUrl = "https://mock.local/chromium-130.tar.xz?sig=1",
            ExpectedSha256 = sha256,
        });

        Assert.True(File.Exists(installed.ExecutablePath));
        var content = await File.ReadAllTextAsync(installed.ExecutablePath);
        Assert.Contains("130.0.6723.58", content);
        Assert.False(Directory.Exists(Path.Combine(_coresDir, ".tmp")));
    }

    [Fact]
    public async Task InstallCoreAsync_ChecksumMismatch_AbortsAndCleansUpTempAndDb()
    {
        var archive = CreateZip(("chrome", "data", 0b111_101_101));
        using var httpClient = CreateMockHttpClient("https://mock.local/bad.zip", archive);
        var manager = new CoreManager(new CoreManagerOptions(_coresDir), _db.BrowserCores, httpClient);

        await Assert.ThrowsAsync<InvalidDataException>(() => manager.InstallCoreAsync(new CorePackageDescriptor
        {
            Name = "Bad Core",
            Version = "130.0.0",
            DownloadUrl = "https://mock.local/bad.zip",
            ExpectedSha256 = new string('0', 64),
        }));

        Assert.Empty(await manager.ListInstalledCoresAsync());
        Assert.False(Directory.Exists(Path.Combine(_coresDir, "portablechromium-130.0.0")));
        Assert.False(Directory.Exists(Path.Combine(_coresDir, ".tmp")));
    }

    [Fact]
    public async Task InstallCoreAsync_HttpError_CleansUpTempDirectory()
    {
        using var httpClient = new HttpClient(new StubHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));
        var manager = new CoreManager(new CoreManagerOptions(_coresDir), _db.BrowserCores, httpClient);

        await Assert.ThrowsAsync<HttpRequestException>(() => manager.InstallCoreAsync(new CorePackageDescriptor
        {
            Name = "Missing Core",
            Version = "130.0.0",
            DownloadUrl = "https://mock.local/missing.zip",
        }));

        Assert.Empty(await manager.ListInstalledCoresAsync());
        Assert.False(Directory.Exists(Path.Combine(_coresDir, ".tmp")));
    }

    [Fact]
    public async Task InstallCoreAsync_RejectsZipSlip_TarSlip_AndEscapingSymlink()
    {
        var evilZip = CreateZip(("../../evil.txt", "pwned", 0));
        using (var client = CreateMockHttpClient("https://mock.local/evil.zip", evilZip))
        {
            var manager = new CoreManager(new CoreManagerOptions(_coresDir), _db.BrowserCores, client);
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.InstallCoreAsync(new CorePackageDescriptor
            {
                Name = "Evil Zip",
                Version = "1.0.0",
                DownloadUrl = "https://mock.local/evil.zip",
            }));
        }

        var evilTar = CreateTarGz([("../../evil.txt", "pwned", UnixFileMode.UserRead | UnixFileMode.UserWrite)]);
        using (var client = CreateMockHttpClient("https://mock.local/evil.tar.gz", evilTar))
        {
            var manager = new CoreManager(new CoreManagerOptions(_coresDir), _db.BrowserCores, client);
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.InstallCoreAsync(new CorePackageDescriptor
            {
                Name = "Evil Tar",
                Version = "1.0.1",
                DownloadUrl = "https://mock.local/evil.tar.gz",
            }));
        }

        var evilSymlinkTar = CreateTarGzWithSymlink("pkg/link", "../../etc/passwd");
        using (var client = CreateMockHttpClient("https://mock.local/symlink.tar.gz", evilSymlinkTar))
        {
            var manager = new CoreManager(new CoreManagerOptions(_coresDir), _db.BrowserCores, client);
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.InstallCoreAsync(new CorePackageDescriptor
            {
                Name = "Evil Symlink",
                Version = "1.0.2",
                DownloadUrl = "https://mock.local/symlink.tar.gz",
            }));
        }

        Assert.False(File.Exists(Path.Combine(_db.TempDirectory, "evil.txt")));
        Assert.Empty(await managerListCheck());

        Task<IReadOnlyList<BrowserCore>> managerListCheck() => _db.BrowserCores.GetAllAsync();
    }

    [Fact]
    public async Task MultipleVersions_DefaultSwitch_Overwrite_Reconcile_AndSafeUninstall()
    {
        var archive130 = CreateZip(("chrome", "v130", 0b111_101_101));
        var archive131 = CreateZip(("chrome", "v131", 0b111_101_101));

        using var httpClient = new HttpClient(new StubHttpHandler((req, _) =>
        {
            var bytes = req.RequestUri!.AbsolutePath.Contains("131", StringComparison.Ordinal) ? archive131 : archive130;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
            });
        }));

        var manager = new CoreManager(new CoreManagerOptions(_coresDir), _db.BrowserCores, httpClient);

        var c130 = await manager.InstallCoreAsync(new CorePackageDescriptor
        {
            Name = "Core 130",
            Version = "130.0.0",
            DownloadUrl = "https://mock.local/130.zip",
        });
        var c131 = await manager.InstallCoreAsync(new CorePackageDescriptor
        {
            Name = "Core 131",
            Version = "131.0.0",
            DownloadUrl = "https://mock.local/131.zip",
        });

        Assert.True(c130.IsDefault);
        Assert.False(c131.IsDefault);
        Assert.Equal(2, (await manager.ListInstalledCoresAsync()).Count);

        // Duplicate version refused when OverwriteExisting = false.
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.InstallCoreAsync(new CorePackageDescriptor
        {
            Name = "Core 130",
            Version = "130.0.0",
            DownloadUrl = "https://mock.local/130.zip",
        }));

        // OverwriteExisting replaces cleanly while keeping default.
        var overwritten = await manager.InstallCoreAsync(new CorePackageDescriptor
        {
            Name = "Core 130 Patched",
            Version = "130.0.0",
            DownloadUrl = "https://mock.local/130.zip",
            OverwriteExisting = true,
        });
        Assert.Equal(c130.Id, overwritten.Id);
        Assert.True(overwritten.IsDefault);
        Assert.Equal("Core 130 Patched", overwritten.Name);

        // Switch default to 131.
        Assert.True(await manager.SetDefaultCoreAsync(c131.Id));
        Assert.Equal(c131.Id, (await _db.BrowserCores.GetDefaultAsync(BrowserEngineType.PortableChromium))!.Id);

        // Reconcile marks externally deleted executable as IsInstalled = false.
        File.Delete(c130.ExecutablePath);
        Assert.Equal(1, await manager.ReconcileInstalledCoresAsync());
        Assert.False((await _db.BrowserCores.GetByIdAsync(c130.Id))!.IsInstalled);

        // Uninstall deletes files + DB row.
        Assert.True(await manager.UninstallCoreAsync(c130.Id, deleteFiles: true));
        Assert.False(Directory.Exists(c130.InstallDirectory));
        Assert.Null(await _db.BrowserCores.GetByIdAsync(c130.Id));

        // Refuse uninstalling system browser.
        var systemCore = await _db.BrowserCores.CreateAsync(new BrowserCore
        {
            Name = "System Chrome",
            EngineType = BrowserEngineType.Chrome,
            Version = "159.0",
            ExecutablePath = "/usr/bin/google-chrome",
            IsSystemBrowser = true,
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.UninstallCoreAsync(systemCore.Id));

        // Refuse deleting directory outside cores root.
        var outsideDir = Path.Combine(_db.TempDirectory, "outside-must-survive");
        Directory.CreateDirectory(outsideDir);
        var tampered = await _db.BrowserCores.CreateAsync(new BrowserCore
        {
            Name = "Tampered Core",
            EngineType = BrowserEngineType.PortableChromium,
            Version = "999.0.0",
            ExecutablePath = Path.Combine(outsideDir, "chrome"),
            InstallDirectory = outsideDir,
            IsSystemBrowser = false,
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.UninstallCoreAsync(tampered.Id, deleteFiles: true));
        Assert.True(Directory.Exists(outsideDir));
    }

    [Fact]
    public async Task CoreArchiveExtractor_DebArchive_ExtractsDataTarGz_SkipsInternalAbsoluteSymlink_AndBlocksTraversal()
    {
        var extractor = new CoreArchiveExtractor();

        // 1. Valid .deb containing debian-binary + control.tar.gz + data.tar.gz with internal absolute symlink & executable.
        var validDataTarGz = CreateTarGzWithSymlink(
            files: [("opt/coccoc/browser/coccoc-browser", "#!/bin/sh\necho coccoc\n", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute)],
            symlinks: [("usr/bin/coccoc-browser-stable", "/opt/coccoc/browser/coccoc-browser")]);
        var controlBytes = Encoding.UTF8.GetBytes("2.0\n");
        var debBytes = CreateArArchive(
            ("debian-binary", controlBytes),
            ("control.tar.gz", CreateTarGz([("control", "Package: coccoc-browser-stable\n", UnixFileMode.UserRead | UnixFileMode.UserWrite)])),
            ("data.tar.gz/", validDataTarGz));
        var debPath = WriteTempFile("coccoc.deb", debBytes);
        var destDir = Path.Combine(_db.TempDirectory, "deb-out");

        var root = await extractor.ExtractAsync(debPath, CoreArchiveFormat.Deb, destDir);
        var exePath = Path.Combine(root, "opt", "coccoc", "browser", "coccoc-browser");
        Assert.True(File.Exists(exePath));
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(exePath);
            Assert.True(mode.HasFlag(UnixFileMode.UserExecute));
        }

        // Internal absolute symlink must NOT be created pointing to host /opt/...
        Assert.False(File.Exists(Path.Combine(root, "usr", "bin", "coccoc-browser-stable")));

        // 2. Invalid magic header is rejected cleanly.
        var badMagicPath = WriteTempFile("bad.deb", Encoding.ASCII.GetBytes("NOT_AN_AR_ARCHIVE"));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            extractor.ExtractAsync(badMagicPath, CoreArchiveFormat.Deb, Path.Combine(_db.TempDirectory, "deb-bad")));

        // 3. Relative symlink escape inside data.tar.gz is strictly blocked.
        var evilDataTarGz = CreateTarGzWithSymlink(
            files: [],
            symlinks: [("opt/coccoc/evil", "../../../../etc/passwd")]);
        var evilDebPath = WriteTempFile("evil.deb", CreateArArchive(("data.tar.gz", evilDataTarGz)));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            extractor.ExtractAsync(evilDebPath, CoreArchiveFormat.Deb, Path.Combine(_db.TempDirectory, "deb-evil")));

        // 4. Format detector recognizes .deb extension.
        Assert.Equal(CoreArchiveFormat.Deb, CoreArchiveFormatDetector.Detect("https://example.com/pkg.deb?v=1"));
        Assert.Equal(".deb", CoreArchiveFormatDetector.GetFileExtension(CoreArchiveFormat.Deb));
    }

    [Fact]
    public void CoreArchiveExtractor_EnsuresLzma2DictionaryLimitAtLeast256MiB()
    {
        const long expectedMinBytes = 256L * 1024 * 1024;
        var original = SharpCompress.Common.DictionarySizeLimits.Lzma2;
        try
        {
            _ = new CoreArchiveExtractor();
            Assert.True(SharpCompress.Common.DictionarySizeLimits.Lzma2 >= expectedMinBytes);
            Assert.True(SharpCompress.Common.DictionarySizeLimits.Lzma2 > 67_108_865L);

            // Must raise if lowered below 256 MiB.
            SharpCompress.Common.DictionarySizeLimits.Lzma2 = 16L * 1024 * 1024;
            CoreArchiveExtractor.EnsureLzma2DictionaryLimit();
            Assert.Equal(expectedMinBytes, SharpCompress.Common.DictionarySizeLimits.Lzma2);

            // Must NOT lower if app already configured a larger limit.
            const long customHigher = 512L * 1024 * 1024;
            SharpCompress.Common.DictionarySizeLimits.Lzma2 = customHigher;
            CoreArchiveExtractor.EnsureLzma2DictionaryLimit();
            Assert.Equal(customHigher, SharpCompress.Common.DictionarySizeLimits.Lzma2);
        }
        finally
        {
            SharpCompress.Common.DictionarySizeLimits.Lzma2 = Math.Max(original, expectedMinBytes);
        }
    }

    [Fact]
    public async Task CoreManager_ReusesDownloadCache_RetainsOnExtractionError_AndRecoversOrphanDirectory()
    {
        var coresDir = Path.Combine(_db.TempDirectory, "cores-cache");
        var downloadsDir = Path.Combine(coresDir, ".downloads");
        Directory.CreateDirectory(downloadsDir);

        var httpCalls = 0;
        using var http = new HttpClient(new StubHttpHandler((_, _) =>
        {
            httpCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }));

        var manager = new CoreManager(new CoreManagerOptions(coresDir), _db.BrowserCores, http);

        // 1. Pre-seed corrupt cached zip -> extraction fails, cached file MUST be retained (never deleted before commit), 0 HTTP calls.
        var badCachePath = Path.Combine(downloadsDir, "coccoc-156.0.0.zip");
        await File.WriteAllBytesAsync(badCachePath, Encoding.UTF8.GetBytes("not a valid zip"));
        await Assert.ThrowsAnyAsync<Exception>(() => manager.InstallCoreAsync(new CorePackageDescriptor
        {
            Name = "Cốc Cốc",
            EngineType = BrowserEngineType.CocCoc,
            Version = "156.0.0",
            DownloadUrl = "https://mock.local/coccoc-156.0.0.zip",
            ArchiveFormat = CoreArchiveFormat.Zip,
            RelativeExecutablePath = "coccoc-browser",
        }));
        Assert.Equal(0, httpCalls);
        Assert.True(File.Exists(badCachePath));

        // 2. Replace with valid cached zip -> extracts, registers DB row, deletes cache file AFTER commit, still 0 HTTP calls!
        var goodZip = CreateZip(("coccoc-browser", "#!/bin/sh\necho ok\n", Convert.ToInt32("755", 8)));
        await File.WriteAllBytesAsync(badCachePath, goodZip);
        var installed = await manager.InstallCoreAsync(new CorePackageDescriptor
        {
            Name = "Cốc Cốc",
            EngineType = BrowserEngineType.CocCoc,
            Version = "156.0.0",
            DownloadUrl = "https://mock.local/coccoc-156.0.0.zip",
            ArchiveFormat = CoreArchiveFormat.Zip,
            RelativeExecutablePath = "coccoc-browser",
        });
        Assert.Equal(0, httpCalls);
        Assert.True(File.Exists(installed.ExecutablePath));
        Assert.False(File.Exists(badCachePath));

        // 3. Orphan directory recovery: delete DB row while leaving extracted files on disk -> recovers with 0 HTTP calls & no re-extract.
        await _db.BrowserCores.DeleteAsync(installed.Id);
        Assert.Null(await _db.BrowserCores.GetByIdAsync(installed.Id));

        var recovered = await manager.InstallCoreAsync(new CorePackageDescriptor
        {
            Name = "Cốc Cốc",
            EngineType = BrowserEngineType.CocCoc,
            Version = "156.0.0",
            DownloadUrl = "https://mock.local/coccoc-156.0.0.zip",
            ArchiveFormat = CoreArchiveFormat.Zip,
            RelativeExecutablePath = "coccoc-browser",
        });
        Assert.Equal(0, httpCalls);
        Assert.True(recovered.IsInstalled);
        Assert.Equal(installed.ExecutablePath, recovered.ExecutablePath);
    }

    private static byte[] CreateArArchive(params (string Name, byte[] Data)[] members)
    {
        using var ms = new MemoryStream();
        ms.Write("!<arch>\n"u8);
        foreach (var (name, data) in members)
        {
            var header = $"{name,-16}{"0",-12}{"0",-6}{"0",-6}{"100644",-8}{data.Length,-10}`\n";
            ms.Write(Encoding.ASCII.GetBytes(header));
            ms.Write(data);
            if ((data.Length & 1) == 1)
            {
                ms.WriteByte((byte)'\n');
            }
        }

        return ms.ToArray();
    }

    private static byte[] CreateTarGzWithSymlink(
        (string Name, string Content, UnixFileMode Mode)[] files,
        (string Name, string LinkTarget)[] symlinks)
    {
        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        using (var writer = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (name, content, mode) in files)
            {
                var bytes = Encoding.UTF8.GetBytes(content);
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(bytes),
                    Mode = mode,
                });
            }

            foreach (var (name, target) in symlinks)
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, name)
                {
                    LinkName = target,
                });
            }
        }

        return ms.ToArray();
    }

    private string WriteTempFile(string name, byte[] content)
    {
        var path = Path.Combine(_db.TempDirectory, name);
        Directory.CreateDirectory(_db.TempDirectory);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static string ComputeSha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static HttpClient CreateMockHttpClient(string expectedUrl, byte[] payload) =>
        new(new StubHttpHandler((request, _) =>
        {
            Assert.Equal(expectedUrl, request.RequestUri?.ToString());
            var content = new ByteArrayContent(payload);
            content.Headers.ContentLength = payload.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }));

    private static byte[] CreateZip(params (string Name, string Content, int UnixMode)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content, unixMode) in entries)
            {
                var entry = archive.CreateEntry(name);
                if (unixMode != 0)
                {
                    entry.ExternalAttributes = unixMode << 16;
                }

                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(content);
            }
        }

        return ms.ToArray();
    }

    private static byte[] CreateTarGz((string Name, string Content, UnixFileMode Mode)[] entries)
    {
        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        using (var writer = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (name, content, mode) in entries)
            {
                var bytes = Encoding.UTF8.GetBytes(content);
                var entry = new PaxTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(bytes),
                    Mode = mode,
                };
                writer.WriteEntry(entry);
            }
        }

        return ms.ToArray();
    }

    private static byte[] CreateTarGzWithSymlink(string linkName, string targetPath)
    {
        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        using (var writer = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            var entry = new PaxTarEntry(TarEntryType.SymbolicLink, linkName)
            {
                LinkName = targetPath,
            };
            writer.WriteEntry(entry);
        }

        return ms.ToArray();
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }

    private sealed class SyncProgressCollector : IProgress<CoreDownloadProgress>
    {
        public List<CoreDownloadProgress> Events { get; } = [];
        public void Report(CoreDownloadProgress value) => Events.Add(value);
    }
}
