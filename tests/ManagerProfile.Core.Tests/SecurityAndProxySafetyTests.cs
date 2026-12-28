using System.Security.Cryptography;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Security;
using ManagerProfile.Core.Validation;

namespace ManagerProfile.Core.Tests;

public sealed class SecurityAndProxySafetyTests
{
    [Fact]
    public void AesGcmSecretProtector_RoundTrips_PrefixesV1_AndNeverDoubleEncrypts()
    {
        var tempDir = CreateTempDir();
        try
        {
            var keyPath = Path.Combine(tempDir, ".secret.key");
            var protector = new AesGcmSecretProtector(keyPath);

            var encrypted = protector.Protect("super-secret-password-123!");
            Assert.True(protector.IsProtected(encrypted));
            Assert.StartsWith(ISecretProtector.EncryptedPrefix, encrypted, StringComparison.Ordinal);
            Assert.DoesNotContain("super-secret-password-123!", encrypted, StringComparison.Ordinal);

            // Idempotent Protect must not double-encrypt.
            Assert.Equal(encrypted, protector.Protect(encrypted));

            var decrypted = protector.Unprotect(encrypted);
            Assert.Equal("super-secret-password-123!", decrypted);

            // Key file exists with strict 0600 permissions on Linux/macOS.
            Assert.True(File.Exists(keyPath));
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                var mode = File.GetUnixFileMode(keyPath);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
            }
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public void AesGcmSecretProtector_ReturnsLegacyPlaintextUnchanged_AndEmptyUnchanged()
    {
        var tempDir = CreateTempDir();
        try
        {
            var protector = new AesGcmSecretProtector(Path.Combine(tempDir, ".secret.key"));

            Assert.Equal(string.Empty, protector.Protect(string.Empty));
            Assert.Equal(string.Empty, protector.Unprotect(string.Empty));
            Assert.Equal("legacy-plaintext-value", protector.Unprotect("legacy-plaintext-value"));
            Assert.False(protector.IsProtected("legacy-plaintext-value"));
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public void AesGcmSecretProtector_RejectsTamperedCiphertext_AndWrongKey()
    {
        var tempDir = CreateTempDir();
        try
        {
            var protectorA = new AesGcmSecretProtector(Path.Combine(tempDir, "key-a.key"));
            var protectorB = new AesGcmSecretProtector(Path.Combine(tempDir, "key-b.key"));

            var cipher = protectorA.Protect("sensitive-token");
            Assert.Throws<CryptographicException>(() => protectorB.Unprotect(cipher));

            // Flip a byte inside the base64 payload.
            const string prefix = "enc:v1:gcm:";
            var payload = Convert.FromBase64String(cipher[prefix.Length..]);
            payload[^1] ^= 0xFF;
            var tampered = prefix + Convert.ToBase64String(payload);
            Assert.Throws<CryptographicException>(() => protectorA.Unprotect(tampered));
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task ArchiveCryptoHelper_EncryptsAndDecrypts_SingleAndMultiChunk_AndEmpty()
    {
        var tempDir = CreateTempDir();
        try
        {
            var plainPath = Path.Combine(tempDir, "data.tar.gz");
            var encPath = Path.Combine(tempDir, "data.tar.gz.enc");
            var outPath = Path.Combine(tempDir, "data.out.tar.gz");

            // Multi-chunk (3.5 chunks at 4096 bytes chunk size)
            var original = RandomNumberGenerator.GetBytes(4096 * 3 + 137);
            await File.WriteAllBytesAsync(plainPath, original);

            await ArchiveCryptoHelper.EncryptFileAsync(plainPath, encPath, "my-strong-passphrase", iterations: 10_000, chunkSize: 4096);
            Assert.True(ArchiveCryptoHelper.IsEncryptedFile(encPath));
            Assert.False(ArchiveCryptoHelper.IsEncryptedFile(plainPath));

            await ArchiveCryptoHelper.DecryptFileAsync(encPath, outPath, "my-strong-passphrase");
            Assert.Equal(original, await File.ReadAllBytesAsync(outPath));

            // Wrong passphrase fails with clear Vietnamese error.
            var wrongEx = await Assert.ThrowsAsync<CryptographicException>(() =>
                ArchiveCryptoHelper.DecryptFileAsync(encPath, Path.Combine(tempDir, "wrong.out"), "wrong-passphrase"));
            Assert.Contains("sai passphrase", wrongEx.Message, StringComparison.OrdinalIgnoreCase);

            // Empty file round-trip.
            var emptyIn = Path.Combine(tempDir, "empty.bin");
            var emptyEnc = Path.Combine(tempDir, "empty.enc");
            var emptyOut = Path.Combine(tempDir, "empty.out");
            await File.WriteAllBytesAsync(emptyIn, []);
            await ArchiveCryptoHelper.EncryptFileAsync(emptyIn, emptyEnc, "empty-pass", iterations: 10_000, chunkSize: 4096);
            await ArchiveCryptoHelper.DecryptFileAsync(emptyEnc, emptyOut, "empty-pass");
            Assert.Empty(await File.ReadAllBytesAsync(emptyOut));

            // Tampered encrypted file fails authentication.
            var encBytes = await File.ReadAllBytesAsync(encPath);
            encBytes[^2] ^= 0x5A;
            var tamperedEnc = Path.Combine(tempDir, "tampered.enc");
            await File.WriteAllBytesAsync(tamperedEnc, encBytes);
            await Assert.ThrowsAsync<CryptographicException>(() =>
                ArchiveCryptoHelper.DecryptFileAsync(tamperedEnc, Path.Combine(tempDir, "tampered.out"), "my-strong-passphrase"));
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("https://api.provider.com/rotate?key=abc", true)]
    [InlineData("http://127.0.0.1:8080/change-ip", true)]
    [InlineData("ftp://api.provider.com/rotate", false)]
    [InlineData("not-a-url", false)]
    [InlineData("javascript:alert(1)", false)]
    public void EntityValidator_ValidateProxy_ValidatesRotateIpUrl(string? rotateUrl, bool expectedValid)
    {
        var proxy = new ProxyServer
        {
            ProxyType = ProxyType.Http,
            Host = "127.0.0.1",
            Port = 8080,
            RotateIpUrl = rotateUrl,
        };

        if (expectedValid)
        {
            EntityValidator.ValidateProxy(proxy);
        }
        else
        {
            Assert.Throws<ArgumentException>(() => EntityValidator.ValidateProxy(proxy));
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ManagerProfileCoreSecTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupTempDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
        }
    }
}
