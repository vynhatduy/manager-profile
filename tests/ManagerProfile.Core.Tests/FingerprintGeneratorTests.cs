using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Tests;

public sealed class FingerprintGeneratorTests
{
    private readonly FingerprintGenerator _generator = new();

    [Fact]
    public void Generate_IsStrictlyDeterministicForSameSeedOsAndEngine()
    {
        var options = new FingerprintGenerationOptions(
            Seed: "alpha-seed-2026",
            TargetOs: FingerprintOs.Windows,
            EngineType: BrowserEngineType.Chrome,
            BrowserVersion: "131.0.6778.108",
            Timezone: "Asia/Ho_Chi_Minh",
            Locale: "vi-VN",
            WebRtcPolicy: WebRtcPolicy.DisableNonProxiedUdp);

        var first = _generator.Generate(options);
        var second = _generator.Generate(options);

        Assert.Equal(first.ToJson(), second.ToJson());
        Assert.Equal("vi-VN,vi;q=0.9,en-US;q=0.8,en;q=0.7", first.AcceptLanguage);
    }

    [Fact]
    public void Generate_FuzzMatrix_NeverProducesContradictoryCombinations()
    {
        var allowedMemory = new HashSet<int> { 2, 4, 8, 16 };
        var oses = Enum.GetValues<FingerprintOs>();
        var engines = Enum.GetValues<BrowserEngineType>();
        var distinctRenderers = new HashSet<string>();
        var distinctCanvasSeeds = new HashSet<double>();

        for (var i = 0; i < 300; i++)
        {
            var seed = $"fuzz-seed-{i:D4}";
            foreach (var os in oses)
            {
                foreach (var engine in engines)
                {
                    var fp = _generator.Generate(new FingerprintGenerationOptions(seed, os, engine));
                    var violations = FingerprintConsistencyValidator.Validate(fp);
                    Assert.True(
                        violations.Count == 0,
                        $"Inconsistent fingerprint for ({seed}, {os}, {engine}): {string.Join(" | ", violations)}");

                    Assert.Contains(fp.DeviceMemoryGb, allowedMemory);
                    distinctRenderers.Add(fp.WebGl.Renderer);
                    distinctCanvasSeeds.Add(fp.Noise.CanvasNoiseSeed);

                    if (os == FingerprintOs.Windows)
                    {
                        Assert.DoesNotContain("Apple", fp.WebGl.Renderer, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("Metal", fp.WebGl.Renderer, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("Mesa", fp.WebGl.Renderer, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("SF Pro Text", fp.Fonts);
                        Assert.DoesNotContain("Ubuntu", fp.Fonts);
                    }
                    else if (os == FingerprintOs.MacOS)
                    {
                        Assert.DoesNotContain("Direct3D", fp.WebGl.Renderer, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("Mesa", fp.WebGl.Renderer, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("Segoe UI", fp.Fonts);
                        Assert.DoesNotContain("DejaVu Sans", fp.Fonts);
                    }
                    else if (os == FingerprintOs.Linux)
                    {
                        Assert.DoesNotContain("Apple", fp.WebGl.Renderer, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("Metal", fp.WebGl.Renderer, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("Direct3D", fp.WebGl.Renderer, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("Segoe UI", fp.Fonts);
                        Assert.DoesNotContain("Menlo", fp.Fonts);
                    }
                }
            }
        }

        Assert.True(distinctRenderers.Count >= 10, "Expected diverse WebGL renderers across seeds.");
        Assert.True(distinctCanvasSeeds.Count > 100, "Expected diverse canvas noise seeds.");
    }

    [Fact]
    public void ConsistencyValidator_CatchesContradictoryCombinations()
    {
        var winApple = _generator.Generate(new FingerprintGenerationOptions("s1", FingerprintOs.Windows, BrowserEngineType.Chrome));
        winApple.WebGl = new WebGlFingerprint("Google Inc. (Apple)", "ANGLE (Apple, ANGLE Metal Renderer: Apple M2, Unspecified Version)", "Google Inc. (Apple)", "Apple M2");
        Assert.NotEmpty(FingerprintConsistencyValidator.Validate(winApple));

        var macWinFont = _generator.Generate(new FingerprintGenerationOptions("s2", FingerprintOs.MacOS, BrowserEngineType.Chrome));
        macWinFont.Fonts = [.. macWinFont.Fonts, "Segoe UI"];
        Assert.NotEmpty(FingerprintConsistencyValidator.Validate(macWinFont));

        var badMemory = _generator.Generate(new FingerprintGenerationOptions("s3", FingerprintOs.Linux, BrowserEngineType.Brave));
        badMemory.DeviceMemoryGb = 6;
        Assert.NotEmpty(FingerprintConsistencyValidator.Validate(badMemory));

        var linuxDirect3d = _generator.Generate(new FingerprintGenerationOptions("s4", FingerprintOs.Linux, BrowserEngineType.Chrome));
        linuxDirect3d.WebGl = new WebGlFingerprint("Google Inc. (NVIDIA)", "Direct3D11", "Google Inc. (NVIDIA)", "Direct3D11");
        Assert.NotEmpty(FingerprintConsistencyValidator.Validate(linuxDirect3d));

        var badNoise = _generator.Generate(new FingerprintGenerationOptions("s5", FingerprintOs.Windows, BrowserEngineType.Edge));
        badNoise.Noise = new NoiseFingerprint(0.0, double.NaN, 1.0);
        Assert.NotEmpty(FingerprintConsistencyValidator.Validate(badNoise));

        var portableClaimsChrome = _generator.Generate(new FingerprintGenerationOptions("s6", FingerprintOs.Windows, BrowserEngineType.PortableChromium));
        portableClaimsChrome.SecChUa = portableClaimsChrome.SecChUa.Replace("\"Chromium\"", "\"Google Chrome\"", StringComparison.Ordinal);
        Assert.NotEmpty(FingerprintConsistencyValidator.Validate(portableClaimsChrome));
    }

    [Fact]
    public void ConsistencyValidator_NoiseZeroMeansReal_AndOutOfRangeRejected()
    {
        var real = _generator.Generate(new FingerprintGenerationOptions("real-seed", FingerprintOs.Windows, BrowserEngineType.PortableChromium));
        real.Noise = new NoiseFingerprint(0.0, 0.0, 0.0);
        Assert.Empty(FingerprintConsistencyValidator.Validate(real));

        var negative = _generator.Generate(new FingerprintGenerationOptions("neg-seed", FingerprintOs.Windows, BrowserEngineType.PortableChromium));
        negative.Noise = new NoiseFingerprint(-0.1, 0.5, 0.5);
        Assert.NotEmpty(FingerprintConsistencyValidator.Validate(negative));

        var tooBig = _generator.Generate(new FingerprintGenerationOptions("big-seed", FingerprintOs.Windows, BrowserEngineType.PortableChromium));
        tooBig.Noise = new NoiseFingerprint(0.5, 1.0, 0.5);
        Assert.NotEmpty(FingerprintConsistencyValidator.Validate(tooBig));
    }

    [Fact]
    public void FingerprintProfile_JsonRoundTrip_PreservesAllValuesAndValidity()
    {
        var original = _generator.Generate(new FingerprintGenerationOptions(
            Seed: "roundtrip-seed",
            TargetOs: FingerprintOs.MacOS,
            EngineType: BrowserEngineType.CocCoc,
            BrowserVersion: "128.0.6613.138",
            Timezone: "Asia/Bangkok",
            Locale: "en-US",
            WebRtcPolicy: WebRtcPolicy.ProxyOnly));

        var json = original.ToJson();
        var deserialized = FingerprintProfile.FromJson(json);

        Assert.Equal(json, deserialized.ToJson());
        Assert.Empty(FingerprintConsistencyValidator.Validate(deserialized));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Generate_RejectsEmptySeed(string seed)
    {
        Assert.Throws<ArgumentException>(() =>
            _generator.Generate(new FingerprintGenerationOptions(seed, FingerprintOs.Windows, BrowserEngineType.Chrome)));
    }

    [Fact]
    public void Generate_UsesCorrectAcceptLanguageForEnglishAndSimpleLocale()
    {
        var en = _generator.Generate(new FingerprintGenerationOptions("lang-1", FingerprintOs.Windows, BrowserEngineType.Chrome, Locale: "en-US"));
        var fr = _generator.Generate(new FingerprintGenerationOptions("lang-2", FingerprintOs.Linux, BrowserEngineType.Chrome, Locale: "fr"));

        Assert.Equal("en-US,en;q=0.9", en.AcceptLanguage);
        Assert.Equal("fr,en-US;q=0.8,en;q=0.7", fr.AcceptLanguage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Auto")]
    [InlineData("  auto  ")]
    public void Generate_DirectOrAutoTimezoneAndLocale_NeverHardcodesUtcOrEnUs(string? input)
    {
        var fp = _generator.Generate(new FingerprintGenerationOptions(
            Seed: "direct-auto-seed",
            TargetOs: FingerprintOs.Linux,
            EngineType: BrowserEngineType.PortableChromium,
            Timezone: input,
            Locale: input));

        Assert.Equal(string.Empty, fp.Timezone);
        Assert.Equal(string.Empty, fp.Locale);
        Assert.Equal(string.Empty, fp.AcceptLanguage);
        Assert.NotEqual("UTC", fp.Timezone);
        Assert.Empty(FingerprintConsistencyValidator.Validate(fp));
    }

    [Fact]
    public void TimezoneLocaleHelper_NormalizesAndSelectsFirstNonAutoValue()
    {
        Assert.True(TimezoneLocaleHelper.IsAutoOrEmpty(null));
        Assert.True(TimezoneLocaleHelper.IsAutoOrEmpty(""));
        Assert.True(TimezoneLocaleHelper.IsAutoOrEmpty("  AUTO "));
        Assert.False(TimezoneLocaleHelper.IsAutoOrEmpty("Asia/Ho_Chi_Minh"));

        Assert.Equal(string.Empty, TimezoneLocaleHelper.NormalizeForStorage("Auto"));
        Assert.Equal("Europe/Berlin", TimezoneLocaleHelper.NormalizeForStorage(" Europe/Berlin "));

        Assert.Equal(
            "Asia/Ho_Chi_Minh",
            TimezoneLocaleHelper.FirstNonEmptyNonAuto("Auto", "  ", "Asia/Ho_Chi_Minh", "UTC"));
        Assert.Null(TimezoneLocaleHelper.FirstNonEmptyNonAuto(null, "", "Auto"));
    }
}
