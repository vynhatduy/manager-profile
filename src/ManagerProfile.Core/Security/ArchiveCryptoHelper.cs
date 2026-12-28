using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ManagerProfile.Core.Security;

/// <summary>
/// Chunked AES-256-GCM envelope encryption for Cloud Sync archives using PBKDF2-SHA256 key derivation.
/// Header layout (40 bytes):
/// <c>MAGIC[8] ("MPENC01\0") | iterations[4 BE] | salt[16] | noncePrefix[8] | chunkSize[4 BE]</c>.
/// Each chunk uses a unique 12-byte nonce (<c>noncePrefix[8] || chunkIndex[4 BE]</c>) and authenticates
/// the magic header, chunk index, and final-chunk flag via AAD to prevent truncation or reordering.
/// </summary>
public static class ArchiveCryptoHelper
{
    public const int SaltSizeBytes = 16;
    public const int NonceSizeBytes = 12;
    public const int NoncePrefixBytes = 8;
    public const int TagSizeBytes = 16;
    public const int KeySizeBytes = 32;
    public const int DefaultIterations = 100_000;
    public const int DefaultChunkSize = 64 * 1024;
    private const int HeaderSizeBytes = 8 + 4 + SaltSizeBytes + NoncePrefixBytes + 4;
    private const int AadSizeBytes = 8 + 4 + 1;

    private static readonly byte[] MagicBytes = Encoding.ASCII.GetBytes("MPENC01\0");

