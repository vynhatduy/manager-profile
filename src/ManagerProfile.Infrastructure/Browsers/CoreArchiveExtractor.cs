using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Enums;
using ManagerProfile.Platform.Browsers;
using SharpCompress.Common;
using SharpCompress.Compressors.Xz;

namespace ManagerProfile.Infrastructure.Browsers;

public sealed class CoreArchiveExtractor
{
    internal const long MinimumLzma2DictionaryLimitBytes = 256L * 1024 * 1024;
    private const int UnixFileTypeMask = 0xF000;
    private const int UnixSymlinkType = 0xA000;

    static CoreArchiveExtractor()
    {
        EnsureLzma2DictionaryLimit();
    }

    internal static void EnsureLzma2DictionaryLimit()
    {
        if (DictionarySizeLimits.Lzma2 < MinimumLzma2DictionaryLimitBytes)
        {
            DictionarySizeLimits.Lzma2 = MinimumLzma2DictionaryLimitBytes;
        }
    }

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
            case CoreArchiveFormat.Deb:
                await ExtractDebAsync(archivePath, fullDestination, cancellationToken).ConfigureAwait(false);
                // Debian packages always preserve root-relative layout (e.g. opt/coccoc/browser/coccoc-browser),
                // so never unwrap single-directory chains like ResolveContentRoot does for portable tar/zip archives.
                return fullDestination;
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
        EnsureLzma2DictionaryLimit();
        await using var fileStream = File.OpenRead(archivePath);
        using var xzStream = new XZStream(fileStream);
        await ExtractTarStreamAsync(xzStream, destinationDirectory, cancellationToken).ConfigureAwait(false);
    }

    private static readonly byte[] DebianArMagic = "!<arch>\n"u8.ToArray();

    private async Task ExtractDebAsync(string archivePath, string destinationDirectory, CancellationToken cancellationToken)
    {
        await using var fileStream = File.OpenRead(archivePath);
        var magicBuffer = new byte[8];
        if (await ReadExactAsync(fileStream, magicBuffer, cancellationToken).ConfigureAwait(false) < 8 ||
            !magicBuffer.AsSpan().SequenceEqual(DebianArMagic))
        {
            throw new InvalidDataException("Invalid Debian archive (.deb): missing '!<arch>\\n' header.");
        }

        var headerBuffer = new byte[60];
        var foundDataEntry = false;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var headerRead = await ReadExactAsync(fileStream, headerBuffer, cancellationToken).ConfigureAwait(false);
            if (headerRead == 0)
            {
                break;
            }

            if (headerRead < 60)
            {
                throw new InvalidDataException("Invalid Debian archive (.deb): truncated member header.");
            }

            if (headerBuffer[58] != (byte)'`' || headerBuffer[59] != (byte)'\n')
            {
                throw new InvalidDataException("Invalid Debian archive (.deb): invalid member header magic.");
            }

            var rawName = Encoding.ASCII.GetString(headerBuffer, 0, 16);
            var memberName = rawName.TrimEnd(' ', '/');
            var rawSize = Encoding.ASCII.GetString(headerBuffer, 48, 10).Trim();
            if (!long.TryParse(rawSize, NumberStyles.Integer, CultureInfo.InvariantCulture, out var memberSize) || memberSize < 0)
            {
                throw new InvalidDataException($"Invalid Debian archive (.deb): invalid size '{rawSize}' for member '{memberName}'.");
            }

            if (memberName is "data.tar.xz" or "data.tar.gz" or "data.tar.zst" or "data.tar")
            {
                foundDataEntry = true;
                await using var boundedStream = new BoundedReadStream(fileStream, memberSize);
                switch (memberName)
                {
                    case "data.tar.xz":
                        EnsureLzma2DictionaryLimit();
                        using (var xzStream = new XZStream(boundedStream))
                        {
                            await ExtractTarStreamAsync(xzStream, destinationDirectory, cancellationToken, skipInternalAbsoluteSymlinks: true)
                                .ConfigureAwait(false);
                        }
                        break;
                    case "data.tar.gz":
                        await using (var gzipStream = new GZipStream(boundedStream, CompressionMode.Decompress, leaveOpen: true))
                        {
                            await ExtractTarStreamAsync(gzipStream, destinationDirectory, cancellationToken, skipInternalAbsoluteSymlinks: true)
                                .ConfigureAwait(false);
                        }
                        break;
                    case "data.tar":
                        await ExtractTarStreamAsync(boundedStream, destinationDirectory, cancellationToken, skipInternalAbsoluteSymlinks: true)
                            .ConfigureAwait(false);
                        break;
                    case "data.tar.zst":
                        throw new NotSupportedException("Gói .deb nén bằng Zstandard (data.tar.zst) chưa được hỗ trợ trực tiếp trong bản này.");
                }

                break;
            }

            var skipBytes = memberSize + (memberSize & 1L);
            if (!fileStream.CanSeek)
            {
                throw new InvalidDataException("Debian archive stream must be seekable.");
            }

            var nextPos = fileStream.Position + skipBytes;
            if (nextPos > fileStream.Length)
            {
                throw new InvalidDataException($"Invalid Debian archive (.deb): member '{memberName}' exceeds archive length.");
            }

            fileStream.Seek(nextPos, SeekOrigin.Begin);
        }

        if (!foundDataEntry)
        {
            throw new InvalidDataException("Invalid Debian archive (.deb): missing data.tar.* payload.");
        }
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private sealed class BoundedReadStream(Stream inner, long maxLength) : Stream
    {
        private readonly long _maxLength = maxLength;
        private long _remaining = maxLength;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _maxLength;
        public override long Position
        {
            get => _maxLength - _remaining;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_remaining <= 0)
            {
                return 0;
            }

            var toRead = (int)Math.Min(count, _remaining);
            var read = inner.Read(buffer, offset, toRead);
            _remaining -= read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_remaining <= 0)
            {
                return 0;
            }

            var toRead = (int)Math.Min(buffer.Length, _remaining);
            var read = await inner.ReadAsync(buffer[..toRead], cancellationToken).ConfigureAwait(false);
            _remaining -= read;
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private async Task ExtractTarStreamAsync(
        Stream tarStream,
        string destinationDirectory,
        CancellationToken cancellationToken,
        bool skipInternalAbsoluteSymlinks = false)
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
                    if (skipInternalAbsoluteSymlinks &&
                        !string.IsNullOrWhiteSpace(entry.LinkName) &&
                        entry.LinkName.StartsWith('/') &&
                        !entry.LinkName.Contains('\0'))
                    {
                        // Real Debian packages frequently ship /usr/bin/<name> -> /opt/<vendor>/<exe>.
                        // Validate the mapped target stays inside extraction root and skip creating an
                        // absolute host symlink so extraction remains strictly portable and safe.
                        ResolveSafeTargetPath(destinationDirectory, entry.LinkName.TrimStart('/'));
                        break;
                    }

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
