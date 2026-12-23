using System.Globalization;
using ManagerProfile.Core.Automation;
using ManagerProfile.Core.Launching;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.Services;

public enum NumericInputMode
{
    None = 0,
    IntegerOnly = 1,
    NonNegativeDecimal = 2,
}

/// <summary>
/// Pure C# validation and sanitization helpers shared by UI behaviors, ViewModels, and unit tests.
/// Reuses domain validators (<see cref="StartupUrlsHelper"/>, <see cref="CronExpression"/>) where available.
/// </summary>
public static class InputValidationHelper
{
    public const int MinApiPort = 1024;
    public const int MaxPort = 65535;
    public const int MinProxyPort = 1;
    public const int MaxProfileNameLength = 100;

    public static bool IsDigitsOnly(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var ch in text)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    public static string FilterDigitsOnly(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        Span<char> buffer = text.Length <= 256 ? stackalloc char[text.Length] : new char[text.Length];
        var count = 0;
        foreach (var ch in text)
        {
            if (ch is >= '0' and <= '9')
            {
                buffer[count++] = ch;
            }
        }

        return count == 0 ? string.Empty : new string(buffer[..count]);
    }

    public static bool IsValidDecimalEdit(string? existingText, int selStart, int selLength, string? incoming)
    {
        if (string.IsNullOrEmpty(incoming))
        {
            return false;
        }

        var existing = existingText ?? string.Empty;
        var start = Math.Clamp(selStart, 0, existing.Length);
        var length = Math.Clamp(selLength, 0, existing.Length - start);
        var candidate = existing.Remove(start, length).Insert(start, incoming);

        if (candidate.Length == 0)
        {
            return true;
        }

        var hasDot = false;
        foreach (var ch in candidate)
        {
            if (ch is >= '0' and <= '9')
            {
                continue;
            }

            if (ch == '.' && !hasDot)
            {
                hasDot = true;
                continue;
            }

            return false;
        }

        return true;
    }

    public static string FilterNonNegativeDecimal(string? existingText, int selStart, int selLength, string? incoming)
    {
        if (string.IsNullOrEmpty(incoming))
        {
            return string.Empty;
        }

        var existing = existingText ?? string.Empty;
        var start = Math.Clamp(selStart, 0, existing.Length);
        var length = Math.Clamp(selLength, 0, existing.Length - start);
        var remaining = existing.Remove(start, length);
        var hasDot = remaining.Contains('.');

        var chars = new List<char>(incoming.Length);
        foreach (var ch in incoming)
        {
            if (ch is >= '0' and <= '9')
            {
                chars.Add(ch);
            }
            else if (ch == '.' && !hasDot)
            {
                hasDot = true;
                chars.Add(ch);
            }
        }

        return chars.Count == 0 ? string.Empty : new string(chars.ToArray());
    }

    public static bool TrySanitizeNumericText(string? raw, NumericInputMode mode, string? existingText, int selStart, int selLength, out string sanitized)
    {
        sanitized = mode switch
        {
            NumericInputMode.IntegerOnly => FilterDigitsOnly(raw),
            NumericInputMode.NonNegativeDecimal => FilterNonNegativeDecimal(existingText, selStart, selLength, raw),
            _ => raw ?? string.Empty,
        };

        return sanitized.Length > 0;
    }

    public static string ValidateApiPort(int port) =>
        port is >= MinApiPort and <= MaxPort
            ? string.Empty
            : $"Cổng Local API phải nằm trong khoảng {MinApiPort}–{MaxPort}.";

    public static string ValidateIntRange(int value, int min, int max, string label) =>
        value >= min && value <= max
            ? string.Empty
            : $"{label} phải nằm trong khoảng {min}–{max}.";

    public static string ValidateNonNegativeInt(int value, string label) =>
        value >= 0 ? string.Empty : $"{label} không được âm.";

