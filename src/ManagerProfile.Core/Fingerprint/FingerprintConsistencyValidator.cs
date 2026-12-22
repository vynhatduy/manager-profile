using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Fingerprint;

public static class FingerprintConsistencyValidator
{
    public static IReadOnlyList<string> Validate(FingerprintProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(profile.Seed))
        {
            errors.Add("Seed cannot be empty.");
        }

        if (!HardwarePresets.AllowedDeviceMemoryValues.Contains(profile.DeviceMemoryGb))
        {
            errors.Add($"DeviceMemoryGb ({profile.DeviceMemoryGb}) must be one of: 2, 4, 8, 16.");
        }

        if (profile.HardwareConcurrency < 2 || profile.HardwareConcurrency > 32 || profile.HardwareConcurrency % 2 != 0)
        {
            errors.Add($"HardwareConcurrency ({profile.HardwareConcurrency}) must be an even value between 2 and 32.");
        }

        ValidateOsConsistency(profile, errors);
        ValidateWebGlConsistency(profile, errors);
        ValidateFontsConsistency(profile, errors);
        ValidateEngineConsistency(profile, errors);
        ValidateScreen(profile.Screen, errors);
        ValidateNoise(profile.Noise, errors);

        if (!profile.SecChUa.Contains($"v=\"{profile.BrowserMajorVersion}\"", StringComparison.Ordinal))
        {
            errors.Add($"SecChUa '{profile.SecChUa}' does not match BrowserMajorVersion {profile.BrowserMajorVersion}.");
        }

        if (!profile.UserAgent.Contains($"Chrome/{profile.BrowserVersion}", StringComparison.Ordinal))
        {
            errors.Add($"UserAgent '{profile.UserAgent}' does not match BrowserVersion '{profile.BrowserVersion}'.");
        }

        if (profile.SecChUaMobile != "?0")
        {
            errors.Add($"Desktop fingerprint SecChUaMobile must be '?0', got '{profile.SecChUaMobile}'.");
        }

