using System.Text.Json;

namespace ManagerProfile.Core.Launching;

/// <summary>
/// Parses, validates, and serializes per-profile startup URLs (<c>http://</c> / <c>https://</c>)
/// while rejecting malformed schemes and CLI flag injection tokens.
/// </summary>
public static class StartupUrlsHelper
{
    private static readonly string[] LineSeparators = ["\r\n", "\n", "\r"];

    public static IReadOnlyList<string> ParseLines(string? multilineText)
    {
        if (string.IsNullOrWhiteSpace(multilineText))
        {
            return [];
        }

        return multilineText
            .Split(LineSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    public static IReadOnlyList<string> Normalize(IEnumerable<string>? urls)
    {
        if (urls is null)
        {
            return [];
        }

        return urls
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    public static bool IsValidHttpUrl(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        var trimmed = candidate.Trim();
        if (trimmed.StartsWith('-'))
        {
            return false;
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
               && (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
               && !string.IsNullOrWhiteSpace(uri.Host);
    }

    public static IReadOnlyList<string> Validate(IEnumerable<string>? urls)
    {
        if (urls is null)
        {
            return [];
        }

        var errors = new List<string>();
        foreach (var raw in urls)
        {
            var trimmed = raw?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            if (trimmed.StartsWith('-'))
            {
                errors.Add($"URL không hợp lệ (không được bắt đầu bằng dấu '-'): '{trimmed}'.");
            }
            else if (!IsValidHttpUrl(trimmed))
            {
                errors.Add($"URL phải bắt đầu bằng http:// hoặc https:// và đúng định dạng: '{trimmed}'.");
            }
        }

        return errors;
    }

    public static IReadOnlyList<string> Parse(string? startupUrlsJson, string? legacyStartupUrl = null)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(startupUrlsJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<string[]>(startupUrlsJson);
                if (parsed is not null)
                {
                    foreach (var item in parsed)
                    {
                        if (!string.IsNullOrWhiteSpace(item))
                        {
                            var trimmed = item.Trim();
                            if (seen.Add(trimmed))
                            {
                                results.Add(trimmed);
                            }
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // Fall back to legacyStartupUrl below if JSON is malformed.
            }
        }

        if (results.Count == 0 && !string.IsNullOrWhiteSpace(legacyStartupUrl))
        {
            var trimmed = legacyStartupUrl.Trim();
            if (seen.Add(trimmed))
            {
                results.Add(trimmed);
            }
        }

        return results;
    }

    public static string Serialize(IEnumerable<string>? urls)
    {
        var normalized = Normalize(urls);
        return normalized.Count == 0 ? "[]" : JsonSerializer.Serialize(normalized);
    }

    public static string ToMultilineText(IReadOnlyList<string>? urls) =>
        urls is { Count: > 0 } ? string.Join(Environment.NewLine, urls) : string.Empty;

    public static string? GetPrimaryUrl(IReadOnlyList<string>? urls) =>
        urls is { Count: > 0 } ? urls[0] : null;
}
