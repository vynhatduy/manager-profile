namespace ManagerProfile.Core.Fingerprint;

public static class TimezoneLocaleHelper
{
    public const string AutoToken = "Auto";

    public static bool IsAutoOrEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value.Trim(), AutoToken, StringComparison.OrdinalIgnoreCase);

    public static string NormalizeForStorage(string? value) =>
        IsAutoOrEmpty(value) ? string.Empty : value!.Trim();

    public static string? FirstNonEmptyNonAuto(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!IsAutoOrEmpty(value))
            {
                return value!.Trim();
            }
        }

        return null;
    }
}
