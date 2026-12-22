namespace ManagerProfile.Core.Proxies;

public static class CountryToLocaleMapper
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["US"] = "en-US",
        ["GB"] = "en-GB",
        ["CA"] = "en-CA",
        ["AU"] = "en-AU",
        ["NZ"] = "en-NZ",
        ["SG"] = "en-SG",
        ["PH"] = "en-PH",
        ["IN"] = "en-IN",
        ["VN"] = "vi-VN",
        ["JP"] = "ja-JP",
        ["KR"] = "ko-KR",
        ["CN"] = "zh-CN",
        ["TW"] = "zh-TW",
        ["HK"] = "zh-HK",
        ["TH"] = "th-TH",
        ["ID"] = "id-ID",
        ["MY"] = "ms-MY",
        ["DE"] = "de-DE",
        ["FR"] = "fr-FR",
        ["ES"] = "es-ES",
        ["IT"] = "it-IT",
        ["NL"] = "nl-NL",
        ["PT"] = "pt-PT",
        ["BR"] = "pt-BR",
        ["RU"] = "ru-RU",
        ["UA"] = "uk-UA",
        ["PL"] = "pl-PL",
        ["TR"] = "tr-TR",
    };

    public static string? Resolve(string? countryCode)
    {
        if (string.IsNullOrWhiteSpace(countryCode))
        {
            return null;
        }

        var normalized = countryCode.Trim().ToUpperInvariant();
        return Map.TryGetValue(normalized, out var locale) ? locale : $"en-{normalized}";
    }
}
