using System.Diagnostics;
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
    private static readonly TimeSpan NativeExtractTimeout = TimeSpan.FromMinutes(3);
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
                if (!OperatingSystem.IsWindows() &&
                    await TryExtractWithNativeToolAsync(archivePath, CoreArchiveFormat.TarXz, fullDestination, cancellationToken)
                        .ConfigureAwait(false))
                {
                    break;
                }

                await ExtractTarXzAsync(archivePath, fullDestination, cancellationToken).ConfigureAwait(false);
                break;
            case CoreArchiveFormat.Deb:
                if (!OperatingSystem.IsWindows() &&
                    await TryExtractWithNativeToolAsync(archivePath, CoreArchiveFormat.Deb, fullDestination, cancellationToken)
                        .ConfigureAwait(false))
                {
                    return fullDestination;
                }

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

    private async Task<bool> TryExtractWithNativeToolAsync(
        string archivePath,
        CoreArchiveFormat format,
        string destinationDirectory,
        CancellationToken cancellationToken)
    {
        string? toolPath;
        string[] args;
        bool isDeb = format == CoreArchiveFormat.Deb;

        if (isDeb)
        {
            toolPath = FindExecutableOnPath("dpkg-deb");
            if (toolPath is null)
            {
                return false;
            }

            args = ["-x", archivePath, destinationDirectory];
        }
        else if (format == CoreArchiveFormat.TarXz)
        {
            toolPath = FindExecutableOnPath("tar");
            if (toolPath is null)
            {
                return false;
            }

            args = ["-xJf", archivePath, "-C", destinationDirectory];
        }
        else
        {
            return false;
        }

        // Verify basic magic header before invoking native tool so corrupt files fail cleanly.
        if (isDeb)
        {
            await using var fs = File.OpenRead(archivePath);
            var magic = new byte[8];
            if (await ReadExactAsync(fs, magic, cancellationToken).ConfigureAwait(false) < 8 ||
                !magic.AsSpan().SequenceEqual(DebianArMagic))
            {
                throw new InvalidDataException("Invalid Debian archive (.deb): missing '!<arch>\\n' header.");
            }
        }

        var psi = new ProcessStartInfo
        {
            FileName = toolPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start '{toolPath}'.");
        }
        catch (Exception)
        {
            // Native tool unavailable or cannot execute; fall back to managed SharpCompress.
            return false;
        }

        using (process)
        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeoutCts.CancelAfter(NativeExtractTimeout);
            var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                throw new TimeoutException($"Quá thời gian giải nén gói trình duyệt ({NativeExtractTimeout.TotalMinutes:0} phút) bằng '{Path.GetFileName(toolPath)}'.");
            }

            var stderr = (await stderrTask.ConfigureAwait(false)).Trim();
            _ = await stdoutTask.ConfigureAwait(false);

            if (process.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(stderr) ? $"mã thoát {process.ExitCode}" : stderr;
                // Let SharpCompress fallback handle non-standard archives only when tool reports missing codec;
                // otherwise surface clear extraction failure.
                if (stderr.Contains("cannot exec", StringComparison.OrdinalIgnoreCase) ||
                    stderr.Contains("not found", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                throw new InvalidDataException($"Giải nén bằng '{Path.GetFileName(toolPath)}' thất bại: {detail}");
            }
        }

        ValidateExtractedDirectorySafety(destinationDirectory, removeAbsoluteSymlinks: isDeb);
        return true;
    }

    private static string? FindExecutableOnPath(string fileName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static void ValidateExtractedDirectorySafety(string destinationDirectory, bool removeAbsoluteSymlinks)
    {
        var rootTrimmed = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var entries = Directory.EnumerateFileSystemEntries(rootTrimmed, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
        }).ToArray();

        foreach (var entryPath in entries)
        {
            var fullEntry = Path.GetFullPath(entryPath);
            if (!string.Equals(fullEntry, rootTrimmed, StringComparison.Ordinal) &&
                !CorePathSafety.IsPathInsideDirectory(fullEntry, rootTrimmed))
            {
                throw new InvalidDataException($"Extracted entry escapes destination directory: '{entryPath}'.");
            }

            FileSystemInfo info = Directory.Exists(fullEntry) ? new DirectoryInfo(fullEntry) : new FileInfo(fullEntry);
            var linkTarget = info.LinkTarget;
            if (string.IsNullOrEmpty(linkTarget))
            {
                continue;
            }

            if (linkTarget.Contains('\0'))
            {
                TryDeleteLink(fullEntry);
                throw new InvalidDataException($"Extracted symlink contains invalid null byte: '{entryPath}'.");
            }

            if (linkTarget.StartsWith('/') || linkTarget.StartsWith('\\') || HasWindowsDrivePrefix(linkTarget))
            {
                if (removeAbsoluteSymlinks)
                {
                    // Remove absolute Debian symlinks (e.g. /usr/bin/coccoc-browser -> /opt/coccoc/...) so the
                    // extracted folder remains 100% portable and never references host system paths.
                    TryDeleteLink(fullEntry);
                    continue;
                }

                TryDeleteLink(fullEntry);
                throw new InvalidDataException($"Archive link target is forbidden for entry '{entryPath}': '{linkTarget}'.");
            }

            var parentDir = Path.GetDirectoryName(fullEntry) ?? rootTrimmed;
            var resolvedTarget = Path.GetFullPath(Path.Combine(parentDir, linkTarget.Replace('/', Path.DirectorySeparatorChar)));
            if (!CorePathSafety.IsPathInsideDirectory(resolvedTarget, rootTrimmed))
            {
                TryDeleteLink(fullEntry);
                throw new InvalidDataException($"Archive link target escapes extraction directory for entry '{entryPath}': '{linkTarget}'.");
            }
        }
    }

    private static void TryDeleteLink(string path)
    {
        try
        {
            if (File.Exists(path) || new FileInfo(path).LinkTarget is not null)
            {
                File.Delete(path);
            }
            else if (Directory.Exists(path) || new DirectoryInfo(path).LinkTarget is not null)
            {
                Directory.Delete(path);
            }
        }
        catch
        {
        }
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
        var fullDestinationDirectory = Path.GetFullPath(destinationDirectory + Path.DirectorySeparatorChar);
        var rootTrimmed = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!string.Equals(combined, rootTrimmed, StringComparison.Ordinal) &&
            !combined.StartsWith(fullDestinationDirectory, StringComparison.Ordinal))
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
