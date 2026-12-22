using ManagerProfile.Infrastructure.CloudSync;

namespace ManagerProfile.Infra.Tests;

public sealed class AwsSigV4SignerTests
{
    [Fact]
    public void Sign_MatchesOfficialAwsS3GetObjectTestVector()
    {
        // Official AWS S3 Signature V4 documentation vector:
        // GET https://examplebucket.s3.amazonaws.com/test.txt with Range: bytes=0-9
        var timestamp = new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero);
        var uri = new Uri("https://examplebucket.s3.amazonaws.com/test.txt");
        var extraHeaders = new Dictionary<string, string>
        {
            ["Range"] = "bytes=0-9",
        };

        var result = AwsSigV4Signer.Sign(
            method: "GET",
            requestUri: uri,
            region: "us-east-1",
            service: "s3",
            accessKeyId: "AKIAIOSFODNN7EXAMPLE",
            secretAccessKey: "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
            timestampUtc: timestamp,
            payloadSha256: AwsSigV4Signer.EmptyPayloadSha256,
            extraHeaders: extraHeaders);

        var expectedCanonicalRequest =
            "GET\n" +
            "/test.txt\n" +
            "\n" +
            "host:examplebucket.s3.amazonaws.com\n" +
            "range:bytes=0-9\n" +
            "x-amz-content-sha256:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855\n" +
            "x-amz-date:20130524T000000Z\n" +
            "\n" +
            "host;range;x-amz-content-sha256;x-amz-date\n" +
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

        var expectedStringToSign =
            "AWS4-HMAC-SHA256\n" +
            "20130524T000000Z\n" +
            "20130524/us-east-1/s3/aws4_request\n" +
            "7344ae5b7ee6c3e7e6b0fe0640412a37625d1fbfff95c48bbb2dc43964946972";

        Assert.Equal(expectedCanonicalRequest, result.CanonicalRequest);
        Assert.Equal(expectedStringToSign, result.StringToSign);
        Assert.Equal("host;range;x-amz-content-sha256;x-amz-date", result.SignedHeaders);
        Assert.Equal("f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41", result.Signature);
        Assert.Equal(
            "AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/20130524/us-east-1/s3/aws4_request, SignedHeaders=host;range;x-amz-content-sha256;x-amz-date, Signature=f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41",
            result.AuthorizationHeader);
    }

    [Fact]
    public void CanonicalUriAndQuery_SortAndEncodePerRfc3986()
    {
        Assert.Equal("/bucket/my%20folder/file%2B1.tar.gz", AwsSigV4Signer.BuildCanonicalUri("/bucket/my folder/file+1.tar.gz"));
        Assert.Equal(
            "continuation-token=abc%2F1&list-type=2&max-keys=10&prefix=team%20a%2F",
            AwsSigV4Signer.BuildCanonicalQueryString("?prefix=team%20a%2F&max-keys=10&list-type=2&continuation-token=abc%2F1"));
    }
}
