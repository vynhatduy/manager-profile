using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Launching;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Launching;

public sealed class ChromiumArgumentBuilder : IChromiumArgumentBuilder
{
    public IReadOnlyList<string> Build(ChromiumArgumentContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(context.UserDataDir))
        {
            throw new ArgumentException("UserDataDir cannot be empty.", nameof(context));
        }

        if (context.RemoteDebuggingPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(context), context.RemoteDebuggingPort, "RemoteDebuggingPort must be between 1 and 65535.");
        }

        if (context.LocalProxyPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(context), context.LocalProxyPort, "LocalProxyPort must be between 1 and 65535.");
        }

        if (!Enum.IsDefined(context.EngineType))
        {
            throw new ArgumentOutOfRangeException(nameof(context), context.EngineType, "Unsupported browser engine type.");
        }

        var isLinux = context.IsLinuxOverride ?? OperatingSystem.IsLinux();

        var args = new List<string>
        {
            $"--user-data-dir={context.UserDataDir}",
            "--profile-directory=Default",
            $"--remote-debugging-port={context.RemoteDebuggingPort}",
            "--remote-debugging-address=127.0.0.1",
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-sync",
            "--disable-session-crashed-bubble",
            "--disable-infobars",
            "--disable-background-networking",
            "--disable-component-update",
            "--disable-domain-reliability",
            "--disable-default-apps",
            "--metrics-recording-only",
            "--no-pings",
            "--disable-breakpad",
        };

        var disabledFeatures = new List<string>
        {
            "Translate",
            "OptimizationHints",
            "MediaRouter",
            "DialMediaRouteProvider",
            "BackForwardCache",
        };

        if (isLinux)
        {
            args.Add("--password-store=basic");
            if (context.ProfileId.HasValue && context.ProfileId.Value != Guid.Empty)
            {
                var shortId = context.ProfileId.Value.ToString("N")[..8];
                args.Add($"--class=ManagerProfile-{shortId}");
            }
        }

        if (context.LocalProxyPort.HasValue)
        {
            args.Add($"--proxy-server=http://127.0.0.1:{context.LocalProxyPort.Value}");
        }

        var validExtensions = context.ExtensionPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (validExtensions.Length > 0)
        {
            var joined = string.Join(',', validExtensions);
            args.Add($"--load-extension={joined}");
            args.Add($"--disable-extensions-except={joined}");
        }

        if (context.WindowBounds is not null)
        {
            args.Add($"--window-position={context.WindowBounds.X},{context.WindowBounds.Y}");
            args.Add($"--window-size={context.WindowBounds.Width},{context.WindowBounds.Height}");
        }

        if (context.Headless)
        {
            args.Add("--headless=new");
        }

        if (context.DisableSandbox)
        {
            args.Add("--no-sandbox");
        }

        if (context.DisableSetuidSandbox)
        {
            args.Add("--disable-setuid-sandbox");
        }

        if (isLinux || context.DisableDevShmUsage)
        {
            args.Add("--disable-dev-shm-usage");
        }

        switch (context.EngineType)
        {
            case BrowserEngineType.Brave:
                if (context.DisableBraveShieldsAndRewards)
                {
                    args.Add("--disable-brave-extension");
                    args.Add("--disable-brave-rewards-extension");
                    disabledFeatures.AddRange(["BraveRewards", "BraveShields", "BraveNews", "BraveWallet"]);
                }
                break;

            case BrowserEngineType.Edge:
                disabledFeatures.Add("msEdgeSidebarV2");
                break;

            case BrowserEngineType.Chrome:
            case BrowserEngineType.CocCoc:
                // System browsers do not support C++ --fingerprint* flags; runtime overrides go via CDP.
                break;

            case BrowserEngineType.PortableChromium:
                AddPortableAntidetectFlags(args, context.Fingerprint, context.BrowserVersion);
                break;
        }

        args.Add($"--disable-features={string.Join(',', disabledFeatures.Distinct(StringComparer.Ordinal))}");

        var effectiveLimits = context.ResourceLimits ?? new ResourceLimitConfig();
        AddResourceLimitFlags(args, effectiveLimits, hasExtensions: validExtensions.Length > 0);

        foreach (var extra in context.ExtraArguments)
        {
            if (!string.IsNullOrWhiteSpace(extra))
            {
                args.Add(extra.Trim());
            }
        }

        var seenUrls = new HashSet<string>(StringComparer.Ordinal);
        if (context.StartupUrls is { Count: > 0 })
        {
            foreach (var rawUrl in context.StartupUrls)
            {
                if (StartupUrlsHelper.IsValidHttpUrl(rawUrl))
                {
                    var trimmed = rawUrl.Trim();
                    if (seenUrls.Add(trimmed))
                    {
                        args.Add(trimmed);
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(context.StartUrl))
        {
            var trimmedStart = context.StartUrl.Trim();
            if (StartupUrlsHelper.IsValidHttpUrl(trimmedStart) && seenUrls.Add(trimmedStart))
            {
                args.Add(trimmedStart);
            }
        }

        return args;
    }

    public static bool ShouldAutoDisableSandboxOnLinux(
        bool isLinux,
        bool isSystemBrowser,
        bool hasRootSuidSandbox) =>
        isLinux && !isSystemBrowser && !hasRootSuidSandbox;

    private static void AddResourceLimitFlags(List<string> args, ResourceLimitConfig limits, bool hasExtensions)
    {
        if (limits.BlockImages)
        {
            args.Add("--blink-settings=imagesEnabled=false");
        }

        if (limits.BlockMedia)
        {
            args.Add("--mute-audio");
            args.Add("--autoplay-policy=user-gesture-required");
        }

        if (limits.DisableGpu)
        {
            args.Add("--disable-gpu");
        }

        var jsFlags = new List<string>();
        var explicitHeapMb = limits.MaxMemoryMb > 0 ? Math.Max(64, (int)(limits.MaxMemoryMb * 0.75)) : (int?)null;

        switch (limits.RamOptimizationMode)
        {
            case RamOptimizationMode.Balanced:
                jsFlags.Add($"--max-old-space-size={explicitHeapMb ?? 384}");
                jsFlags.Add("--optimize-for-size");
                args.Add("--process-per-site");
                args.Add("--renderer-process-limit=2");
                args.Add("--disk-cache-size=33554432");
                args.Add("--media-cache-size=16777216");
                args.Add("--enable-features=HighEfficiencyModeAvailable");
                break;

            case RamOptimizationMode.UltraLowRam:
                jsFlags.Add($"--max-old-space-size={explicitHeapMb ?? 256}");
                jsFlags.Add("--optimize-for-size");
                args.Add("--process-per-site");
                args.Add("--renderer-process-limit=1");
                args.Add("--disable-site-isolation-trials");
                args.Add("--disk-cache-size=20971520");
                args.Add("--media-cache-size=10485760");
                args.Add("--disable-extensions-file-access-check");
                if (!hasExtensions)
                {
                    args.Add("--disable-extensions");
                }
                break;

            case RamOptimizationMode.Standard:
            default:
                if (explicitHeapMb.HasValue)
                {
                    jsFlags.Add($"--max-old-space-size={explicitHeapMb.Value}");
                }
                break;
        }

        if (jsFlags.Count > 0)
        {
            args.Add($"--js-flags={string.Join(' ', jsFlags)}");
        }
    }

    public static int ToPositiveFingerprintSeed(string seed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(seed);
        var trimmed = seed.Trim();
        if (int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
        {
            return parsed;
        }

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(trimmed));
        var value = BinaryPrimitives.ReadUInt32LittleEndian(digest.AsSpan(0, 4)) & 0x7FFF_FFFFu;
        return value == 0 ? 1 : (int)value;
    }

    private static string? ResolveRealBinaryVersion(string? rawVersion)
    {
        if (string.IsNullOrWhiteSpace(rawVersion) ||
            string.Equals(rawVersion.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return BrowserVersionParser.Parse(rawVersion);
    }

    private static void AddPortableAntidetectFlags(
        List<string> args,
        FingerprintProfile? fp,
        string? realBrowserVersion)
    {
        args.Add("--disable-blink-features=AutomationControlled");

        if (fp is not null && !string.IsNullOrWhiteSpace(fp.Seed))
        {
            args.Add($"--fingerprint={ToPositiveFingerprintSeed(fp.Seed)}");
        }

        args.Add("--fingerprint-brand=Chrome");

        var parsedBinaryVersion = ResolveRealBinaryVersion(realBrowserVersion);
        if (!string.IsNullOrWhiteSpace(parsedBinaryVersion))
        {
            args.Add($"--fingerprint-brand-version={parsedBinaryVersion}");
        }

        var targetOs = fp?.TargetOs ?? AutoProfileEngineSelector.SelectHostFriendlyOs();
        var platformToken = targetOs switch
        {
            FingerprintOs.Windows => "windows",
            FingerprintOs.MacOS => "macos",
            FingerprintOs.Linux => "linux",
            _ => "linux",
        };
        args.Add($"--fingerprint-platform={platformToken}");

        if (fp is null)
        {
            return;
        }

        if (!TimezoneLocaleHelper.IsAutoOrEmpty(fp.Locale))
        {
            args.Add($"--lang={fp.Locale.Trim()}");
        }

        if (!TimezoneLocaleHelper.IsAutoOrEmpty(fp.Timezone))
        {
            args.Add($"--timezone={fp.Timezone.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(fp.WebGl.UnmaskedVendor))
        {
            args.Add($"--fingerprint-gpu-vendor={fp.WebGl.UnmaskedVendor}");
        }

        if (!string.IsNullOrWhiteSpace(fp.WebGl.UnmaskedRenderer))
        {
            args.Add($"--fingerprint-gpu-renderer={fp.WebGl.UnmaskedRenderer}");
        }

        args.Add($"--fingerprint-canvas-noise={fp.Noise.CanvasNoiseSeed.ToString("G17", CultureInfo.InvariantCulture)}");
        args.Add($"--fingerprint-audio-noise={fp.Noise.AudioNoiseSeed.ToString("G17", CultureInfo.InvariantCulture)}");
        args.Add($"--fingerprint-client-rects-noise={fp.Noise.ClientRectsNoiseSeed.ToString("G17", CultureInfo.InvariantCulture)}");

        if (fp.HardwareConcurrency > 0)
        {
            args.Add($"--fingerprint-hardware-concurrency={fp.HardwareConcurrency}");
        }

        if (fp.DeviceMemoryGb > 0)
        {
            args.Add($"--fingerprint-device-memory={fp.DeviceMemoryGb}");
        }

        switch (fp.WebRtcPolicy)
        {
            case WebRtcPolicy.DisableNonProxiedUdp:
                args.Add("--force-webrtc-ip-handling-policy=disable_non_proxied_udp");
                break;
            case WebRtcPolicy.ProxyOnly:
                args.Add("--force-webrtc-ip-handling-policy=default_public_interface_only");
                break;
            case WebRtcPolicy.Disabled:
                args.Add("--disable-webrtc");
                break;
            case WebRtcPolicy.Default:
                break;
        }
    }
}
