using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Storage;
using ManagerProfile.Platform.Browsers;

namespace ManagerProfile.Infrastructure.CloudSync;

public sealed class ProfileArchiveService : IProfileArchiveService
{
    private const int UnixFileTypeMask = 0xF000;
    private const int UnixSymlinkType = 0xA000;
    private const int MaxManifestBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly IFileSystemProbe _fileSystemProbe;
    private readonly Func<DateTimeOffset> _utcNow;

    public ProfileArchiveService(
        IFileSystemProbe? fileSystemProbe = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _fileSystemProbe = fileSystemProbe ?? new SystemFileSystemProbe();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<ProfileArchiveResult> ArchiveProfileAsync(
        Guid profileId,
        BrowserEngineType engineType,
        string sourceUserDataDir,
        string outputArchivePath,
        string machineId,
        CoreArchiveFormat format = CoreArchiveFormat.TarGz,
        CancellationToken cancellationToken = default)
    {
        if (profileId == Guid.Empty)
        {
            throw new ArgumentException("ProfileId cannot be empty.", nameof(profileId));
        }

        if (!Enum.IsDefined(engineType))
        {
            throw new ArgumentOutOfRangeException(nameof(engineType), engineType, "Unsupported browser engine type.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(sourceUserDataDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputArchivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(machineId);

        if (format is not (CoreArchiveFormat.TarGz or CoreArchiveFormat.Zip))
        {
            throw new NotSupportedException($"Profile archive format '{format}' is not supported. Use TarGz or Zip.");
        }

        var fullSource = Path.GetFullPath(sourceUserDataDir);
        if (!Directory.Exists(fullSource))
        {
            throw new DirectoryNotFoundException($"Profile user-data-dir does not exist: '{fullSource}'.");
        }

        var fullOutput = Path.GetFullPath(outputArchivePath);
        var outputParent = Path.GetDirectoryName(fullOutput);
        if (!string.IsNullOrEmpty(outputParent))
        {
            Directory.CreateDirectory(outputParent);
        }

        long originalSizeBytes = 0;
        var excludedEntriesCount = 0;
        var includedFiles = new List<(string RelativePath, string FullPath, string Sha256)>();

        CollectFiles(
            fullSource,
            fullSource,
            includedFiles,
            ref originalSizeBytes,
            ref excludedEntriesCount,
            cancellationToken);

        // Compute deterministic content SHA-256 across included files.
        includedFiles.Sort((a, b) => string.CompareOrdinal(a.RelativePath, b.RelativePath));
        foreach (var idx in Enumerable.Range(0, includedFiles.Count))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = includedFiles[idx];
            var hash = await ComputeFileSha256Async(item.FullPath, cancellationToken).ConfigureAwait(false);
            includedFiles[idx] = (item.RelativePath, item.FullPath, hash);
        }

        var contentSha256 = ComputeContentManifestHash(includedFiles);
        var manifest = new ProfileArchiveManifest(
            ProfileId: profileId,
            BrowserEngineType: engineType,
            SyncedAtUtc: _utcNow(),
            MachineId: machineId.Trim(),
            Sha256: contentSha256,
            ArchiveFormat: format,
            OriginalSizeBytes: originalSizeBytes,
            FileCount: includedFiles.Count,
            ExcludedEntriesCount: excludedEntriesCount);

        var tempArchivePath = $"{fullOutput}.tmp-{Guid.NewGuid():N}";
        try
        {
            if (format == CoreArchiveFormat.TarGz)
            {
                await WriteTarGzAsync(tempArchivePath, includedFiles, manifest, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await WriteZipAsync(tempArchivePath, includedFiles, manifest, cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempArchivePath, fullOutput, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempArchivePath);
            throw;
        }

        var archiveInfo = new FileInfo(fullOutput);
        var archiveSha256 = await ComputeFileSha256Async(fullOutput, cancellationToken).ConfigureAwait(false);
        var savingsPercent = originalSizeBytes > 0
            ? Math.Max(0d, (originalSizeBytes - archiveInfo.Length) * 100d / originalSizeBytes)
            : 0d;

        return new ProfileArchiveResult(
            ArchivePath: fullOutput,
            ArchiveSha256: archiveSha256,
            ArchiveSizeBytes: archiveInfo.Length,
            OriginalSizeBytes: originalSizeBytes,
            SavingsPercent: Math.Round(savingsPercent, 2),
            Manifest: manifest);
    }

    public async Task<ProfileArchiveManifest?> ExtractArchiveAsync(
        string archivePath,
        CoreArchiveFormat format,
        string destinationUserDataDir,
        Guid? expectedProfileId = null,
        BrowserEngineType? expectedEngineType = null,
        string? expectedArchiveSha256 = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationUserDataDir);

        var fullArchive = Path.GetFullPath(archivePath);
        if (!File.Exists(fullArchive))
        {
            throw new FileNotFoundException($"Archive file not found: '{fullArchive}'.", fullArchive);
        }

        if (format is not (CoreArchiveFormat.TarGz or CoreArchiveFormat.Zip))
        {
            throw new NotSupportedException($"Profile archive format '{format}' is not supported. Use TarGz or Zip.");
        }

        if (!string.IsNullOrWhiteSpace(expectedArchiveSha256))
        {
            var normalizedExpected = CorePathSafety.NormalizeSha256(expectedArchiveSha256);
            var actualSha256 = await ComputeFileSha256Async(fullArchive, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(normalizedExpected, actualSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Archive SHA-256 mismatch: expected '{normalizedExpected}', actual '{actualSha256}'.");
            }
        }

        var fullDest = Path.GetFullPath(destinationUserDataDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parentDir = Path.GetDirectoryName(fullDest)
            ?? throw new InvalidOperationException($"Cannot determine parent directory for '{fullDest}'.");
        Directory.CreateDirectory(parentDir);

        var stagingDir = Path.Combine(parentDir, $".sync-stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        ProfileArchiveManifest? manifest;
        try
        {
            var extractedHashes = new List<(string RelativePath, string Sha256)>();

            if (format == CoreArchiveFormat.TarGz)
            {
                manifest = await ExtractTarGzAsync(fullArchive, stagingDir, extractedHashes, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                manifest = await ExtractZipAsync(fullArchive, stagingDir, extractedHashes, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (manifest is not null)
            {
                if (expectedProfileId.HasValue && manifest.ProfileId != expectedProfileId.Value)
                {
                    throw new InvalidDataException(
                        $"Archive profile ID mismatch: expected '{expectedProfileId.Value}', archive contains '{manifest.ProfileId}'.");
                }

                if (expectedEngineType.HasValue && manifest.BrowserEngineType != expectedEngineType.Value)
                {
                    throw new InvalidDataException(
                        $"Archive browser engine mismatch: expected '{expectedEngineType.Value}', archive contains '{manifest.BrowserEngineType}'.");
                }

                if (!string.IsNullOrWhiteSpace(manifest.Sha256))
                {
                    var normalizedManifestHash = CorePathSafety.NormalizeSha256(manifest.Sha256);
                    var actualContentHash = ComputeContentManifestHash(extractedHashes);
                    if (!string.Equals(normalizedManifestHash, actualContentHash, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            $"Archive content manifest SHA-256 mismatch: expected '{normalizedManifestHash}', actual '{actualContentHash}'.");
                    }
                }
            }

            SwapDirectoryAtomically(stagingDir, fullDest);
            return manifest;
        }
        catch
        {
            TryDeleteDirectory(stagingDir);
            throw;
        }
    }

    private static void CollectFiles(
        string rootDir,
        string currentDir,
        List<(string RelativePath, string FullPath, string Sha256)> includedFiles,
        ref long originalSizeBytes,
        ref int excludedEntriesCount,
        CancellationToken cancellationToken)
    {
        foreach (var entryPath in Directory.EnumerateFileSystemEntries(currentDir))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relPath = Path.GetRelativePath(rootDir, entryPath).Replace('\\', '/');
            var info = new FileInfo(entryPath);

            if (info.LinkTarget is not null)
            {
                // Always skip dangling/lock/external symlinks cleanly so archiving never throws.
                excludedEntriesCount++;
                continue;
            }

            var attrs = File.GetAttributes(entryPath);
            if ((attrs & FileAttributes.Directory) != 0)
            {
                if (ProfileArchiveExcludeRules.IsExcludedDirectory(relPath))
                {
                    originalSizeBytes += MeasureDirectoryBytes(entryPath, cancellationToken);
                    excludedEntriesCount++;
                    continue;
                }

                CollectFiles(rootDir, entryPath, includedFiles, ref originalSizeBytes, ref excludedEntriesCount, cancellationToken);
            }
            else
            {
                var length = info.Length;
                originalSizeBytes += length;

                if (ProfileArchiveExcludeRules.IsExcludedFile(relPath))
                {
                    excludedEntriesCount++;
                    continue;
                }

                includedFiles.Add((relPath, entryPath, string.Empty));
            }
        }
    }

    private static long MeasureDirectoryBytes(string directory, CancellationToken cancellationToken)
    {
        long total = 0;
        try
        {
            foreach (var entryPath in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var info = new FileInfo(entryPath);
                if (info.LinkTarget is not null)
                {
                    continue;
                }

                var attrs = File.GetAttributes(entryPath);
                if ((attrs & FileAttributes.Directory) != 0)
                {
                    total += MeasureDirectoryBytes(entryPath, cancellationToken);
                }
                else
                {
                    total += info.Length;
                }
            }
        }
        catch (IOException)
        {
            // Best-effort sizing for cache directories.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort sizing for cache directories.
        }

        return total;
    }

    private static async Task WriteTarGzAsync(
        string archivePath,
        IReadOnlyList<(string RelativePath, string FullPath, string Sha256)> files,
        ProfileArchiveManifest manifest,
        CancellationToken cancellationToken)
    {
        await using var fileStream = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await using var gzipStream = new GZipStream(fileStream, CompressionLevel.Optimal, leaveOpen: false);
        await using var writer = new TarWriter(gzipStream, TarEntryFormat.Pax, leaveOpen: false);

        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
        await using (var manifestStream = new MemoryStream(manifestBytes, writable: false))
        {
            var manifestEntry = new PaxTarEntry(TarEntryType.RegularFile, ProfileArchiveExcludeRules.ManifestEntryName)
            {
                DataStream = manifestStream,
                ModificationTime = manifest.SyncedAtUtc,
            };
            await writer.WriteEntryAsync(manifestEntry, cancellationToken).ConfigureAwait(false);
        }

        foreach (var item in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var sourceStream = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, useAsync: true);
            var entry = new PaxTarEntry(TarEntryType.RegularFile, item.RelativePath)
            {
                DataStream = sourceStream,
                ModificationTime = File.GetLastWriteTimeUtc(item.FullPath),
            };

            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    entry.Mode = File.GetUnixFileMode(item.FullPath);
                }
                catch
                {
                    // Ignore mode read failures on virtual filesystems.
                }
            }

            await writer.WriteEntryAsync(entry, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task WriteZipAsync(
        string archivePath,
        IReadOnlyList<(string RelativePath, string FullPath, string Sha256)> files,
        ProfileArchiveManifest manifest,
        CancellationToken cancellationToken)
    {
        await using var fileStream = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        using var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: false);

        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
        var manifestEntry = archive.CreateEntry(ProfileArchiveExcludeRules.ManifestEntryName, CompressionLevel.Optimal);
        await using (var manifestOut = manifestEntry.Open())
        {
            await manifestOut.WriteAsync(manifestBytes, cancellationToken).ConfigureAwait(false);
        }

        foreach (var item in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = archive.CreateEntry(item.RelativePath, CompressionLevel.Optimal);
            await using var sourceStream = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, useAsync: true);
            await using var entryOut = entry.Open();
            await sourceStream.CopyToAsync(entryOut, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<ProfileArchiveManifest?> ExtractTarGzAsync(
        string archivePath,
        string stagingDir,
        List<(string RelativePath, string Sha256)> extractedHashes,
        CancellationToken cancellationToken)
    {
        ProfileArchiveManifest? manifest = null;

        await using var fileStream = File.OpenRead(archivePath);
        await using var gzipStream = new GZipStream(fileStream, CompressionMode.Decompress);
        await using var reader = new TarReader(gzipStream, leaveOpen: true);

        TarEntry? entry;
        while ((entry = await reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false)) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var entryPath = NormalizeArchiveEntryPath(entry.Name);
            if (entryPath is "." or "")
            {
                continue;
            }

            if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
            {
                throw new InvalidDataException($"Profile archive contains a forbidden link entry: '{entry.Name}'.");
            }

            var targetPath = ResolveSafeTargetPath(stagingDir, entryPath);

            if (entry.EntryType == TarEntryType.Directory)
            {
                if (!ProfileArchiveExcludeRules.IsExcludedDirectory(entryPath))
                {
                    Directory.CreateDirectory(targetPath);
                }

                continue;
            }

            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
            {
                continue;
            }

            if (string.Equals(entryPath, ProfileArchiveExcludeRules.ManifestEntryName, StringComparison.OrdinalIgnoreCase))
            {
                manifest = await ReadManifestFromStreamAsync(entry.DataStream, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (ProfileArchiveExcludeRules.IsExcludedFile(entryPath))
            {
                continue;
            }

            var parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            if (entry.DataStream is not null)
            {
                var hash = await CopyAndHashAsync(entry.DataStream, targetPath, cancellationToken).ConfigureAwait(false);
                extractedHashes.Add((entryPath, hash));
            }
            else
            {
                await File.WriteAllBytesAsync(targetPath, [], cancellationToken).ConfigureAwait(false);
                extractedHashes.Add((entryPath, Convert.ToHexString(SHA256.HashData([])).ToLowerInvariant()));
            }

            var mode = (int)entry.Mode;
            if (mode != 0)
            {
                _fileSystemProbe.ApplyUnixPermissions(targetPath, mode);
            }
        }

        return manifest;
    }

    private async Task<ProfileArchiveManifest?> ExtractZipAsync(
        string archivePath,
        string stagingDir,
        List<(string RelativePath, string Sha256)> extractedHashes,
        CancellationToken cancellationToken)
    {
        ProfileArchiveManifest? manifest = null;

        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var entryPath = NormalizeArchiveEntryPath(entry.FullName);
            if (entryPath is "." or "")
            {
                continue;
            }

            var unixMode = (entry.ExternalAttributes >> 16) & 0xFFFF;
            if ((unixMode & UnixFileTypeMask) == UnixSymlinkType)
            {
                throw new InvalidDataException($"Profile archive contains a forbidden symlink entry: '{entry.FullName}'.");
            }

            var targetPath = ResolveSafeTargetPath(stagingDir, entryPath);

            if (string.IsNullOrEmpty(entry.Name) &&
                (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')))
            {
                if (!ProfileArchiveExcludeRules.IsExcludedDirectory(entryPath))
                {
                    Directory.CreateDirectory(targetPath);
                }

                continue;
            }

            if (string.Equals(entryPath, ProfileArchiveExcludeRules.ManifestEntryName, StringComparison.OrdinalIgnoreCase))
            {
                await using var entryStream = entry.Open();
                manifest = await ReadManifestFromStreamAsync(entryStream, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (ProfileArchiveExcludeRules.IsExcludedFile(entryPath))
            {
                continue;
            }

            var parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            await using (var entryStream = entry.Open())
            {
                var hash = await CopyAndHashAsync(entryStream, targetPath, cancellationToken).ConfigureAwait(false);
                extractedHashes.Add((entryPath, hash));
            }

            if (unixMode != 0)
            {
                _fileSystemProbe.ApplyUnixPermissions(targetPath, unixMode);
            }
        }

        return manifest;
    }

    private static async Task<ProfileArchiveManifest> ReadManifestFromStreamAsync(Stream? stream, CancellationToken cancellationToken)
    {
        if (stream is null)
        {
            throw new InvalidDataException("Profile archive manifest entry is empty.");
        }

        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > MaxManifestBytes)
            {
                throw new InvalidDataException("Profile archive manifest exceeds maximum allowed size.");
            }

            ms.Write(buffer, 0, read);
        }

        var manifest = JsonSerializer.Deserialize<ProfileArchiveManifest>(ms.ToArray(), JsonOptions);
        return manifest ?? throw new InvalidDataException("Profile archive manifest JSON is invalid.");
    }

    private static async Task<string> CopyAndHashAsync(Stream source, string destinationPath, CancellationToken cancellationToken)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var dest = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            hasher.AppendData(buffer, 0, read);
            await dest.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    private static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string ComputeContentManifestHash(IEnumerable<(string RelativePath, string FullPath, string Sha256)> items) =>
        ComputeContentManifestHash(items.Select(i => (i.RelativePath, i.Sha256)));

    private static string ComputeContentManifestHash(IEnumerable<(string RelativePath, string Sha256)> items)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var item in items.OrderBy(i => i.RelativePath, StringComparer.Ordinal))
        {
            var line = $"{item.RelativePath}:{item.Sha256.ToLowerInvariant()}\n";
            hasher.AppendData(Encoding.UTF8.GetBytes(line));
        }

        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    private static void SwapDirectoryAtomically(string stagingDir, string destinationDir)
    {
        string? backupDir = null;
        if (Directory.Exists(destinationDir))
        {
            backupDir = $"{destinationDir}.bak-{Guid.NewGuid():N}";
            Directory.Move(destinationDir, backupDir);
        }

        try
        {
            Directory.Move(stagingDir, destinationDir);
        }
        catch
        {
            if (backupDir is not null && Directory.Exists(backupDir) && !Directory.Exists(destinationDir))
            {
                try { Directory.Move(backupDir, destinationDir); } catch { }
            }

            throw;
        }

        if (backupDir is not null)
        {
            TryDeleteDirectory(backupDir);
        }
    }

    private static string NormalizeArchiveEntryPath(string rawEntryPath)
    {
        if (string.IsNullOrWhiteSpace(rawEntryPath) || rawEntryPath.Contains('\0'))
        {
            throw new InvalidDataException($"Archive contains an invalid entry path: '{rawEntryPath}'.");
        }

        var normalized = rawEntryPath.Replace('\\', '/');
        if (normalized.StartsWith('/') || HasWindowsDrivePrefix(normalized))
        {
            throw new InvalidDataException($"Archive entry uses an absolute path which is forbidden: '{rawEntryPath}'.");
        }

        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s == ".."))
        {
            throw new InvalidDataException($"Archive entry escapes extraction directory (path traversal detected): '{rawEntryPath}'.");
        }

        return string.Join('/', segments);
    }

    private static string ResolveSafeTargetPath(string stagingDir, string normalizedEntryPath)
    {
        var platformRelative = normalizedEntryPath.Replace('/', Path.DirectorySeparatorChar);
        var combined = Path.GetFullPath(Path.Combine(stagingDir, platformRelative));
        var fullDestinationDirectory = Path.GetFullPath(stagingDir + Path.DirectorySeparatorChar);
        var rootTrimmed = Path.GetFullPath(stagingDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!string.Equals(combined, rootTrimmed, StringComparison.Ordinal) &&
            !combined.StartsWith(fullDestinationDirectory, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Archive entry escapes extraction directory (path traversal detected): '{normalizedEntryPath}'.");
        }

        return combined;
    }

    private static bool HasWindowsDrivePrefix(string path) =>
        path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':';

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
