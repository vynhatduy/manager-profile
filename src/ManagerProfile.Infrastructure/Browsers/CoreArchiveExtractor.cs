using System.Formats.Tar;
using System.IO.Compression;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Enums;
using ManagerProfile.Platform.Browsers;
using SharpCompress.Compressors.Xz;

namespace ManagerProfile.Infrastructure.Browsers;

public sealed class CoreArchiveExtractor
{
    private const int UnixFileTypeMask = 0xF000;
    private const int UnixSymlinkType = 0xA000;

    private readonly IFileSystemProbe _fileSystemProbe;

    public CoreArchiveExtractor(IFileSystemProbe? fileSystemProbe = null)
    {
        _fileSystemProbe = fileSystemProbe ?? new SystemFileSystemProbe();
    }

    public async Task<string> ExtractAsync(
        string archivePath,
        CoreArchiveFormat format,
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        var fullDestination = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(fullDestination);

        switch (format)
        {
            case CoreArchiveFormat.Zip:
                ExtractZip(archivePath, fullDestination, cancellationToken);
                break;
            case CoreArchiveFormat.TarGz:
                await ExtractTarGzAsync(archivePath, fullDestination, cancellationToken).ConfigureAwait(false);
                break;
            case CoreArchiveFormat.TarXz:
                await ExtractTarXzAsync(archivePath, fullDestination, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported archive format.");
        }

        return ResolveContentRoot(fullDestination);
    }

    private void ExtractZip(string archivePath, string destinationDirectory, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var entryPath = NormalizeArchiveEntryPath(entry.FullName);
            var targetPath = ResolveSafeTargetPath(destinationDirectory, entryPath);

            var unixMode = (entry.ExternalAttributes >> 16) & 0xFFFF;
            if ((unixMode & UnixFileTypeMask) == UnixSymlinkType)
            {
                throw new InvalidDataException($"Archive contains an unsupported symlink entry: '{entry.FullName}'.");
            }

            if (string.IsNullOrEmpty(entry.Name) &&
                (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')))
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            var parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            entry.ExtractToFile(targetPath, overwrite: true);

            if (unixMode != 0)
            {
                _fileSystemProbe.ApplyUnixPermissions(targetPath, unixMode);
            }
        }
    }

    private async Task ExtractTarGzAsync(string archivePath, string destinationDirectory, CancellationToken cancellationToken)
    {
        await using var fileStream = File.OpenRead(archivePath);
        await using var gzipStream = new GZipStream(fileStream, CompressionMode.Decompress);
        await ExtractTarStreamAsync(gzipStream, destinationDirectory, cancellationToken).ConfigureAwait(false);
    }

    private async Task ExtractTarXzAsync(string archivePath, string destinationDirectory, CancellationToken cancellationToken)
    {
        await using var fileStream = File.OpenRead(archivePath);
        using var xzStream = new XZStream(fileStream);
        await ExtractTarStreamAsync(xzStream, destinationDirectory, cancellationToken).ConfigureAwait(false);
    }

    private async Task ExtractTarStreamAsync(Stream tarStream, string destinationDirectory, CancellationToken cancellationToken)
    {
        await using var reader = new TarReader(tarStream, leaveOpen: true);
        TarEntry? entry;
        while ((entry = await reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false)) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var entryPath = NormalizeArchiveEntryPath(entry.Name);
            if (entryPath is "." or "")
            {
                continue;
            }

            var targetPath = ResolveSafeTargetPath(destinationDirectory, entryPath);

            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    Directory.CreateDirectory(targetPath);
                    break;

                case TarEntryType.RegularFile:
                case TarEntryType.V7RegularFile:
                    var parentDir = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(parentDir))
                    {
                        Directory.CreateDirectory(parentDir);
                    }

                    await entry.ExtractToFileAsync(targetPath, overwrite: true, cancellationToken).ConfigureAwait(false);
                    var mode = (int)entry.Mode;
                    if (mode != 0)
                    {
                        _fileSystemProbe.ApplyUnixPermissions(targetPath, mode);
                    }
                    break;

                case TarEntryType.SymbolicLink:
                    ValidateSafeLinkTarget(entry.LinkName, Path.GetDirectoryName(targetPath) ?? destinationDirectory, destinationDirectory, entry.Name);
                    var linkParent = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(linkParent))
                    {
                        Directory.CreateDirectory(linkParent);
                    }

                    if (File.Exists(targetPath) || Directory.Exists(targetPath))
                    {
                        File.Delete(targetPath);
                    }

                    File.CreateSymbolicLink(targetPath, entry.LinkName);
                    break;

                case TarEntryType.HardLink:
                    ValidateSafeLinkTarget(entry.LinkName, destinationDirectory, destinationDirectory, entry.Name);
                    var hardLinkSource = ResolveSafeTargetPath(destinationDirectory, NormalizeArchiveEntryPath(entry.LinkName));
                    if (!File.Exists(hardLinkSource))
                    {
                        throw new InvalidDataException($"Hard link target does not exist: '{entry.LinkName}' for entry '{entry.Name}'.");
                    }

                    var hardLinkParent = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(hardLinkParent))
                    {
                        Directory.CreateDirectory(hardLinkParent);
                    }

                    File.Copy(hardLinkSource, targetPath, overwrite: true);
                    break;

                default:
                    // Ignore non-payload metadata headers (e.g., GNU/PAX extended headers).
                    break;
            }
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

        return normalized;
    }

    private static string ResolveSafeTargetPath(string destinationDirectory, string normalizedEntryPath)
    {
        var platformRelative = normalizedEntryPath.Replace('/', Path.DirectorySeparatorChar);
        var combined = Path.GetFullPath(Path.Combine(destinationDirectory, platformRelative));
        var rootTrimmed = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!string.Equals(combined, rootTrimmed, StringComparison.Ordinal) &&
            !CorePathSafety.IsPathInsideDirectory(combined, rootTrimmed))
        {
            throw new InvalidDataException($"Archive entry escapes extraction directory (path traversal detected): '{normalizedEntryPath}'.");
        }

        return combined;
    }

    private static void ValidateSafeLinkTarget(string linkName, string baseDirectory, string rootDirectory, string entryName)
    {
        if (string.IsNullOrWhiteSpace(linkName) ||
            linkName.Contains('\0') ||
            linkName.StartsWith('/') ||
            linkName.StartsWith('\\') ||
            HasWindowsDrivePrefix(linkName))
        {
            throw new InvalidDataException($"Archive link target is forbidden for entry '{entryName}': '{linkName}'.");
        }

        var resolvedTarget = Path.GetFullPath(Path.Combine(baseDirectory, linkName.Replace('/', Path.DirectorySeparatorChar)));
        var rootTrimmed = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!CorePathSafety.IsPathInsideDirectory(resolvedTarget, rootTrimmed))
        {
            throw new InvalidDataException($"Archive link target escapes extraction directory for entry '{entryName}': '{linkName}'.");
        }
    }

    private static string ResolveContentRoot(string extractionDirectory)
    {
        var current = extractionDirectory;
        while (true)
        {
            var files = Directory.GetFiles(current);
            var directories = Directory.GetDirectories(current);
            if (files.Length == 0 && directories.Length == 1)
            {
                current = directories[0];
                continue;
            }

            return current;
        }
    }

    private static bool HasWindowsDrivePrefix(string value) =>
        value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':';
}
