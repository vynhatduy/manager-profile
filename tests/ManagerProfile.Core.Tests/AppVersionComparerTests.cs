using ManagerProfile.Core.Versioning;

namespace ManagerProfile.Core.Tests;

public sealed class AppVersionComparerTests
{
    [Theory]
    [InlineData("v1.1.0", "1.1.0")]
    [InlineData("V1.1.0+sha.abc123", "1.1.0")]
    [InlineData("  1.2.0-beta.1+build.42  ", "1.2.0-beta.1")]
    [InlineData("1.10.0", "1.10.0")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void Normalize_StripsPrefixAndBuildMetadata_Safely(string? raw, string expected)
    {
        Assert.Equal(expected, AppVersionComparer.Normalize(raw));
    }

    [Fact]
    public void Compare_AndIsNewer_FollowSemVerPrecedence()
    {
        Assert.True(AppVersionComparer.IsNewer("1.1.0", "1.0.0"));
        Assert.True(AppVersionComparer.IsNewer("1.10.0", "1.2.0"));
        Assert.True(AppVersionComparer.IsNewer("v1.10.0+deadbeef", "v1.2.0+cafebabe"));
        Assert.True(AppVersionComparer.IsNewer("1.2.0", "1.2.0-beta.1"));
        Assert.True(AppVersionComparer.IsNewer("1.2.0-beta.10", "1.2.0-beta.2"));
        Assert.True(AppVersionComparer.IsNewer("1.2.0-rc.1", "1.2.0-beta.9"));

        Assert.False(AppVersionComparer.IsNewer("1.2.0-beta.1", "1.2.0"));
        Assert.False(AppVersionComparer.IsNewer("1.1.0+sha", "v1.1.0"));
        Assert.False(AppVersionComparer.IsNewer("invalid", "1.0.0"));
        Assert.False(AppVersionComparer.IsNewer("1.0.0", "invalid"));
        Assert.False(AppVersionComparer.IsNewer(null, "1.0.0"));

        Assert.Equal(0, AppVersionComparer.Compare("v1.1.0", "1.1.0+sha"));
        Assert.True(AppVersionComparer.IsSameVersion("v1.1.0+abc", "1.1.0"));
        Assert.False(AppVersionComparer.IsSameVersion("1.1.0", "1.2.0"));
        Assert.False(AppVersionComparer.IsSameVersion("", ""));

        Assert.True(AppVersionComparer.Compare("1.0.0", "not-a-version") > 0);
        Assert.True(AppVersionComparer.Compare("not-a-version", "1.0.0") < 0);
        Assert.False(AppVersionComparer.TryCompare("bad", "1.0.0", out _));
    }

    [Theory]
    [InlineData("v1.2.0+abc", "1.2.0")]
    [InlineData("1.2.0-beta.1", "1.2.0-beta.1")]
    [InlineData("../../etc/passwd", "etc_passwd")]
    [InlineData("", "unknown")]
    [InlineData("   ", "unknown")]
    public void SanitizeForPath_PreventsPathTraversal(string raw, string expected)
    {
        var sanitized = AppVersionComparer.SanitizeForPath(raw);
        Assert.Equal(expected, sanitized);
        Assert.DoesNotContain('/', sanitized);
        Assert.DoesNotContain('\\', sanitized);
        Assert.DoesNotContain("..", sanitized, StringComparison.Ordinal);
    }
}