    public static string ValidateProfileName(string? name, int maxLength = MaxProfileNameLength)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Tên hồ sơ không được để trống.";
        }

        return name.Trim().Length > maxLength
            ? $"Tên hồ sơ tối đa {maxLength} ký tự."
            : string.Empty;
    }

    public static string ValidateRequiredText(string? value, string message) =>
        string.IsNullOrWhiteSpace(value) ? message : string.Empty;

    public static string ValidateStartupUrls(string? multilineText)
    {
        var lines = StartupUrlsHelper.ParseLines(multilineText);
        var errors = StartupUrlsHelper.Validate(lines);
        return errors.Count == 0 ? string.Empty : string.Join(" ", errors);
    }

    public static string ValidateHttpUrl(string? url, string fieldLabel, bool required = true)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return required ? $"{fieldLabel} không được để trống." : string.Empty;
        }

        var trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            return $"{fieldLabel} phải là URL http:// hoặc https:// hợp lệ.";
        }

        return string.Empty;
    }

    public static string ValidateProxyHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return "Vui lòng nhập Host/IP cho Proxy nhanh.";
        }

        var trimmed = host.Trim();
        if (trimmed.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch) || ch == '/'))
        {
            return "Host/IP Proxy không được chứa khoảng trắng hoặc ký tự '/'.";
        }

        if (Uri.CheckHostName(trimmed.Trim('[', ']')) == UriHostNameType.Unknown)
        {
            return "Host/IP Proxy không đúng định dạng.";
        }

        return string.Empty;
    }

    public static string ValidateProxyPort(string? portText, out int port)
    {
        port = 0;
        var trimmed = portText?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "Cổng Proxy không được để trống (1–65535).";
        }

        if (!IsDigitsOnly(trimmed) ||
            !int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out port) ||
            port < MinProxyPort || port > MaxPort)
        {
            port = 0;
            return "Cổng Proxy phải là số nguyên trong khoảng 1–65535.";
        }

        return string.Empty;
    }

    public static string ValidateProxyHostPort(string? host, string? portText, out int port)
    {
        port = 0;
        var hostError = ValidateProxyHost(host);
        if (!string.IsNullOrEmpty(hostError))
        {
            return hostError;
        }

        return ValidateProxyPort(portText, out port);
    }

    public static string ValidateCronExpression(string? cron)
    {
        if (string.IsNullOrWhiteSpace(cron))
        {
            return "Biểu thức Cron không được để trống (5 trường: phút giờ ngày tháng thứ).";
        }

        return CronExpression.TryParse(cron, out _, out var error)
            ? string.Empty
            : TranslateCronError(error);
    }

    public static string ValidateJitterRange(int minMs, int maxMs, int maxAllowedMs = 5000)
    {
        if (minMs < 0 || maxMs < 0)
        {
            return "Giá trị Jitter không được âm.";
        }

        if (minMs > maxAllowedMs || maxMs > maxAllowedMs)
        {
            return $"Giá trị Jitter không được vượt quá {maxAllowedMs} ms.";
        }

        if (maxMs < minMs)
        {
            return "Khoảng Jitter phải thỏa 0 ≤ Tối thiểu ≤ Tối đa.";
        }

        return string.Empty;
    }

    public static bool ValidatePageJump(string? rawText, int totalPages, int fallbackPage, out int targetPage, out string error)
    {
        var safeTotal = Math.Max(1, totalPages);
        var safeFallback = Math.Clamp(fallbackPage, 1, safeTotal);
        var trimmed = rawText?.Trim();

        if (string.IsNullOrEmpty(trimmed) ||
            !IsDigitsOnly(trimmed) ||
            !int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
        {
            targetPage = safeFallback;
            error = $"Số trang phải là số nguyên từ 1 đến {safeTotal}.";
            return false;
        }

        if (parsed < 1 || parsed > safeTotal)
        {
            targetPage = Math.Clamp(parsed, 1, safeTotal);
            error = $"Đã chuyển về trang {targetPage} (giới hạn 1–{safeTotal}).";
            return false;
        }

        targetPage = parsed;
        error = string.Empty;
        return true;
    }

    public static string ValidateCloudSettingsEndpoint(bool cloudEnabled, CloudStorageProviderKind provider, string? endpoint)
    {
        if (!cloudEnabled || provider != CloudStorageProviderKind.S3Compatible)
        {
            return string.Empty;
        }

        return ValidateHttpUrl(endpoint, "Endpoint URL S3/R2", required: true);
    }

    public static string ValidateCloudSftpPort(bool cloudEnabled, CloudStorageProviderKind provider, int port)
    {
        if (!cloudEnabled || provider != CloudStorageProviderKind.Sftp)
        {
            return string.Empty;
        }

        return ValidateIntRange(port, MinProxyPort, MaxPort, "Cổng SFTP");
    }

    public static string ValidateLatitude(string? raw, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Vĩ độ (Latitude) không được để trống.";
        }

        if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return "Vĩ độ phải là số thực hợp lệ (dùng dấu chấm, ví dụ 10.8231).";
        }

        return value is < -90 or > 90
            ? "Vĩ độ phải nằm trong khoảng -90 đến 90."
            : string.Empty;
    }

    public static string ValidateLongitude(string? raw, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Kinh độ (Longitude) không được để trống.";
        }

        if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return "Kinh độ phải là số thực hợp lệ (dùng dấu chấm, ví dụ 106.6297).";
        }

        return value is < -180 or > 180
            ? "Kinh độ phải nằm trong khoảng -180 đến 180."
            : string.Empty;
    }

    public static string ValidatePhoneSeed(string? raw, out int? seed)
    {
        seed = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
        {
            return "Seed phải là số nguyên dương (hoặc để trống để tạo ngẫu nhiên).";
        }

        seed = parsed;
        return string.Empty;
    }

    public static string ValidateMcc(string? raw)
    {
        var trimmed = raw?.Trim() ?? string.Empty;
        if (trimmed.Length != 3 || !IsDigitsOnly(trimmed))
        {
            return "MCC phải gồm đúng 3 chữ số (ví dụ: 452, 310).";
        }

        return string.Empty;
    }

    public static string ValidateMnc(string? raw)
    {
        var trimmed = raw?.Trim() ?? string.Empty;
        if (trimmed.Length is < 2 or > 3 || !IsDigitsOnly(trimmed))
        {
            return "MNC phải gồm 2–3 chữ số (ví dụ: 04, 260).";
        }

        return string.Empty;
    }

    public static string ValidatePackageId(string? raw)
    {
        var trimmed = raw?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return "Package ID không được để trống.";
        }

        if (trimmed.Contains(' ') || !trimmed.Contains('.'))
        {
            return "Package ID phải có dạng tên miền ngược (ví dụ: com.example.app).";
        }

        return string.Empty;
    }

    private static string TranslateCronError(string? englishError)
    {
        if (string.IsNullOrWhiteSpace(englishError))
        {
            return "Biểu thức Cron không hợp lệ (cần 5 trường: phút giờ ngày tháng thứ).";
        }

        if (englishError.Contains("exactly 5 fields", StringComparison.OrdinalIgnoreCase))
        {
            return "Biểu thức Cron phải có đúng 5 trường (phút giờ ngày tháng thứ).";
        }

        if (englishError.Contains("minute", StringComparison.OrdinalIgnoreCase))
        {
            return "Trường phút (0–59) trong biểu thức Cron không hợp lệ.";
        }

        if (englishError.Contains("hour", StringComparison.OrdinalIgnoreCase))
        {
            return "Trường giờ (0–23) trong biểu thức Cron không hợp lệ.";
        }

        if (englishError.Contains("day-of-month", StringComparison.OrdinalIgnoreCase))
        {
            return "Trường ngày trong tháng (1–31) của biểu thức Cron không hợp lệ.";
        }

        if (englishError.Contains("month", StringComparison.OrdinalIgnoreCase))
        {
            return "Trường tháng (1–12) của biểu thức Cron không hợp lệ.";
        }

        if (englishError.Contains("day-of-week", StringComparison.OrdinalIgnoreCase))
        {
            return "Trường thứ (0–7) của biểu thức Cron không hợp lệ.";
        }

        return $"Biểu thức Cron không hợp lệ: {englishError}";
    }
}