        return errors;
    }

    private static void ValidateOsConsistency(FingerprintProfile profile, List<string> errors)
    {
        switch (profile.TargetOs)
        {
            case FingerprintOs.Windows:
                if (profile.NavigatorPlatform != "Win32")
                    errors.Add($"Windows requires NavigatorPlatform 'Win32', got '{profile.NavigatorPlatform}'.");
                if (profile.SecChUaPlatform != "\"Windows\"")
                    errors.Add($"Windows requires SecChUaPlatform '\"Windows\"', got '{profile.SecChUaPlatform}'.");
                if (!profile.UserAgent.Contains("Windows NT 10.0; Win64; x64", StringComparison.Ordinal))
                    errors.Add("Windows UserAgent must contain 'Windows NT 10.0; Win64; x64'.");
                break;

            case FingerprintOs.MacOS:
                if (profile.NavigatorPlatform != "MacIntel")
                    errors.Add($"macOS requires NavigatorPlatform 'MacIntel', got '{profile.NavigatorPlatform}'.");
                if (profile.SecChUaPlatform != "\"macOS\"")
                    errors.Add($"macOS requires SecChUaPlatform '\"macOS\"', got '{profile.SecChUaPlatform}'.");
                if (!profile.UserAgent.Contains("Macintosh; Intel Mac OS X 10_15_7", StringComparison.Ordinal))
                    errors.Add("macOS UserAgent must contain 'Macintosh; Intel Mac OS X 10_15_7'.");
                break;

            case FingerprintOs.Linux:
                if (profile.NavigatorPlatform != "Linux x86_64")
                    errors.Add($"Linux requires NavigatorPlatform 'Linux x86_64', got '{profile.NavigatorPlatform}'.");
                if (profile.SecChUaPlatform != "\"Linux\"")
                    errors.Add($"Linux requires SecChUaPlatform '\"Linux\"', got '{profile.SecChUaPlatform}'.");
                if (!profile.UserAgent.Contains("X11; Linux x86_64", StringComparison.Ordinal))
                    errors.Add("Linux UserAgent must contain 'X11; Linux x86_64'.");
                break;

            default:
                errors.Add($"Unsupported TargetOs: {profile.TargetOs}.");
                break;
        }
    }

    private static void ValidateWebGlConsistency(FingerprintProfile profile, List<string> errors)
    {
        var combined = $"{profile.WebGl.Vendor} {profile.WebGl.Renderer} {profile.WebGl.UnmaskedVendor} {profile.WebGl.UnmaskedRenderer}";

        if (string.IsNullOrWhiteSpace(profile.WebGl.Vendor) || string.IsNullOrWhiteSpace(profile.WebGl.Renderer))
        {
            errors.Add("WebGL Vendor and Renderer must be non-empty.");
            return;
        }

        switch (profile.TargetOs)
        {
            case FingerprintOs.Windows:
                if (ContainsAny(combined, "Apple", "Metal", "Mesa"))
                    errors.Add($"Windows WebGL cannot expose Apple/Metal/Mesa: '{combined}'.");
                break;
            case FingerprintOs.MacOS:
                if (ContainsAny(combined, "Direct3D", "D3D11", "Mesa"))
                    errors.Add($"macOS WebGL cannot expose Direct3D/D3D11/Mesa: '{combined}'.");
                break;
            case FingerprintOs.Linux:
                if (ContainsAny(combined, "Apple", "Metal", "Direct3D", "D3D11"))
                    errors.Add($"Linux WebGL cannot expose Apple/Metal/Direct3D/D3D11: '{combined}'.");
                break;
        }
    }

    private static void ValidateFontsConsistency(FingerprintProfile profile, List<string> errors)
    {
        if (profile.Fonts.Count == 0)
        {
            errors.Add("Fonts list cannot be empty.");
            return;
        }

        var fontSet = new HashSet<string>(profile.Fonts, StringComparer.OrdinalIgnoreCase);
        var forbidden = profile.TargetOs switch
        {
            FingerprintOs.Windows => HardwarePresets.MacExclusiveFonts.Concat(HardwarePresets.LinuxExclusiveFonts),
            FingerprintOs.MacOS => HardwarePresets.WindowsExclusiveFonts.Concat(HardwarePresets.LinuxExclusiveFonts),
            FingerprintOs.Linux => HardwarePresets.WindowsExclusiveFonts.Concat(HardwarePresets.MacExclusiveFonts),
            _ => [],
        };

        foreach (var font in forbidden)
        {
            if (fontSet.Contains(font))
            {
                errors.Add($"OS '{profile.TargetOs}' cannot include foreign exclusive font '{font}'.");
            }
        }
    }

    private static void ValidateEngineConsistency(FingerprintProfile profile, List<string> errors)
    {
        switch (profile.EngineType)
        {
            case BrowserEngineType.Chrome:
                if (!profile.SecChUa.Contains("\"Google Chrome\"", StringComparison.Ordinal))
                    errors.Add("Chrome SecChUa must include '\"Google Chrome\"'.");
                if (profile.UserAgent.Contains("Edg/", StringComparison.Ordinal) || profile.UserAgent.Contains("coc_coc_browser/", StringComparison.Ordinal))
                    errors.Add("Chrome UserAgent must not contain Edge or CocCoc tokens.");
                break;
            case BrowserEngineType.Edge:
                if (!profile.UserAgent.Contains("Edg/", StringComparison.Ordinal))
                    errors.Add("Edge UserAgent must contain 'Edg/'.");
                if (!profile.SecChUa.Contains("\"Microsoft Edge\"", StringComparison.Ordinal))
                    errors.Add("Edge SecChUa must include '\"Microsoft Edge\"'.");
                break;
            case BrowserEngineType.Brave:
                if (!profile.SecChUa.Contains("\"Brave\"", StringComparison.Ordinal))
                    errors.Add("Brave SecChUa must include '\"Brave\"'.");
                break;
            case BrowserEngineType.CocCoc:
                if (!profile.UserAgent.Contains("coc_coc_browser/", StringComparison.Ordinal))
                    errors.Add("CocCoc UserAgent must contain 'coc_coc_browser/'.");
                if (!profile.SecChUa.Contains("\"CocCoc\"", StringComparison.Ordinal))
                    errors.Add("CocCoc SecChUa must include '\"CocCoc\"'.");
                break;
            case BrowserEngineType.PortableChromium:
                if (profile.SecChUa.Contains("\"Google Chrome\"", StringComparison.Ordinal))
                    errors.Add("PortableChromium SecChUa must not claim '\"Google Chrome\"'.");
                break;
        }
    }

    private static void ValidateScreen(ScreenFingerprint screen, List<string> errors)
    {
        if (screen.Width < 800 || screen.Height < 600)
            errors.Add($"Screen dimensions too small: {screen.Width}x{screen.Height}.");
        if (screen.AvailWidth <= 0 || screen.AvailWidth > screen.Width ||
            screen.AvailHeight <= 0 || screen.AvailHeight > screen.Height)
            errors.Add($"Screen avail dimensions invalid: {screen.AvailWidth}x{screen.AvailHeight} within {screen.Width}x{screen.Height}.");
        if (screen.ColorDepth != 24 || screen.PixelDepth != 24)
            errors.Add($"ColorDepth/PixelDepth must be 24, got {screen.ColorDepth}/{screen.PixelDepth}.");
        if (screen.DevicePixelRatio < 1.0 || double.IsNaN(screen.DevicePixelRatio) || double.IsInfinity(screen.DevicePixelRatio))
            errors.Add($"DevicePixelRatio invalid: {screen.DevicePixelRatio}.");
    }

    private static void ValidateNoise(NoiseFingerprint noise, List<string> errors)
    {
        if (!IsValidNoise(noise.CanvasNoiseSeed) ||
            !IsValidNoise(noise.AudioNoiseSeed) ||
            !IsValidNoise(noise.ClientRectsNoiseSeed))
        {
            errors.Add("Noise seeds must be finite values in [0, 1); 0 means Real (no noise).");
        }
    }

    private static bool IsValidNoise(double value) =>
        double.IsFinite(value) && value >= 0.0 && value < 1.0;

    private static bool ContainsAny(string source, params string[] terms) =>
        terms.Any(term => source.Contains(term, StringComparison.OrdinalIgnoreCase));
}
