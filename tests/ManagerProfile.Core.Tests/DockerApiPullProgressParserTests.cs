using ManagerProfile.Core.Phones;

namespace ManagerProfile.Core.Tests;

public sealed class DockerApiPullProgressParserTests
{
    [Fact]
    public void SplitImageReference_AndBuildUri_HandlesTagsPortsMissingTagAndDigest()
    {
        Assert.Equal(("redroid/redroid", "12.0.0_64only-latest"),
            DockerApiPullProgressParser.SplitImageReference("redroid/redroid:12.0.0_64only-latest"));

        Assert.Equal(("redroid/redroid", "latest"),
            DockerApiPullProgressParser.SplitImageReference("redroid/redroid"));

        Assert.Equal(("ubuntu", "latest"),
            DockerApiPullProgressParser.SplitImageReference("ubuntu"));

        Assert.Equal(("localhost:5000/org/redroid", "13.0"),
            DockerApiPullProgressParser.SplitImageReference("localhost:5000/org/redroid:13.0"));

        Assert.Equal(("localhost:5000/org/redroid", "latest"),
            DockerApiPullProgressParser.SplitImageReference("localhost:5000/org/redroid"));

        Assert.Equal(("redroid/redroid@sha256:abcdef", ""),
            DockerApiPullProgressParser.SplitImageReference("redroid/redroid@sha256:abcdef"));

        var uri = DockerApiPullProgressParser.BuildCreateImageUri("redroid/redroid:12.0.0_64only-latest");
        Assert.Equal("/images/create", uri.AbsolutePath);
        Assert.Contains("fromImage=redroid%2Fredroid", uri.Query, StringComparison.Ordinal);
        Assert.Contains("tag=12.0.0_64only-latest", uri.Query, StringComparison.Ordinal);

        var digestUri = DockerApiPullProgressParser.BuildCreateImageUri("redroid/redroid@sha256:abcdef");
        Assert.DoesNotContain("tag=", digestUri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public void TryParseLine_ParsesFullNdjsonSequence_WithDownloadAndExtractWeights_AndSpeed()
    {
        var clock = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
        var parser = new DockerApiPullProgressParser(() => clock);

        // Non-layer metadata lines must be ignored so tag id doesn't inflate TotalLayers.
        Assert.False(parser.TryParseLine("""{"status":"Pulling from redroid/redroid","id":"12.0.0_64only-latest"}""", out _));
        Assert.False(parser.TryParseLine("""{"status":"Digest: sha256:1234"}""", out _));
        Assert.False(parser.TryParseLine("not-json", out _));

        // Queued layers with no byte totals -> indeterminate (never frozen static 0%).
        Assert.True(parser.TryParseLine("""{"status":"Pulling fs layer","id":"5c0109100969"}""", out var s1));
        Assert.True(parser.TryParseLine("""{"status":"Waiting","id":"aaaaaaaaaaaa"}""", out var s2));
        Assert.True(s1.IsIndeterminate);
        Assert.True(s2.IsIndeterminate);
        Assert.Equal(2, s2.TotalLayers);
        Assert.Equal(0, s2.CompletedLayers);

        // Layer 1 starts downloading (anchor clock).
        Assert.True(parser.TryParseLine("""{"status":"Downloading","id":"5c0109100969","progressDetail":{"current":104857600,"total":209715200}}""", out var d1));
        Assert.False(d1.IsIndeterminate);
        Assert.Equal(104_857_600L, d1.DownloadedBytes);
        Assert.Equal(209_715_200L, d1.TotalBytes);

        // 1 second later, Layer 1 reaches 150 MiB, Layer 2 already exists.
        clock = clock.AddSeconds(1);
        Assert.True(parser.TryParseLine("""{"status":"Already exists","id":"aaaaaaaaaaaa"}""", out _));
        Assert.True(parser.TryParseLine("""{"status":"Downloading","id":"5c0109100969","progressDetail":{"current":157286400,"total":209715200}}""", out var d2));
        Assert.NotNull(d2.SpeedBytesPerSecond);
        Assert.True(d2.SpeedBytesPerSecond!.Value > 40 * 1_048_576d);
        Assert.Contains("MB/s", d2.Message, StringComparison.Ordinal);
        Assert.InRange(d2.Percentage, d1.Percentage, 100d);

        // Verifying Checksum -> Download complete -> Extracting (85..100%) -> Pull complete.
        Assert.True(parser.TryParseLine("""{"status":"Verifying Checksum","id":"5c0109100969"}""", out var v1));
        Assert.True(parser.TryParseLine("""{"status":"Download complete","id":"5c0109100969"}""", out var dc));
        Assert.InRange(v1.Percentage, 90d, 100d);
        Assert.Equal(dc.Percentage, v1.Percentage);

        Assert.True(parser.TryParseLine("""{"status":"Extracting","id":"5c0109100969","progressDetail":{"current":104857600,"total":209715200}}""", out var ex));
        Assert.True(ex.Percentage > dc.Percentage);
        Assert.Contains("giải nén", ex.Message, StringComparison.OrdinalIgnoreCase);

        Assert.True(parser.TryParseLine("""{"status":"Pull complete","id":"5c0109100969"}""", out var done));
        Assert.Equal(100d, done.Percentage);
        Assert.Equal(2, done.CompletedLayers);
        Assert.False(done.IsIndeterminate);

        Assert.True(parser.TryParseLine("""{"status":"Status: Downloaded newer image for redroid/redroid:12.0.0_64only-latest"}""", out var statusDone));
        Assert.Equal(100d, statusDone.Percentage);
    }

    [Fact]
    public void TryParseLine_ReportsErrorsFromErrorAndErrorDetail_InVietnamese()
    {
        var parser = new DockerApiPullProgressParser();

        Assert.True(parser.TryParseLine("""{"error":"manifest unknown","errorDetail":{"message":"manifest unknown"}}""", out var err1));
        Assert.True(err1.HasError);
        Assert.Contains("Lỗi từ Docker Engine API", err1.Message, StringComparison.Ordinal);
        Assert.Contains("manifest unknown", err1.ErrorMessage, StringComparison.Ordinal);

        Assert.True(parser.TryParseLine("""{"errorDetail":{"message":"no space left on device"}}""", out var err2));
        Assert.True(err2.HasError);
        Assert.Contains("no space left on device", err2.ErrorMessage, StringComparison.Ordinal);
    }
}
