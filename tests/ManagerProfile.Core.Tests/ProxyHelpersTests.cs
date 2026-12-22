using ManagerProfile.Core.Proxies;

namespace ManagerProfile.Core.Tests;

public sealed class ProxyHelpersTests
{
    [Theory]
    [InlineData("US", "en-US")]
    [InlineData("vn", "vi-VN")]
    [InlineData("JP", "ja-JP")]
    [InlineData("GB", "en-GB")]
    [InlineData("DE", "de-DE")]
    [InlineData("XX", "en-XX")]
    [InlineData("", null)]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void CountryToLocaleMapper_ResolvesExpectedLocale(string? countryCode, string? expected)
    {
        Assert.Equal(expected, CountryToLocaleMapper.Resolve(countryCode));
    }
}
