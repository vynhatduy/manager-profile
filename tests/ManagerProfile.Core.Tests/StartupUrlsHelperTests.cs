using ManagerProfile.Core.Launching;

namespace ManagerProfile.Core.Tests;

public sealed class StartupUrlsHelperTests
{
    [Fact]
    public void ParseLines_TrimsRemovesBlanksAndDeduplicates()
    {
        var input = "  https://example.com  \r\n\nhttps://openai.com\rhttps://example.com\n   ";
        var result = StartupUrlsHelper.ParseLines(input);
        Assert.Equal(["https://example.com", "https://openai.com"], result);
    }

    [Fact]
    public void Validate_AcceptsHttpHttps_AndRejectsUnsafeSchemesOrCliFlags()
    {
        var validErrors = StartupUrlsHelper.Validate([
            "http://localhost:8080/test?a=1",
            "https://example.com/path",
        ]);
        Assert.Empty(validErrors);

        var invalidErrors = StartupUrlsHelper.Validate([
            "javascript:alert(1)",
            "file:///etc/passwd",
            "--remote-debugging-port=9999",
            "example.com",
        ]);
        Assert.Equal(4, invalidErrors.Count);
        Assert.Contains(invalidErrors, e => e.Contains("dấu '-'", StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_FallsBackToLegacyStartupUrl_AndHandlesMalformedJson()
    {
        Assert.Equal(["https://legacy.example"], StartupUrlsHelper.Parse("[]", "https://legacy.example"));
        Assert.Equal(["https://legacy.example"], StartupUrlsHelper.Parse("{broken", "https://legacy.example"));
        Assert.Equal(
            ["https://one.example", "https://two.example"],
            StartupUrlsHelper.Parse("[\"https://one.example\",\"https://two.example\"]", "https://legacy.example"));
    }

    [Fact]
    public void SerializeAndMultiline_RoundTripCorrectly()
    {
        var urls = new[] { "https://a.example", "http://b.example/x?k=V" };
        var json = StartupUrlsHelper.Serialize(urls);
        var parsed = StartupUrlsHelper.Parse(json);
        Assert.Equal(urls, parsed);
        Assert.Equal($"https://a.example{Environment.NewLine}http://b.example/x?k=V", StartupUrlsHelper.ToMultilineText(parsed));
        Assert.Equal("https://a.example", StartupUrlsHelper.GetPrimaryUrl(parsed));
        Assert.Equal("[]", StartupUrlsHelper.Serialize([]));
        Assert.Null(StartupUrlsHelper.GetPrimaryUrl([]));
    }
}
