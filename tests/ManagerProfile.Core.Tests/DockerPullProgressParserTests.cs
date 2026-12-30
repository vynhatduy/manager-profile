using ManagerProfile.Core.Phones;

namespace ManagerProfile.Core.Tests;

public sealed class DockerPullProgressParserTests
{
    [Fact]
    public void ParseSizeToBytes_HandlesDecimalAndBinaryUnits_AndRejectsInvalid()
    {
        Assert.Equal(512L, DockerPullProgressParser.ParseSizeToBytes("512B"));
        Assert.Equal(1_500L, DockerPullProgressParser.ParseSizeToBytes("1.5kB"));
        Assert.Equal(1_024L, DockerPullProgressParser.ParseSizeToBytes("1KiB"));
        Assert.Equal(12_340_000L, DockerPullProgressParser.ParseSizeToBytes("12.34MB"));
        Assert.Equal(10_485_760L, DockerPullProgressParser.ParseSizeToBytes("10MiB"));
        Assert.Equal(1_250_000_000L, DockerPullProgressParser.ParseSizeToBytes("1.25GB"));
        Assert.Equal(1_073_741_824L, DockerPullProgressParser.ParseSizeToBytes("1GiB"));
        Assert.Null(DockerPullProgressParser.ParseSizeToBytes(""));
        Assert.Null(DockerPullProgressParser.ParseSizeToBytes("invalid"));
        Assert.Null(DockerPullProgressParser.ParseSizeToBytes("-5MB"));
    }

    [Fact]
    public void TryParseLine_TracksMultiLayerProgress_WithMonotonicBounds_AndAnsiStripping()
    {
        var parser = new DockerPullProgressParser();

        Assert.False(parser.TryParseLine("   ", out _));
        Assert.False(parser.TryParseLine("12.0.0_64only-latest: Pulling from redroid/redroid", out _));

        // Queue two layers
        Assert.True(parser.TryParseLine("aaaaaaaaaaaa: Pulling fs layer", out var s1));
        Assert.True(parser.TryParseLine("bbbbbbbbbbbb: Waiting", out var s2));
        Assert.Equal(0d, s1.Percentage);
        Assert.Equal(0d, s2.Percentage);
        Assert.Equal(2, s2.TotalLayers);
        Assert.Equal(0, s2.CompletedLayers);

        // Layer A downloads 50MB / 100MB, Layer B downloads 20MB / 100MB (with ANSI codes)
        Assert.True(parser.TryParseLine("\u001b[1Gaaaaaaaaaaaa: Downloading [====>     ]  50MB/100MB", out var s3));
        Assert.True(parser.TryParseLine("bbbbbbbbbbbb: Downloading [==>       ]  20MB/100MB", out var s4));
        Assert.Equal(200_000_000L, s4.TotalBytes);
        Assert.Equal(70_000_000L, s4.DownloadedBytes);
        Assert.InRange(s4.Percentage, s3.Percentage, 100d);
        Assert.Equal(26.2, s4.Percentage, precision: 1); // (0.75 * 70 / 200) * 100 = 26.25 -> 26.2 (ToEven)

        // Layer A completes download, verifies checksum, extracts halfway, then completes
        Assert.True(parser.TryParseLine("aaaaaaaaaaaa: Verifying Checksum", out var s5));
        Assert.True(parser.TryParseLine("aaaaaaaaaaaa: Download complete", out var s6));
        Assert.True(parser.TryParseLine("aaaaaaaaaaaa: Extracting [====>     ]  50MB/100MB", out var s7));
        Assert.True(s7.Percentage >= s6.Percentage && s7.Percentage <= 100d);
        Assert.True(s7.Percentage >= s5.Percentage);

        Assert.True(parser.TryParseLine("aaaaaaaaaaaa: Pull complete", out var s8));
        Assert.Equal(1, s8.CompletedLayers);
        Assert.Equal(2, s8.TotalLayers);
        Assert.InRange(s8.Percentage, 50d, 100d);

        // Complete layer B (and ignore late out-of-order regression line)
        Assert.True(parser.TryParseLine("bbbbbbbbbbbb: Pull complete", out var s9));
        Assert.Equal(100d, s9.Percentage);
        Assert.Equal(2, s9.CompletedLayers);

        Assert.True(parser.TryParseLine("bbbbbbbbbbbb: Downloading [> ]  1MB/100MB", out var s10));
        Assert.Equal(100d, s10.Percentage);
        Assert.Equal(2, s10.CompletedLayers);
    }

    [Fact]
    public void TryParseLine_HandlesZeroTotals_KbMbGb_AlreadyExists_AndStatusComplete()
    {
        var parser = new DockerPullProgressParser();

        Assert.True(parser.TryParseLine("111111111111: Downloading [> ]  0B/0B", out var zero));
        Assert.False(double.IsNaN(zero.Percentage));
        Assert.False(double.IsInfinity(zero.Percentage));
        Assert.InRange(zero.Percentage, 0d, 100d);

        Assert.True(parser.TryParseLine("222222222222: Already exists", out var exists));
        Assert.InRange(exists.Percentage, 0d, 100d);
        Assert.Equal(1, exists.CompletedLayers);

        Assert.True(parser.TryParseLine("333333333333: Downloading [=====>]  512kB/1.5GB", out var mixed));
        Assert.Equal(1_500_000_000L, mixed.TotalBytes);
        Assert.InRange(mixed.Percentage, 0d, 100d);

        Assert.True(parser.TryParseLine("Status: Downloaded newer image for redroid/redroid:12.0.0_64only-latest", out var done));
        Assert.Equal(100d, done.Percentage);
    }
}
