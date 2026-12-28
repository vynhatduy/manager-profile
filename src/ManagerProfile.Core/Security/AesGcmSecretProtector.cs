using System.Security.Cryptography;
using System.Text;

namespace ManagerProfile.Core.Security;

/// <summary>
/// Pure .NET 8 BCL AES-256-GCM secret protector using a 256-bit local key file (<c>chmod 600</c> on POSIX).
/// Ciphertext format: <c>enc:v1:gcm:&lt;base64(nonce[12] || tag[16] || ciphertext)&gt;</c>.
/// </summary>
public sealed class AesGcmSecretProtector : ISecretProtector
{
    public const string FormatPrefix = ISecretProtector.EncryptedPrefix + "gcm:";
    public const int KeySizeBytes = 32;
    public const int NonceSizeBytes = 12;
    public const int TagSizeBytes = 16;

    private readonly byte[] _key;

    public AesGcmSecretProtector(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length != KeySizeBytes)
        {
            throw new ArgumentException($"AES-256-GCM key must be exactly {KeySizeBytes} bytes.", nameof(key));
        }

        _key = (byte[])key.Clone();
    }

    public AesGcmSecretProtector(string keyFilePath)
        : this(LoadOrCreateKeyFile(keyFilePath))
    {
    }

    public static string GetDefaultKeyFilePath()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = AppContext.BaseDirectory;
        }

        return Path.Combine(baseDir, "ManagerProfile", ".secret.key");
    }

    public static byte[] LoadOrCreateKeyFile(string keyFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyFilePath);
        var fullPath = Path.GetFullPath(keyFilePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (File.Exists(fullPath))
        {
            EnsureStrictPosixPermissions(fullPath);
            var existing = File.ReadAllBytes(fullPath);
            if (existing.Length != KeySizeBytes)
            {
                throw new CryptographicException(
                    $"Local encryption key file '{fullPath}' is corrupted (expected {KeySizeBytes} bytes, got {existing.Length}).");
            }

            return existing;
        }

        var key = RandomNumberGenerator.GetBytes(KeySizeBytes);
        var tempPath = $"{fullPath}.tmp-{Guid.NewGuid():N}";
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(key, 0, key.Length);
                fs.Flush(flushToDisk: true);
            }

            EnsureStrictPosixPermissions(tempPath);

            try
            {
                File.Move(tempPath, fullPath, overwrite: false);
            }
            catch (IOException) when (File.Exists(fullPath))
            {
                // Another process created the key concurrently; adopt it safely.
                TryDeleteFile(tempPath);
                EnsureStrictPosixPermissions(fullPath);
                var raced = File.ReadAllBytes(fullPath);
                if (raced.Length != KeySizeBytes)
                {
                    throw new CryptographicException(
                        $"Local encryption key file '{fullPath}' is corrupted (expected {KeySizeBytes} bytes, got {raced.Length}).");
                }

                return raced;
            }

            EnsureStrictPosixPermissions(fullPath);
            return key;
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public string Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        if (plaintext.Length == 0 || plaintext.StartsWith(ISecretProtector.EncryptedPrefix, StringComparison.Ordinal))
        {
            return plaintext;
        }

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var output = new byte[NonceSizeBytes + TagSizeBytes + plainBytes.Length];
        var nonce = output.AsSpan(0, NonceSizeBytes);
        var tag = output.AsSpan(NonceSizeBytes, TagSizeBytes);
        var cipher = output.AsSpan(NonceSizeBytes + TagSizeBytes, plainBytes.Length);

        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(_key, TagSizeBytes);
        aes.Encrypt(nonce, plainBytes, cipher, tag);

        return FormatPrefix + Convert.ToBase64String(output);
    }

    public string Unprotect(string storedValue)
    {
        ArgumentNullException.ThrowIfNull(storedValue);
        if (storedValue.Length == 0 || !storedValue.StartsWith(ISecretProtector.EncryptedPrefix, StringComparison.Ordinal))
        {
            // Backwards compatibility: return legacy plaintext value unchanged.
            return storedValue;
        }

        if (!storedValue.StartsWith(FormatPrefix, StringComparison.Ordinal))
        {
            throw new CryptographicException(
                "Unsupported encrypted secret format prefix. Ensure the secret was encrypted on this platform.");
        }

        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(storedValue[FormatPrefix.Length..]);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("Encrypted secret payload is not valid Base64.", ex);
        }

        if (payload.Length < NonceSizeBytes + TagSizeBytes)
        {
            throw new CryptographicException("Encrypted secret payload is truncated.");
        }

        var nonce = payload.AsSpan(0, NonceSizeBytes);
        var tag = payload.AsSpan(NonceSizeBytes, TagSizeBytes);
        var cipher = payload.AsSpan(NonceSizeBytes + TagSizeBytes);
        var plainBytes = new byte[cipher.Length];

        using var aes = new AesGcm(_key, TagSizeBytes);
        try
        {
            aes.Decrypt(nonce, cipher, tag, plainBytes);
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new CryptographicException(
                "Không thể giải mã bí mật cục bộ: sai khóa .secret.key hoặc dữ liệu đã bị thay đổi.",
                ex);
        }

        return Encoding.UTF8.GetString(plainBytes);
    }

    public bool IsProtected(string? value) =>
        value is not null && value.StartsWith(ISecretProtector.EncryptedPrefix, StringComparison.Ordinal);

    private static void EnsureStrictPosixPermissions(string filePath)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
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
