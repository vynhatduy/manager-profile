namespace ManagerProfile.Core.Phones;

public static class LuhnHelper
{
    public const int ImeiLength = 15;

    public static int ComputeCheckDigit(string digitsWithoutCheckDigit)
    {
        if (string.IsNullOrEmpty(digitsWithoutCheckDigit))
        {
            throw new ArgumentException("Digits cannot be null or empty.", nameof(digitsWithoutCheckDigit));
        }

        var sum = 0;
        var doubleDigit = true;

        for (var i = digitsWithoutCheckDigit.Length - 1; i >= 0; i--)
        {
            var ch = digitsWithoutCheckDigit[i];
            if (ch < '0' || ch > '9')
            {
                throw new ArgumentException($"Non-digit character '{ch}' encountered.", nameof(digitsWithoutCheckDigit));
            }

            var digit = ch - '0';
            if (doubleDigit)
            {
                digit *= 2;
                if (digit > 9)
                {
                    digit -= 9;
                }
            }

            sum += digit;
            doubleDigit = !doubleDigit;
        }

        return (10 - (sum % 10)) % 10;
    }

    public static bool IsValidLuhn(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var sum = 0;
        var doubleDigit = false;

        for (var i = value.Length - 1; i >= 0; i--)
        {
            var ch = value[i];
            if (ch < '0' || ch > '9')
            {
                return false;
            }

            var digit = ch - '0';
            if (doubleDigit)
            {
                digit *= 2;
                if (digit > 9)
                {
                    digit -= 9;
                }
            }

            sum += digit;
            doubleDigit = !doubleDigit;
        }

        return sum % 10 == 0;
    }

    public static bool IsValidImei(string? imei) =>
        imei is { Length: ImeiLength } && IsValidLuhn(imei);

    public static string CompleteImei(string fourteenDigitPrefix)
    {
        if (fourteenDigitPrefix is not { Length: ImeiLength - 1 })
        {
            throw new ArgumentException($"IMEI prefix must be exactly {ImeiLength - 1} digits.", nameof(fourteenDigitPrefix));
        }

        var checkDigit = ComputeCheckDigit(fourteenDigitPrefix);
        return $"{fourteenDigitPrefix}{checkDigit}";
    }
}
