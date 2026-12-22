using System.Text.Json;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Proxies;

namespace ManagerProfile.Infrastructure.Proxies;

public sealed class IpWhoIsGeoIpProvider : IGeoIpProvider
{
    private readonly string _endpointUrl;

    public IpWhoIsGeoIpProvider(string? endpointUrl = null)
    {
        _endpointUrl = string.IsNullOrWhiteSpace(endpointUrl) ? "https://ipwho.is/" : endpointUrl.Trim();
    }

    public async Task<GeoIpInfo> LookupAsync(HttpClient httpClient, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        using var response = await httpClient.GetAsync(_endpointUrl, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseResponse(json);
    }

    public static GeoIpInfo ParseResponse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("GeoIP response body is empty.");
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("GeoIP response must be a JSON object.");
        }

        if (root.TryGetProperty("success", out var successProp) && successProp.ValueKind == JsonValueKind.False)
        {
            var reason = root.TryGetProperty("message", out var msgProp) && msgProp.ValueKind == JsonValueKind.String
                ? msgProp.GetString()
                : "GeoIP lookup failed.";
            throw new InvalidOperationException(reason);
        }

        var ip = ReadString(root, "ip") ?? ReadString(root, "query");
        if (string.IsNullOrWhiteSpace(ip))
        {
            throw new FormatException("GeoIP response does not contain an IP field ('ip' or 'query').");
        }

        var countryCode = ReadString(root, "country_code") ?? ReadString(root, "countryCode");
        string? timezone = null;
        if (root.TryGetProperty("timezone", out var tzProp))
        {
            if (tzProp.ValueKind == JsonValueKind.String)
            {
                timezone = tzProp.GetString();
            }
            else if (tzProp.ValueKind == JsonValueKind.Object &&
                     tzProp.TryGetProperty("id", out var tzIdProp) &&
                     tzIdProp.ValueKind == JsonValueKind.String)
            {
                timezone = tzIdProp.GetString();
            }
        }

        var locale = CountryToLocaleMapper.Resolve(countryCode);
        return new GeoIpInfo(ip.Trim(), countryCode?.Trim().ToUpperInvariant(), timezone?.Trim(), locale);
    }

    private static string? ReadString(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }

        return null;
    }
}
