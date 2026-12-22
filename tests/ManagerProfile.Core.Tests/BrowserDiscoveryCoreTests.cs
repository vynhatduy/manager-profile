using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Tests;

public sealed class BrowserDiscoveryCoreTests
{
    [Theory]
    [InlineData("Google Chrome 159.0.8154.107", "159.0.8154.107")]
    [InlineData("Microsoft Edge 131.0.2903.51 ", "131.0.2903.51")]
    [InlineData("Brave Browser 130.1.72.10\n", "130.1.72.10")]
    [InlineData("CocCoc 125.0.6422.142", "125.0.6422.142")]
    [InlineData("Chromium 130.0", "130.0")]
    [InlineData("warning: something\nChromium 132.0.6834.83", "132.0.6834.83")]
    [InlineData("no version here", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    public void BrowserVersionParser_ParsesExpectedVersion(string raw, string? expected)
    {
        Assert.Equal(expected, BrowserVersionParser.Parse(raw));
    }

    [Theory]
    [InlineData("https://example.com/chromium-130.zip", CoreArchiveFormat.Zip)]
    [InlineData("https://example.com/chromium-130.zip?token=abc#frag", CoreArchiveFormat.Zip)]
    [InlineData("https://example.com/chromium-130.tar.gz", CoreArchiveFormat.TarGz)]
    [InlineData("https://example.com/chromium-130.tgz", CoreArchiveFormat.TarGz)]
    [InlineData("https://example.com/chromium-130.tar.xz", CoreArchiveFormat.TarXz)]
    [InlineData("https://example.com/chromium-130.txz?download=1", CoreArchiveFormat.TarXz)]
    public void CoreArchiveFormatDetector_DetectsSupportedFormats(string url, CoreArchiveFormat expected)
    {
        Assert.Equal(expected, CoreArchiveFormatDetector.Detect(url));
    }

    [Theory]
    [InlineData("https://example.com/chromium-130.rar")]
    [InlineData("https://example.com/chromium-130.dmg")]
    [InlineData("https://example.com/chromium-130")]
    public void CoreArchiveFormatDetector_RejectsUnsupportedFormats(string url)
    {
        Assert.Throws<NotSupportedException>(() => CoreArchiveFormatDetector.Detect(url));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("130/../131")]
    [InlineData("130/linux")]
    [InlineData(@"130\linux")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("130 version")]
    [InlineData("")]
    public void CorePathSafety_SanitizeSegment_RejectsUnsafeValues(string input)
    {
        Assert.Throws<ArgumentException>(() => CorePathSafety.SanitizeSegment(input, "version"));
    }

    [Fact]
    public void CorePathSafety_NormalizeSha256_AcceptsPrefixAndUppercase()
    {
        var raw = "SHA256: " + new string('A', 64);
        Assert.Equal(new string('a', 64), CorePathSafety.NormalizeSha256(raw));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abcd")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public void CorePathSafety_NormalizeSha256_RejectsInvalidValues(string input)
    {
        Assert.Throws<ArgumentException>(() => CorePathSafety.NormalizeSha256(input));
    }

    [Fact]
    public void CorePathSafety_IsPathInsideDirectory_PreventsPrefixAndTraversalBypasses()
    {
        var root = Path.Combine(Path.GetTempPath(), "cores");
        Assert.True(CorePathSafety.IsPathInsideDirectory(Path.Combine(root, "v1", "chrome"), root));
        Assert.False(CorePathSafety.IsPathInsideDirectory(root, root));
        Assert.False(CorePathSafety.IsPathInsideDirectory(root + "_evil/file", root));
        Assert.False(CorePathSafety.IsPathInsideDirectory(Path.Combine(root, "..", "etc", "passwd"), root));
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.com/core.zip")]
    [InlineData("not-a-url")]
    public void CorePathSafety_ValidatePackage_RejectsNonHttpSchemes(string url)
    {
        var pkg = new CorePackageDescriptor
        {
            Name = "Portable Chromium",
            Version = "130.0.0",
            DownloadUrl = url,
        };

        Assert.Throws<ArgumentException>(() => CorePathSafety.ValidatePackage(pkg));
    }

    [Theory]
    [InlineData("/usr/bin/chrome")]
    [InlineData("../chrome")]
    [InlineData(@"C:\Windows\chrome.exe")]
    public void CorePathSafety_ValidatePackage_RejectsUnsafeRelativeExecutablePath(string relPath)
    {
        var pkg = new CorePackageDescriptor
        {
            Name = "Portable Chromium",
            Version = "130.0.0",
            DownloadUrl = "https://example.com/core.tar.gz",
            RelativeExecutablePath = relPath,
        };

        Assert.Throws<ArgumentException>(() => CorePathSafety.ValidatePackage(pkg));
    }
}
