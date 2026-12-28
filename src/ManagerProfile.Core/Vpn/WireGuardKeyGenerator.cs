using System.Numerics;
using System.Security.Cryptography;

namespace ManagerProfile.Core.Vpn;

/// <summary>
/// Pure .NET 8 BCL Curve25519 (X25519) key generator implementing RFC 7748 Section 5.
/// Zero external cryptographic dependencies.
/// </summary>
public static class WireGuardKeyGenerator
{
    public const int KeySizeBytes = 32;

    // p = 2^255 - 19
    private static readonly BigInteger Prime = (BigInteger.One << 255) - 19;
    private static readonly BigInteger A24 = new(121665);
    private static readonly BigInteger Mask255 = (BigInteger.One << 255) - 1;
    private static readonly byte[] BasePoint = BuildBasePoint();

    /// <summary>
    /// Generates a new clamped X25519 private key and derives its corresponding public key (44-char Base64).
    /// </summary>
    public static (string PrivateKeyBase64, string PublicKeyBase64) GenerateKeyPair()
    {
        var privateBytes = GeneratePrivateKeyBytes();
        var publicBytes = ComputePublicKey(privateBytes);
        return (Convert.ToBase64String(privateBytes), Convert.ToBase64String(publicBytes));
    }

    /// <summary>
    /// Generates a 32-byte cryptographically random private key clamped per RFC 7748.
    /// </summary>
    public static byte[] GeneratePrivateKeyBytes()
    {
        var key = RandomNumberGenerator.GetBytes(KeySizeBytes);
        ClampScalar(key);
        return key;
    }

    /// <summary>
    /// Computes the 32-byte X25519 public key (<c>X25519(privateKey, 9)</c>) from a 32-byte private key.
    /// </summary>
    public static byte[] ComputePublicKey(ReadOnlySpan<byte> privateKey) =>
        ComputeSharedSecret(privateKey, BasePoint);

    /// <summary>
    /// Derives the 44-char Base64 public key from a 44-char Base64 WireGuard private key.
    /// </summary>
    public static string DerivePublicKeyBase64(string privateKeyBase64)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(privateKeyBase64);
        var privateBytes = Convert.FromBase64String(privateKeyBase64.Trim());
        if (privateBytes.Length != KeySizeBytes)
        {
            throw new ArgumentException($"WireGuard private key must decode to {KeySizeBytes} bytes.", nameof(privateKeyBase64));
        }

        return Convert.ToBase64String(ComputePublicKey(privateBytes));
    }

    /// <summary>
    /// Computes <c>X25519(scalar, uCoordinate)</c> using the RFC 7748 Section 5 Montgomery ladder.
    /// </summary>
    public static byte[] ComputeSharedSecret(ReadOnlySpan<byte> scalar, ReadOnlySpan<byte> uCoordinate)
    {
        if (scalar.Length != KeySizeBytes)
        {
            throw new ArgumentException($"Scalar must be exactly {KeySizeBytes} bytes.", nameof(scalar));
        }

        if (uCoordinate.Length != KeySizeBytes)
        {
            throw new ArgumentException($"u-coordinate must be exactly {KeySizeBytes} bytes.", nameof(uCoordinate));
        }

        Span<byte> kBytes = stackalloc byte[KeySizeBytes];
        scalar.CopyTo(kBytes);
        ClampScalar(kBytes);

        // RFC 7748 Section 5: clear the unused highest bit of the u-coordinate before decoding.
        var u = new BigInteger(uCoordinate, isUnsigned: true, isBigEndian: false) & Mask255;
        u %= Prime;

        var x1 = u;
        var x2 = BigInteger.One;
        var z2 = BigInteger.Zero;
        var x3 = u;
        var z3 = BigInteger.One;
        var swap = 0;

        for (var t = 254; t >= 0; t--)
        {
            var kt = (kBytes[t >> 3] >> (t & 7)) & 1;
            swap ^= kt;
            ConditionalSwap(swap, ref x2, ref x3);
            ConditionalSwap(swap, ref z2, ref z3);
            swap = kt;

            var a = Add(x2, z2);
            var aa = Mul(a, a);
            var b = Sub(x2, z2);
            var bb = Mul(b, b);
            var e = Sub(aa, bb);
            var c = Add(x3, z3);
            var d = Sub(x3, z3);
            var da = Mul(d, a);
            var cb = Mul(c, b);
            var x3Next = Add(da, cb);
            x3 = Mul(x3Next, x3Next);
            var z3Diff = Sub(da, cb);
            z3 = Mul(x1, Mul(z3Diff, z3Diff));
            x2 = Mul(aa, bb);
            z2 = Mul(e, Add(aa, Mul(A24, e)));
        }

        ConditionalSwap(swap, ref x2, ref x3);
        ConditionalSwap(swap, ref z2, ref z3);

        var result = Mul(x2, ModInverse(z2));
        return EncodeLittleEndian32(result);
    }

    public static void ClampScalar(Span<byte> scalar)
    {
        if (scalar.Length != KeySizeBytes)
        {
            throw new ArgumentException($"Scalar must be exactly {KeySizeBytes} bytes.", nameof(scalar));
        }

        scalar[0] &= 248;
        scalar[31] &= 127;
        scalar[31] |= 64;
    }

    private static void ConditionalSwap(int swap, ref BigInteger a, ref BigInteger b)
    {
        if (swap != 0)
        {
            (a, b) = (b, a);
        }
    }

    private static BigInteger Add(BigInteger a, BigInteger b)
    {
        var r = a + b;
        return r >= Prime ? r - Prime : r;
    }

    private static BigInteger Sub(BigInteger a, BigInteger b)
    {
        var r = a - b;
        return r.Sign < 0 ? r + Prime : r;
    }

    private static BigInteger Mul(BigInteger a, BigInteger b) => (a * b) % Prime;

    private static BigInteger ModInverse(BigInteger a) =>
        a.IsZero ? BigInteger.Zero : BigInteger.ModPow(a, Prime - 2, Prime);

    private static byte[] EncodeLittleEndian32(BigInteger value)
    {
        var normalized = ((value % Prime) + Prime) % Prime;
        var raw = normalized.ToByteArray(isUnsigned: true, isBigEndian: false);
        var output = new byte[KeySizeBytes];
        Array.Copy(raw, output, Math.Min(raw.Length, KeySizeBytes));
        return output;
    }

    private static byte[] BuildBasePoint()
    {
        var bp = new byte[KeySizeBytes];
        bp[0] = 9;
        return bp;
    }
}
