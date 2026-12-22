using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using ManagerProfile.Core.Enums;
using ManagerProfile.Infrastructure.CloudSync;

namespace ManagerProfile.Infra.Tests;

public sealed class ProfileArchiveServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mp-archive-test-{Guid.NewGuid():N}");
    private readonly ProfileArchiveService _service = new();

    public ProfileArchiveServiceTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task ArchiveAndExtract_ExcludesCachesAndLocks_ReducesSizeAtLeast70Percent_AndRestoresIntact()
    {
        var profileId = Guid.NewGuid();
        var sourceDir = Path.Combine(_tempRoot, "source");
        var restoreDir = Path.Combine(_tempRoot, "restored");
        var archivePath = Path.Combine(_tempRoot, "profile.tar.gz");

        // Important user state that MUST be preserved.
        WriteFile(sourceDir, "Default/Cookies", "cookie-db-content-12345");
        WriteFile(sourceDir, "Default/Bookmarks", "{\"roots\":{\"bookmark_bar\":{\"children\":[]}}}");
        WriteFile(sourceDir, "Default/Preferences", "{\"profile\":{\"name\":\"Work\"}}");
        WriteFile(sourceDir, "ManagerProfile/cookies.json", "[{\"name\":\"sid\",\"value\":\"abc\"}]");
        WriteFile(sourceDir, "Default/Service Worker/ScriptCache/main.js", "console.log('kept');");

        // Heavy pseudo-random cache blobs across EVERY excluded directory so total reduction is >= 70% even without compression.
        var rng = new Random(42);
        WriteRandomBytes(sourceDir, "Default/Cache/Cache_Data/f_0001", 256 * 1024, rng);
        WriteRandomBytes(sourceDir, "Default/Code Cache/js/chunk_01", 256 * 1024, rng);
        WriteRandomBytes(sourceDir, "Default/GPUCache/data_0", 256 * 1024, rng);
        WriteRandomBytes(sourceDir, "GrShaderCache/shader_0", 128 * 1024, rng);
        WriteRandomBytes(sourceDir, "Default/DawnCache/dawn_0", 128 * 1024, rng);
        WriteRandomBytes(sourceDir, "ShaderCache/gpu_0", 128 * 1024, rng);
        WriteRandomBytes(sourceDir, "Crashpad/dump_0.dmp", 128 * 1024, rng);
        WriteRandomBytes(sourceDir, "Default/Service Worker/CacheStorage/hash1/body", 256 * 1024, rng);

        // Lock files (including dangling symlink on Linux/macOS).
        WriteFile(sourceDir, "SingletonSocket", "sock");
        WriteFile(sourceDir, "SingletonCookie", "cookie");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(sourceDir, "SingletonLock"), "nonexistent-host-99999");
        }
        else
        {
            WriteFile(sourceDir, "SingletonLock", "lock");
        }

        var result = await _service.ArchiveProfileAsync(
            profileId,
            BrowserEngineType.Chrome,
            sourceDir,
            archivePath,
            "workstation-a",
            CoreArchiveFormat.TarGz);

        Assert.True(File.Exists(archivePath));
        Assert.Equal(profileId, result.Manifest.ProfileId);
        Assert.Equal(BrowserEngineType.Chrome, result.Manifest.BrowserEngineType);
        Assert.Equal("workstation-a", result.Manifest.MachineId);
        Assert.Equal(5, result.Manifest.FileCount);
        Assert.True(result.SavingsPercent >= 70.0, $"Expected >= 70% savings, got {result.SavingsPercent:0.00}%");
        Assert.Equal(64, result.ArchiveSha256.Length);
        Assert.Equal(64, result.Manifest.Sha256.Length);

        // Extract safely into fresh destination.
        var manifest = await _service.ExtractArchiveAsync(
            archivePath,
            CoreArchiveFormat.TarGz,
            restoreDir,
            expectedProfileId: profileId,
            expectedEngineType: BrowserEngineType.Chrome,
            expectedArchiveSha256: result.ArchiveSha256);

        Assert.NotNull(manifest);
        Assert.Equal(profileId, manifest.ProfileId);
        Assert.Equal("cookie-db-content-12345", await File.ReadAllTextAsync(Path.Combine(restoreDir, "Default", "Cookies")));
        Assert.Equal("console.log('kept');", await File.ReadAllTextAsync(Path.Combine(restoreDir, "Default", "Service Worker", "ScriptCache", "main.js")));
        Assert.False(File.Exists(Path.Combine(restoreDir, ".managerprofile-manifest.json")));

        // Verify none of the excluded directories or lock files came back.
        Assert.False(Directory.Exists(Path.Combine(restoreDir, "Default", "Cache")));
        Assert.False(Directory.Exists(Path.Combine(restoreDir, "Default", "Code Cache")));
        Assert.False(Directory.Exists(Path.Combine(restoreDir, "Default", "GPUCache")));
        Assert.False(Directory.Exists(Path.Combine(restoreDir, "GrShaderCache")));
        Assert.False(Directory.Exists(Path.Combine(restoreDir, "Default", "DawnCache")));
        Assert.False(Directory.Exists(Path.Combine(restoreDir, "ShaderCache")));
        Assert.False(Directory.Exists(Path.Combine(restoreDir, "Crashpad")));
        Assert.False(Directory.Exists(Path.Combine(restoreDir, "Default", "Service Worker", "CacheStorage")));
        Assert.False(File.Exists(Path.Combine(restoreDir, "SingletonLock")));
        Assert.False(File.Exists(Path.Combine(restoreDir, "SingletonSocket")));
        Assert.False(File.Exists(Path.Combine(restoreDir, "SingletonCookie")));
    }

    [Fact]
    public async Task ExtractArchive_BlocksTarSlip_ZipSlip_AbsolutePath_Symlink_AndSha256Mismatch()
    {
        var destDir = Path.Combine(_tempRoot, "safe-dest");
        WriteFile(destDir, "Default/Cookies", "keep-me");
        var escapeTarget = Path.Combine(_tempRoot, "escaped.txt");

        // 1. Tar-Slip
        var tarSlip = Path.Combine(_tempRoot, "tarslip.tar.gz");
        await CreateSingleTarGzAsync(tarSlip, "../escaped.txt", "pwned");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _service.ExtractArchiveAsync(tarSlip, CoreArchiveFormat.TarGz, destDir));
        Assert.False(File.Exists(escapeTarget));

        // 2. Tar absolute path
        var tarAbs = Path.Combine(_tempRoot, "tarabs.tar.gz");
        await CreateSingleTarGzAsync(tarAbs, "/etc/evil.txt", "pwned");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _service.ExtractArchiveAsync(tarAbs, CoreArchiveFormat.TarGz, destDir));

        // 3. Tar symlink entry
        var tarSym = Path.Combine(_tempRoot, "tarsym.tar.gz");
        await using (var fs = File.Create(tarSym))
        await using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
        await using (var tw = new TarWriter(gz, TarEntryFormat.Pax))
        {
            await tw.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, "link") { LinkName = "../escaped.txt" });
        }
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _service.ExtractArchiveAsync(tarSym, CoreArchiveFormat.TarGz, destDir));

        // 4. Zip-Slip
        var zipSlip = Path.Combine(_tempRoot, "zipslip.zip");
        using (var fs = File.Create(zipSlip))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("../escaped.txt");
            await using var s = entry.Open();
            await s.WriteAsync(Encoding.UTF8.GetBytes("pwned"));
        }
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _service.ExtractArchiveAsync(zipSlip, CoreArchiveFormat.Zip, destDir));
        Assert.False(File.Exists(escapeTarget));

        // 5. SHA-256 mismatch leaves existing directory intact
        var validZip = Path.Combine(_tempRoot, "valid.zip");
        var sourceDir = Path.Combine(_tempRoot, "zip-src");
        WriteFile(sourceDir, "Default/Cookies", "new-content");
        await _service.ArchiveProfileAsync(Guid.NewGuid(), BrowserEngineType.Edge, sourceDir, validZip, "pc-1", CoreArchiveFormat.Zip);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _service.ExtractArchiveAsync(validZip, CoreArchiveFormat.Zip, destDir, expectedArchiveSha256: new string('0', 64)));
        Assert.Equal("keep-me", await File.ReadAllTextAsync(Path.Combine(destDir, "Default", "Cookies")));
    }

    private static async Task CreateSingleTarGzAsync(string archivePath, string entryName, string content)
    {
        await using var fs = File.Create(archivePath);
        await using var gz = new GZipStream(fs, CompressionLevel.Fastest);
        await using var tw = new TarWriter(gz, TarEntryFormat.Pax);
        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes(content));
        await tw.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, entryName) { DataStream = ms });
    }

    private static void WriteFile(string root, string rel, string content)
    {
        var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private static void WriteRandomBytes(string root, string rel, int size, Random rng)
    {
        var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var buf = new byte[size];
        rng.NextBytes(buf);
        File.WriteAllBytes(full, buf);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