    public static bool IsEncryptedFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        try
        {
            using var fs = File.OpenRead(filePath);
            if (fs.Length < MagicBytes.Length)
            {
                return false;
            }

            Span<byte> header = stackalloc byte[MagicBytes.Length];
            return fs.Read(header) == MagicBytes.Length && header.SequenceEqual(MagicBytes);
        }
        catch
        {
            return false;
        }
    }

    public static async Task EncryptFileAsync(
        string inputPath,
        string outputPath,
        string passphrase,
        int iterations = DefaultIterations,
        int chunkSize = DefaultChunkSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            throw new ArgumentException("Encryption passphrase cannot be empty.", nameof(passphrase));
        }

        if (iterations < 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(iterations), "PBKDF2 iterations must be at least 10,000.");
        }

        if (chunkSize is < 1024 or > 16 * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSize), "Chunk size must be between 1 KB and 16 MB.");
        }

        var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        var noncePrefix = RandomNumberGenerator.GetBytes(NoncePrefixBytes);
        var key = DeriveKey(passphrase, salt, iterations);

        var tempPath = $"{Path.GetFullPath(outputPath)}.enc-tmp-{Guid.NewGuid():N}";
        var parentDir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        try
        {
            using var aes = new AesGcm(key, TagSizeBytes);
            await using (var input = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read, chunkSize, useAsync: true))
            await using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, chunkSize, useAsync: true))
            {
                var header = new byte[HeaderSizeBytes];
                MagicBytes.CopyTo(header, 0);
                BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(8, 4), iterations);
                salt.CopyTo(header.AsSpan(12, SaltSizeBytes));
                noncePrefix.CopyTo(header.AsSpan(28, NoncePrefixBytes));
                BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(36, 4), chunkSize);
                await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);

                var plainBuf = new byte[chunkSize];
                var cipherBuf = new byte[chunkSize];
                var metaBuf = new byte[4 + 1 + TagSizeBytes];
                var nonce = new byte[NonceSizeBytes];
                var aad = new byte[AadSizeBytes];
                noncePrefix.CopyTo(nonce, 0);
                MagicBytes.CopyTo(aad, 0);

                uint chunkIndex = 0;
                var totalLength = input.Length;
                long totalRead = 0;

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var read = await ReadUpToAsync(input, plainBuf, cancellationToken).ConfigureAwait(false);
                    totalRead += read;
                    var isFinal = read < chunkSize || totalRead >= totalLength;

                    EncryptChunk(aes, nonce, plainBuf, cipherBuf, metaBuf, aad, read, chunkIndex, isFinal);

                    await output.WriteAsync(metaBuf, cancellationToken).ConfigureAwait(false);
                    if (read > 0)
                    {
                        await output.WriteAsync(cipherBuf.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    }

                    chunkIndex++;
                    if (isFinal)
                    {
                        break;
                    }
                }

                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static async Task DecryptFileAsync(
        string inputPath,
        string outputPath,
        string passphrase,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            throw new CryptographicException("Giải mã thất bại: chưa nhập Passphrase E2E.");
        }

        var fullOutput = Path.GetFullPath(outputPath);
        var tempPath = $"{fullOutput}.dec-tmp-{Guid.NewGuid():N}";
        var parentDir = Path.GetDirectoryName(fullOutput);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        byte[]? key = null;
        try
        {
            await using (var input = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read, DefaultChunkSize, useAsync: true))
            await using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, DefaultChunkSize, useAsync: true))
            {
                var header = new byte[HeaderSizeBytes];
                if (await ReadExactAsync(input, header, cancellationToken).ConfigureAwait(false) < HeaderSizeBytes ||
                    !header.AsSpan(0, MagicBytes.Length).SequenceEqual(MagicBytes))
                {
                    throw new CryptographicException("File mã hóa Cloud Sync không đúng định dạng (header không hợp lệ).");
                }

                var iterations = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(8, 4));
                var salt = header.AsSpan(12, SaltSizeBytes).ToArray();
                var noncePrefix = header.AsSpan(28, NoncePrefixBytes).ToArray();
                var chunkSize = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(36, 4));

                if (iterations is < 10_000 or > 10_000_000 || chunkSize is < 1024 or > 16 * 1024 * 1024)
                {
                    throw new CryptographicException("Thông số header mã hóa Cloud Sync không hợp lệ.");
                }

                key = DeriveKey(passphrase, salt, iterations);
                using var aes = new AesGcm(key, TagSizeBytes);

                var metaBuf = new byte[4 + 1 + TagSizeBytes];
                var cipherBuf = new byte[chunkSize];
                var plainBuf = new byte[chunkSize];
                var nonce = new byte[NonceSizeBytes];
                var aad = new byte[AadSizeBytes];
                noncePrefix.CopyTo(nonce, 0);
                MagicBytes.CopyTo(aad, 0);

                uint chunkIndex = 0;
                var sawFinal = false;

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var metaRead = await ReadExactAsync(input, metaBuf, cancellationToken).ConfigureAwait(false);
                    if (metaRead == 0)
                    {
                        break;
                    }

                    if (sawFinal || metaRead < metaBuf.Length)
                    {
                        throw new CryptographicException("Dữ liệu mã hóa Cloud Sync bị cắt cụt hoặc có dữ liệu dư thừa.");
                    }

                    var plainLen = BinaryPrimitives.ReadInt32BigEndian(metaBuf.AsSpan(0, 4));
                    var isFinal = metaBuf[4] == 1;
                    if (plainLen < 0 || plainLen > chunkSize || (metaBuf[4] != 0 && metaBuf[4] != 1))
                    {
                        throw new CryptographicException("Khối dữ liệu mã hóa Cloud Sync không hợp lệ.");
                    }

                    var cipherSlice = cipherBuf.AsMemory(0, plainLen);
                    if (plainLen > 0 && await ReadExactAsync(input, cipherSlice, cancellationToken).ConfigureAwait(false) < plainLen)
                    {
                        throw new CryptographicException("Dữ liệu mã hóa Cloud Sync bị thiếu bytes.");
                    }

                    BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(NoncePrefixBytes, 4), chunkIndex);
                    BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(8, 4), chunkIndex);
                    aad[12] = isFinal ? (byte)1 : (byte)0;

                    try
                    {
                        aes.Decrypt(
                            nonce,
                            cipherBuf.AsSpan(0, plainLen),
                            metaBuf.AsSpan(5, TagSizeBytes),
                            plainBuf.AsSpan(0, plainLen),
                            aad);
                    }
                    catch (AuthenticationTagMismatchException ex)
                    {
                        throw new CryptographicException(
                            "Giải mã bản sao lưu Cloud thất bại: sai passphrase E2E hoặc dữ liệu đã bị thay đổi.",
                            ex);
                    }

                    if (plainLen > 0)
                    {
                        await output.WriteAsync(plainBuf.AsMemory(0, plainLen), cancellationToken).ConfigureAwait(false);
                    }

                    chunkIndex++;
                    if (isFinal)
                    {
                        sawFinal = true;
                    }
                }

                if (!sawFinal)
                {
                    throw new CryptographicException("Dữ liệu mã hóa Cloud Sync thiếu khối kết thúc (có thể bị cắt cụt).");
                }

                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, fullOutput, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
        finally
        {
            if (key is not null)
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    private static void EncryptChunk(
        AesGcm aes,
        byte[] nonce,
        byte[] plainBuf,
        byte[] cipherBuf,
        byte[] metaBuf,
        byte[] aad,
        int read,
        uint chunkIndex,
        bool isFinal)
    {
        BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(NoncePrefixBytes, 4), chunkIndex);
        BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(8, 4), chunkIndex);
        aad[12] = isFinal ? (byte)1 : (byte)0;

        aes.Encrypt(
            nonce,
            plainBuf.AsSpan(0, read),
            cipherBuf.AsSpan(0, read),
            metaBuf.AsSpan(5, TagSizeBytes),
            aad);

        BinaryPrimitives.WriteInt32BigEndian(metaBuf.AsSpan(0, 4), read);
        metaBuf[4] = isFinal ? (byte)1 : (byte)0;
    }

    private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            KeySizeBytes);

    private static async Task<int> ReadUpToAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static async Task<int> ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[total..], ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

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
        }
    }
}
