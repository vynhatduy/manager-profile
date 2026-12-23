using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Fingerprint;

public sealed class FingerprintGenerator : IFingerprintGenerator
{
    public FingerprintProfile Generate(FingerprintGenerationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Seed))
        {
            throw new ArgumentException("Fingerprint seed cannot be empty.", nameof(options));
        }

        if (!Enum.IsDefined(options.TargetOs))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.TargetOs, "Unsupported target OS.");
        }

        if (!Enum.IsDefined(options.EngineType))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.EngineType, "Unsupported browser engine type.");
        }

        if (!Enum.IsDefined(options.WebRtcPolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.WebRtcPolicy, "Unsupported WebRTC policy.");
        }

        var normalizedSeed = options.Seed.Trim();
        var preset = HardwarePresets.GetPreset(options.TargetOs);
        var browserVersion = ResolveBrowserVersion(options.EngineType, options.BrowserVersion);
        var majorVersion = ExtractMajorVersion(browserVersion);

        var rng = CreateDeterministicPrng(normalizedSeed, options.TargetOs, options.EngineType, browserVersion);
        var screen = preset.Screens[rng.NextInt(preset.Screens.Count)];
        var webGl = preset.WebGls[rng.NextInt(preset.WebGls.Count)];
        var (cores, memoryGb) = preset.ComputeProfiles[rng.NextInt(preset.ComputeProfiles.Count)];
        var fonts = SelectFonts(preset, ref rng);
        var noise = new NoiseFingerprint(
            CanvasNoiseSeed: rng.NextOpenUnitDouble(),
            AudioNoiseSeed: rng.NextOpenUnitDouble(),
            ClientRectsNoiseSeed: rng.NextOpenUnitDouble());

        var brands = BuildBrands(options.EngineType, majorVersion);
        var secChUa = string.Join(", ", brands.Select(b => $"\"{b.Brand}\";v=\"{b.Version}\""));
        var userAgent = BuildUserAgent(preset.UserAgentOsToken, options.EngineType, browserVersion);
        var locale = TimezoneLocaleHelper.NormalizeForStorage(options.Locale);
        var timezone = TimezoneLocaleHelper.NormalizeForStorage(options.Timezone);
        var acceptLanguage = string.IsNullOrEmpty(locale) ? string.Empty : BuildAcceptLanguage(locale);

        var profile = new FingerprintProfile
        {
            Seed = normalizedSeed,
            TargetOs = options.TargetOs,
            EngineType = options.EngineType,
            BrowserMajorVersion = majorVersion,
            BrowserVersion = browserVersion,
            UserAgent = userAgent,
            NavigatorPlatform = preset.NavigatorPlatform,
            SecChUa = secChUa,
            SecChUaPlatform = preset.SecChUaPlatform,
            SecChUaMobile = "?0",
            SecChUaBrands = brands,
            Screen = screen,
            WebGl = webGl,
            Noise = noise,
            Fonts = fonts,
            HardwareConcurrency = cores,
            DeviceMemoryGb = memoryGb,
            WebRtcPolicy = options.WebRtcPolicy,
            Timezone = timezone,
            Locale = locale,
            AcceptLanguage = acceptLanguage,
        };

        var violations = FingerprintConsistencyValidator.Validate(profile);
        if (violations.Count > 0)
        {
            throw new InvalidOperationException($"Generated inconsistent fingerprint: {string.Join("; ", violations)}");
        }

        return profile;
    }

    private static string ResolveBrowserVersion(BrowserEngineType engineType, string? requestedVersion)
    {
        if (!string.IsNullOrWhiteSpace(requestedVersion))
        {
            var parsed = BrowserVersionParser.Parse(requestedVersion);
            if (!string.IsNullOrWhiteSpace(parsed))
            {
                return parsed;
            }
        }

        return HardwarePresets.DefaultBrowserVersions[engineType];
    }

    private static int ExtractMajorVersion(string version)
    {
        var dotIndex = version.IndexOf('.');
        var majorText = dotIndex > 0 ? version[..dotIndex] : version;
        return int.TryParse(majorText, out var major) && major > 0 ? major : 131;
    }

    private static IReadOnlyList<FingerprintBrand> BuildBrands(BrowserEngineType engineType, int majorVersion)
    {
        var major = majorVersion.ToString();
        return engineType switch
        {
            BrowserEngineType.Chrome =>
            [
                new("Chromium", major),
                new("Google Chrome", major),
                new("Not_A Brand", "24"),
            ],
            BrowserEngineType.Edge =>
            [
                new("Chromium", major),
                new("Microsoft Edge", major),
                new("Not_A Brand", "24"),
            ],
            BrowserEngineType.Brave =>
            [
                new("Chromium", major),
                new("Brave", major),
                new("Not_A Brand", "24"),
            ],
            BrowserEngineType.CocCoc =>
            [
                new("Chromium", major),
                new("CocCoc", major),
                new("Not_A Brand", "24"),
            ],
            BrowserEngineType.PortableChromium =>
            [
                new("Chromium", major),
                new("Not_A Brand", "24"),
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(engineType), engineType, "Unsupported browser engine."),
        };
    }

    private static string BuildUserAgent(string osToken, BrowserEngineType engineType, string browserVersion)
    {
        var baseUa = $"Mozilla/5.0 ({osToken}) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{browserVersion} Safari/537.36";
        return engineType switch
        {
            BrowserEngineType.Edge => $"{baseUa} Edg/{browserVersion}",
            BrowserEngineType.CocCoc => $"{baseUa} coc_coc_browser/{browserVersion}",
            _ => baseUa,
        };
    }

    private static IReadOnlyList<string> SelectFonts(HardwarePreset preset, ref SplitMix64 rng)
    {
        var fonts = new List<string>(preset.BaseFonts);
        foreach (var optional in preset.OptionalFonts)
        {
            if ((rng.NextUInt64() & 1UL) == 1UL)
            {
                fonts.Add(optional);
            }
        }

        fonts.Sort(StringComparer.Ordinal);
        return fonts;
    }

    private static string BuildAcceptLanguage(string locale)
    {
        var dash = locale.IndexOf('-');
        if (dash > 0)
        {
            var lang = locale[..dash];
            if (string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase))
            {
                return $"{locale},{lang};q=0.9";
            }

            return $"{locale},{lang};q=0.9,en-US;q=0.8,en;q=0.7";
        }

        return $"{locale},en-US;q=0.8,en;q=0.7";
    }

    private static SplitMix64 CreateDeterministicPrng(string seed, FingerprintOs os, BrowserEngineType engine, string version)
    {
        var material = Encoding.UTF8.GetBytes($"{seed}|{os}|{engine}|{version}");
        var digest = SHA256.HashData(material);
        var state = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, 8));
        return new SplitMix64(state);
    }

    private struct SplitMix64(ulong state)
    {
        private ulong _state = state;

        public ulong NextUInt64()
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public int NextInt(int exclusiveMax) => (int)(NextUInt64() % (ulong)exclusiveMax);

        public double NextOpenUnitDouble()
        {
            // Strict (0, 1) range using 53-bit mantissa precision.
            const double scale = 1.0 / ((1UL << 53) + 2UL);
            var mantissa = (NextUInt64() >> 11) + 1UL;
            return mantissa * scale;
        }
    }
}
