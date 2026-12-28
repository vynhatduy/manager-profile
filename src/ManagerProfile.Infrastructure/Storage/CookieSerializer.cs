using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Storage;

public static class CookieSerializer
{
    private const string HttpOnlyPrefix = "#HttpOnly_";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static CookieFormat DetectFormat(string content, string? filePath = null)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            var ext = Path.GetExtension(filePath);
            if (string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase))
            {
                return CookieFormat.Netscape;
            }

            if (string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase))
            {
                return CookieFormat.Json;
            }
        }

        var trimmed = content.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return trimmed.StartsWith('[') || trimmed.StartsWith('{')
            ? CookieFormat.Json
            : CookieFormat.Netscape;
    }

    public static string Serialize(IReadOnlyList<BrowserCookie> cookies, CookieFormat format)
    {
        ArgumentNullException.ThrowIfNull(cookies);
        return format switch
        {
            CookieFormat.Json => SerializeJson(cookies),
            CookieFormat.Netscape => SerializeNetscape(cookies),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported cookie format."),
        };
    }

    public static IReadOnlyList<BrowserCookie> Deserialize(string content, CookieFormat format)
    {
        ArgumentNullException.ThrowIfNull(content);
        return format switch
        {
            CookieFormat.Json => DeserializeJson(content),
            CookieFormat.Netscape => DeserializeNetscape(content),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported cookie format."),
        };
    }

    private static string SerializeJson(IReadOnlyList<BrowserCookie> cookies)
    {
        var dtoList = cookies.Select(c => new CookieJsonDto
        {
            Domain = c.Domain,
            Name = c.Name,
            Value = c.Value,
            Path = string.IsNullOrEmpty(c.Path) ? "/" : c.Path,
            ExpirationDate = c.ExpiresUnixSeconds,
            HttpOnly = c.HttpOnly,
            Secure = c.Secure,
            SameSite = NormalizeSameSite(c.SameSite),
            Session = !c.ExpiresUnixSeconds.HasValue,
            HostOnly = c.HostOnly,
        }).ToArray();

        return JsonSerializer.Serialize(dtoList, JsonOptions);
    }

    private static IReadOnlyList<BrowserCookie> DeserializeJson(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new FormatException("Cookie JSON content is empty.");
        }

        using var doc = JsonDocument.Parse(content);
        JsonElement arrayElement;

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            arrayElement = doc.RootElement;
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                 TryGetPropertyIgnoreCase(doc.RootElement, "cookies", out var nestedCookies) &&
                 nestedCookies.ValueKind == JsonValueKind.Array)
        {
            // Playwright storageState.json compatibility.
            arrayElement = nestedCookies;
        }
        else
        {
            throw new FormatException("Cookie JSON must be an array or an object containing a 'cookies' array.");
        }

        var results = new List<BrowserCookie>();
        foreach (var item in arrayElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("Each cookie entry in JSON must be an object.");
            }

            var domain = GetRequiredString(item, "domain");
            var name = GetRequiredString(item, "name");
            var value = GetOptionalString(item, "value") ?? string.Empty;
            var path = GetOptionalString(item, "path") ?? "/";
            var httpOnly = GetOptionalBool(item, "httpOnly");
            var secure = GetOptionalBool(item, "secure");
            var sameSite = NormalizeSameSite(GetOptionalString(item, "sameSite"));
            var hostOnly = TryGetPropertyIgnoreCase(item, "hostOnly", out var hostOnlyEl) && hostOnlyEl.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? hostOnlyEl.GetBoolean()
                : !domain.StartsWith('.');

            double? expires = TryGetExpiration(item);

            results.Add(new BrowserCookie
            {
                Domain = domain,
                Name = name,
                Value = value,
                Path = string.IsNullOrEmpty(path) ? "/" : path,
                ExpiresUnixSeconds = expires,
                HttpOnly = httpOnly,
                Secure = secure,
                SameSite = sameSite,
                HostOnly = hostOnly,
            });
        }

        return results;
    }

    private static string SerializeNetscape(IReadOnlyList<BrowserCookie> cookies)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Netscape HTTP Cookie File");
        sb.AppendLine("# Generated by ManagerProfile");
        sb.AppendLine();

        foreach (var cookie in cookies)
        {
            var domain = SanitizeNetscapeField(cookie.Domain);
            var prefix = cookie.HttpOnly ? HttpOnlyPrefix : string.Empty;
            var includeSubdomains = cookie.HostOnly ? "FALSE" : "TRUE";
            var path = SanitizeNetscapeField(string.IsNullOrEmpty(cookie.Path) ? "/" : cookie.Path);
            var secure = cookie.Secure ? "TRUE" : "FALSE";
            var expiration = cookie.ExpiresUnixSeconds.HasValue && cookie.ExpiresUnixSeconds.Value > 0
                ? ((long)Math.Floor(cookie.ExpiresUnixSeconds.Value)).ToString(CultureInfo.InvariantCulture)
                : "0";
            var name = SanitizeNetscapeField(cookie.Name);
            var value = SanitizeNetscapeField(cookie.Value);

            sb.Append(prefix).Append(domain).Append('\t')
              .Append(includeSubdomains).Append('\t')
              .Append(path).Append('\t')
              .Append(secure).Append('\t')
              .Append(expiration).Append('\t')
              .Append(name).Append('\t')
              .Append(value).AppendLine();
        }

        return sb.ToString();
    }

    private static IReadOnlyList<BrowserCookie> DeserializeNetscape(string content)
    {
        var results = new List<BrowserCookie>();
        using var reader = new StringReader(content);
        string? line;
        var lineNumber = 0;

        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var httpOnly = false;
            var working = line;

            if (working.StartsWith(HttpOnlyPrefix, StringComparison.OrdinalIgnoreCase))
            {
                httpOnly = true;
                working = working[HttpOnlyPrefix.Length..];
            }
            else if (working.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var parts = working.Split('\t');
            if (parts.Length != 7)
            {
                throw new FormatException($"Invalid Netscape cookie line {lineNumber}: expected 7 tab-separated columns, found {parts.Length}.");
            }

            var domain = parts[0];
            var includeSubdomains = ParseNetscapeBool(parts[1], lineNumber, "includeSubdomains");
            var path = string.IsNullOrEmpty(parts[2]) ? "/" : parts[2];
            var secure = ParseNetscapeBool(parts[3], lineNumber, "secure");

            if (!double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var rawExpires))
            {
                throw new FormatException($"Invalid Netscape cookie expiration on line {lineNumber}: '{parts[4]}'.");
            }

            var name = parts[5];
            var value = parts[6];

            if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(name))
            {
                throw new FormatException($"Netscape cookie line {lineNumber} has empty domain or name.");
            }

            results.Add(new BrowserCookie
            {
                Domain = domain,
                Name = name,
                Value = value,
                Path = path,
                ExpiresUnixSeconds = rawExpires > 0 ? rawExpires : null,
                HttpOnly = httpOnly,
                Secure = secure,
                SameSite = "Lax",
                HostOnly = !includeSubdomains,
            });
        }

        return results;
    }

    private static bool ParseNetscapeBool(string raw, int lineNumber, string fieldName)
    {
        if (string.Equals(raw, "TRUE", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(raw, "FALSE", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        throw new FormatException($"Invalid Netscape cookie boolean for '{fieldName}' on line {lineNumber}: '{raw}'.");
    }

    private static double? TryGetExpiration(JsonElement item)
    {
        // EditThisCookie uses "expirationDate"; Playwright uses "expires"; BrowserCookie uses "expiresUnixSeconds".
        if (TryReadDouble(item, "expirationDate", out var editExp) ||
            TryReadDouble(item, "expires", out editExp) ||
            TryReadDouble(item, "expiresUnixSeconds", out editExp))
        {
            return editExp > 0 ? editExp : null;
        }

        return null;
    }

    private static bool TryReadDouble(JsonElement item, string propertyName, out double value)
    {
        value = 0;
        if (!TryGetPropertyIgnoreCase(item, propertyName, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return false;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out value))
        {
            return true;
        }

        return false;
    }

    private static string GetRequiredString(JsonElement item, string propertyName)
    {
        if (!TryGetPropertyIgnoreCase(item, propertyName, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            throw new FormatException($"Cookie JSON entry is missing required string property '{propertyName}'.");
        }

        var value = prop.GetString();
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new FormatException($"Cookie JSON property '{propertyName}' cannot be empty.");
        }

        return value;
    }

    private static string? GetOptionalString(JsonElement item, string propertyName)
    {
        if (!TryGetPropertyIgnoreCase(item, propertyName, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
    }

    private static bool GetOptionalBool(JsonElement item, string propertyName)
    {
        if (!TryGetPropertyIgnoreCase(item, propertyName, out var prop))
        {
            return false;
        }

        return prop.ValueKind == JsonValueKind.True;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string propertyName, out JsonElement value)
    {
        if (obj.TryGetProperty(propertyName, out value))
        {
            return true;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string NormalizeSameSite(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Lax";
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "strict" => "Strict",
            "lax" => "Lax",
            "none" or "no_restriction" => "None",
            _ => "Lax",
        };
    }

    private static string SanitizeNetscapeField(string value) =>
        value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    private sealed class CookieJsonDto
    {
        [JsonPropertyName("domain")]
        public string Domain { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("value")]
        public string Value { get; set; } = string.Empty;

        [JsonPropertyName("path")]
        public string Path { get; set; } = "/";

        [JsonPropertyName("expirationDate")]
        public double? ExpirationDate { get; set; }

        [JsonPropertyName("httpOnly")]
        public bool HttpOnly { get; set; }

        [JsonPropertyName("secure")]
        public bool Secure { get; set; }

        [JsonPropertyName("sameSite")]
        public string SameSite { get; set; } = "Lax";

        [JsonPropertyName("session")]
        public bool Session { get; set; }

        [JsonPropertyName("hostOnly")]
        public bool HostOnly { get; set; }
    }
}
