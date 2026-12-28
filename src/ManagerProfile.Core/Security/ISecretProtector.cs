namespace ManagerProfile.Core.Security;

/// <summary>
/// Cross-platform protector for sensitive configuration values stored at rest in local SQLite.
/// </summary>
public interface ISecretProtector
{
    public const string EncryptedPrefix = "enc:v1:";

    /// <summary>
    /// Encrypts <paramref name="plaintext"/> and tags the result with <see cref="EncryptedPrefix"/>.
    /// Empty values and values already starting with <see cref="EncryptedPrefix"/> are returned unchanged.
    /// </summary>
    string Protect(string plaintext);

    /// <summary>
    /// Decrypts values starting with <see cref="EncryptedPrefix"/>.
    /// Legacy plaintext values without the prefix are returned as-is for backwards compatibility.
    /// </summary>
    string Unprotect(string storedValue);

    bool IsProtected(string? value) =>
        value is not null && value.StartsWith(EncryptedPrefix, StringComparison.Ordinal);
}
