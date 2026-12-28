using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using ManagerProfile.Core.Security;

namespace ManagerProfile.Platform.Security;

/// <summary>
/// Windows DPAPI (<c>CurrentUser</c> scope) secret protector via direct <c>crypt32.dll</c> P/Invoke
/// so zero external NuGet packages are required and offline builds stay green across all OSes.
/// Ciphertext format: <c>enc:v1:dpapi:&lt;base64&gt;</c>.
/// </summary>
public sealed class WindowsDpapiSecretProtector : ISecretProtector
{
    public const string FormatPrefix = ISecretProtector.EncryptedPrefix + "dpapi:";
    private const uint CryptProtectUiForbidden = 0x1;

    public WindowsDpapiSecretProtector()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WindowsDpapiSecretProtector is only supported on Windows.");
        }
    }

    public string Protect(string plaintext)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI is only supported on Windows.");
        }

        ArgumentNullException.ThrowIfNull(plaintext);
        if (plaintext.Length == 0 || plaintext.StartsWith(ISecretProtector.EncryptedPrefix, StringComparison.Ordinal))
        {
            return plaintext;
        }

        var raw = Encoding.UTF8.GetBytes(plaintext);
        var protectedBytes = ProtectWindows(raw);
        return FormatPrefix + Convert.ToBase64String(protectedBytes);
    }

    public string Unprotect(string storedValue)
    {
        ArgumentNullException.ThrowIfNull(storedValue);
        if (storedValue.Length == 0 || !storedValue.StartsWith(ISecretProtector.EncryptedPrefix, StringComparison.Ordinal))
        {
            return storedValue;
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Cannot decrypt a Windows DPAPI secret (enc:v1:dpapi:) on a non-Windows OS.");
        }

        if (!storedValue.StartsWith(FormatPrefix, StringComparison.Ordinal))
        {
            throw new CryptographicException("Unsupported encrypted secret format prefix for Windows DPAPI.");
        }

        byte[] cipherBytes;
        try
        {
            cipherBytes = Convert.FromBase64String(storedValue[FormatPrefix.Length..]);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("Encrypted DPAPI payload is not valid Base64.", ex);
        }

        var plainBytes = UnprotectWindows(cipherBytes);
        return Encoding.UTF8.GetString(plainBytes);
    }

    public bool IsProtected(string? value) =>
        value is not null && value.StartsWith(ISecretProtector.EncryptedPrefix, StringComparison.Ordinal);

    [SupportedOSPlatform("windows")]
    private static byte[] ProtectWindows(byte[] plaintext)
    {
        var inputBlob = new DataBlob();
        var outputBlob = new DataBlob();
        try
        {
            inputBlob.cbData = plaintext.Length;
            inputBlob.pbData = Marshal.AllocHGlobal(plaintext.Length);
            Marshal.Copy(plaintext, 0, inputBlob.pbData, plaintext.Length);

            if (!CryptProtectData(ref inputBlob, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, ref outputBlob))
            {
                throw new CryptographicException("Windows DPAPI CryptProtectData failed.", new Win32Exception(Marshal.GetLastWin32Error()));
            }

            var result = new byte[outputBlob.cbData];
            Marshal.Copy(outputBlob.pbData, result, 0, outputBlob.cbData);
            return result;
        }
        finally
        {
            if (inputBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inputBlob.pbData);
            if (outputBlob.pbData != IntPtr.Zero) LocalFree(outputBlob.pbData);
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectWindows(byte[] ciphertext)
    {
        var inputBlob = new DataBlob();
        var outputBlob = new DataBlob();
        try
        {
            inputBlob.cbData = ciphertext.Length;
            inputBlob.pbData = Marshal.AllocHGlobal(ciphertext.Length);
            Marshal.Copy(ciphertext, 0, inputBlob.pbData, ciphertext.Length);

            if (!CryptUnprotectData(ref inputBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, ref outputBlob))
            {
                throw new CryptographicException("Windows DPAPI CryptUnprotectData failed.", new Win32Exception(Marshal.GetLastWin32Error()));
            }

            var result = new byte[outputBlob.cbData];
            Marshal.Copy(outputBlob.pbData, result, 0, outputBlob.cbData);
            return result;
        }
        finally
        {
            if (inputBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inputBlob.pbData);
            if (outputBlob.pbData != IntPtr.Zero) LocalFree(outputBlob.pbData);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [SupportedOSPlatform("windows")]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        ref DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [SupportedOSPlatform("windows")]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        ref DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    [SupportedOSPlatform("windows")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
