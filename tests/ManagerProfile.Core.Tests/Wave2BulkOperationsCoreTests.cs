using ManagerProfile.Core.Bulk;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Proxies;

namespace ManagerProfile.Core.Tests;

public sealed class Wave2BulkOperationsCoreTests
{
    [Fact]
    public void CsvRfc4180_ParsesQuotesCommasMultilineBom_AndTracksLineNumbers()
    {
        const string csv =
            "\uFEFFprofile_name,proxy,notes,cookie\r\n" +
            "\"Shop, \"\"VIP\"\"\",socks5://1.2.3.4:1080:u:p,\"Line 1\r\nLine 2\",\"[{\"\"name\"\":\"\"sid\"\",\"\"value\"\":\"\"a,b\"\"}]\"\r\n" +
            "PlainRow,http://5.6.7.8:8080,Simple note,\r\n";

        var rows = CsvRfc4180.ParseWithLineNumbers(csv);
        Assert.Equal(3, rows.Count);

        Assert.Equal(1, rows[0].LineNumber);
        Assert.Equal(["profile_name", "proxy", "notes", "cookie"], rows[0].Fields);

        Assert.Equal(2, rows[1].LineNumber);
        Assert.Equal("Shop, \"VIP\"", rows[1].Fields[0]);
        Assert.Equal("socks5://1.2.3.4:1080:u:p", rows[1].Fields[1]);
        Assert.Equal("Line 1\r\nLine 2", rows[1].Fields[2]);
        Assert.Equal("[{\"name\":\"sid\",\"value\":\"a,b\"}]", rows[1].Fields[3]);

        // Physical line after a 2-line quoted note is line 4.
        Assert.Equal(4, rows[2].LineNumber);
        Assert.Equal("PlainRow", rows[2].Fields[0]);
        Assert.Equal(string.Empty, rows[2].Fields[3]);
    }

    [Fact]
    public void CsvRfc4180_RoundTripsSerialization_AndRejectsMalformedQuotes()
    {
        string?[][] input =
        [
            ["Name", "Notes", "Tags"],
            ["Acc #1", "Hello, \"world\"\nNext line", "vip;eu"],
            ["Acc #2", "Simple", ""],
        ];

        var serialized = CsvRfc4180.Serialize(input);
        var parsed = CsvRfc4180.Parse(serialized);
        Assert.Equal(3, parsed.Count);
        Assert.Equal("Hello, \"world\"\nNext line", parsed[1][1]);
        Assert.Equal("vip;eu", parsed[1][2]);
        Assert.Equal(string.Empty, parsed[2][2]);

        var unclosed = "Name,Notes\n\"Broken,\"missing quote";
        var ex = Assert.Throws<FormatException>(() => CsvRfc4180.ParseWithLineNumbers(unclosed));
        Assert.Contains("Dòng 2", ex.Message, StringComparison.Ordinal);

        var trailing = "Name,Notes\n\"Good\"junk,note";
        var ex2 = Assert.Throws<FormatException>(() => CsvRfc4180.ParseWithLineNumbers(trailing));
        Assert.Contains("Dòng 2", ex2.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ProxyBulkParser_Format_RoundTripsAllSupportedTypes()
    {
        Assert.Equal(string.Empty, ProxyBulkParser.Format(null));
        Assert.Equal(string.Empty, ProxyBulkParser.Format(new ProxyServer { ProxyType = ProxyType.Direct, Host = "localhost", Port = 0 }));

        var withAuth = new ProxyServer { ProxyType = ProxyType.Socks5, Host = "10.0.0.1", Port = 1080, Username = "usr", Password = "pwd" };
        var formattedAuth = ProxyBulkParser.Format(withAuth);
        Assert.Equal("socks5://10.0.0.1:1080:usr:pwd", formattedAuth);
        Assert.True(ProxyBulkParser.TryParseLine(formattedAuth, out var reparsedAuth, out _));
        Assert.Equal(ProxyType.Socks5, reparsedAuth!.ProxyType);
        Assert.Equal("10.0.0.1", reparsedAuth.Host);
        Assert.Equal(1080, reparsedAuth.Port);
        Assert.Equal("usr", reparsedAuth.Username);
        Assert.Equal("pwd", reparsedAuth.Password);

        var noAuthIpv6 = new ProxyServer { ProxyType = ProxyType.Https, Host = "2001:db8::1", Port = 443 };
        var formattedV6 = ProxyBulkParser.Format(noAuthIpv6);
        Assert.Equal("https://[2001:db8::1]:443", formattedV6);
        Assert.True(ProxyBulkParser.TryParseLine(formattedV6, out var reparsedV6, out _));
        Assert.Equal("2001:db8::1", reparsedV6!.Host);
        Assert.Equal(443, reparsedV6.Port);
    }

    [Fact]
    public void BulkHelpers_FormatBytes_RetentionDays_AndSafeFileName()
    {
        Assert.Equal("512 B", StorageSizeFormatter.FormatBytes(512));
        Assert.Equal("1.5 KB", StorageSizeFormatter.FormatBytes(1536));
        Assert.Equal("2.00 MB", StorageSizeFormatter.FormatBytes(2L * 1024 * 1024));
        Assert.Equal("1.50 GB", StorageSizeFormatter.FormatBytes((long)(1.5 * 1024 * 1024 * 1024)));

        Assert.Equal(30, TrashSettings.ParseRetentionDays(null));
        Assert.Equal(30, TrashSettings.ParseRetentionDays("invalid"));
        Assert.Equal(30, TrashSettings.ParseRetentionDays("-5"));
        Assert.Equal(0, TrashSettings.ParseRetentionDays("0"));
        Assert.Equal(14, TrashSettings.ParseRetentionDays("14"));
        Assert.Equal(TrashSettings.MaxRetentionDays, TrashSettings.ParseRetentionDays("99999"));

        var id = Guid.Parse("12345678-abcd-ef01-2345-6789abcdef01");
        Assert.Equal("Shop_VN_01_12345678.json", SafeFileNameHelper.BuildCookieFileName("Shop VN / 01:", id, ".json"));
        Assert.Equal("profile_12345678.json", SafeFileNameHelper.BuildCookieFileName("///:::", id, "json"));
    }
}
