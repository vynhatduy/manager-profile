using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Launching;

namespace ManagerProfile.Infra.Tests;

public sealed class ChromiumArgumentBuilderTests
{
    private readonly ChromiumArgumentBuilder _builder = new();
    private readonly FingerprintGenerator _fingerprintGenerator = new();

    [Theory]
    [InlineData(BrowserEngineType.Chrome)]
    [InlineData(BrowserEngineType.Edge)]
    [InlineData(BrowserEngineType.Brave)]
    [InlineData(BrowserEngineType.CocCoc)]
    public void Build_SystemBrowsers_EmitStandardFlags_AndNeverEmitCppFingerprintFlags(BrowserEngineType engine)
    {
        var fp = _fingerprintGenerator.Generate(new FingerprintGenerationOptions(
            "sys-seed-1", FingerprintOs.Windows, engine, Timezone: "America/New_York", Locale: "en-US"));

        var args = _builder.Build(new ChromiumArgumentContext
        {
            EngineType = engine,
            UserDataDir = "/profiles/test-1",
            RemoteDebuggingPort = 9222,
            LocalProxyPort = 18888,
            Fingerprint = fp,
            ExtensionPaths = ["/ext/a", "/ext/b", "/ext/a"],
            WindowBounds = new WindowBounds(10, 20, 1280, 720),
            Headless = true,
            DisableBraveShieldsAndRewards = true,
            ExtraArguments = ["--mute-audio"],
            StartUrl = "https://example.com",
        });

        Assert.Contains("--user-data-dir=/profiles/test-1", args);
        Assert.Contains("--remote-debugging-port=9222", args);
        Assert.Contains("--remote-debugging-address=127.0.0.1", args);
        Assert.Contains("--no-first-run", args);
        Assert.Contains("--no-default-browser-check", args);
        Assert.Contains("--proxy-server=http://127.0.0.1:18888", args);
        Assert.Contains("--load-extension=/ext/a,/ext/b", args);
        Assert.Contains("--disable-extensions-except=/ext/a,/ext/b", args);
        Assert.Contains("--window-position=10,20", args);
        Assert.Contains("--window-size=1280,720", args);
        Assert.Contains("--headless=new", args);
        Assert.Contains("--mute-audio", args);
        Assert.Equal("https://example.com", args[^1]);

        Assert.DoesNotContain(args, a => a.StartsWith("--fingerprint", StringComparison.Ordinal));
        Assert.DoesNotContain("--disable-blink-features=AutomationControlled", args);

        if (engine == BrowserEngineType.Brave)
        {
            Assert.Contains("--disable-brave-extension", args);
            Assert.Contains("--disable-brave-rewards-extension", args);
            var df = Assert.Single(args, a => a.StartsWith("--disable-features=", StringComparison.Ordinal));
            Assert.Contains("BraveRewards", df);
            Assert.Contains("BraveShields", df);
        }
        else if (engine == BrowserEngineType.Edge)
        {
            var df = Assert.Single(args, a => a.StartsWith("--disable-features=", StringComparison.Ordinal));
            Assert.Contains("msEdgeSidebarV2", df);
        }
    }

    [Fact]
    public void Build_Brave_RespectsDisableBraveShieldsAndRewardsFalse()
    {
        var args = _builder.Build(new ChromiumArgumentContext
        {
            EngineType = BrowserEngineType.Brave,
            UserDataDir = "/profiles/brave",
            RemoteDebuggingPort = 9223,
            DisableBraveShieldsAndRewards = false,
        });

        Assert.DoesNotContain("--disable-brave-extension", args);
        Assert.DoesNotContain("--disable-brave-rewards-extension", args);
    }

    [Theory]
    [InlineData(WebRtcPolicy.DisableNonProxiedUdp, "--force-webrtc-ip-handling-policy=disable_non_proxied_udp")]
    [InlineData(WebRtcPolicy.ProxyOnly, "--force-webrtc-ip-handling-policy=default_public_interface_only")]
    [InlineData(WebRtcPolicy.Disabled, "--disable-webrtc")]
    [InlineData(WebRtcPolicy.Default, null)]
    public void Build_PortableChromium_EmitsFullCppAntidetectFlagsAndWebRtcPolicy(
        WebRtcPolicy policy,
        string? expectedWebRtcFlag)
    {
        var fp = _fingerprintGenerator.Generate(new FingerprintGenerationOptions(
            "portable-seed-42",
            FingerprintOs.MacOS,
            BrowserEngineType.PortableChromium,
            Timezone: "Asia/Ho_Chi_Minh",
            Locale: "vi-VN",
            WebRtcPolicy: policy));

        var args = _builder.Build(new ChromiumArgumentContext
        {
            EngineType = BrowserEngineType.PortableChromium,
            BrowserVersion = "148.0.7778.215",
            UserDataDir = "/profiles/portable",
            RemoteDebuggingPort = 9333,
            LocalProxyPort = 19999,
            Fingerprint = fp,
        });

        var expectedSeed = ChromiumArgumentBuilder.ToPositiveFingerprintSeed("portable-seed-42");
        Assert.True(expectedSeed > 0);
        Assert.Equal(expectedSeed, ChromiumArgumentBuilder.ToPositiveFingerprintSeed("portable-seed-42"));

        Assert.Contains("--disable-blink-features=AutomationControlled", args);
        Assert.Contains($"--fingerprint={expectedSeed}", args);
        Assert.Contains("--fingerprint-brand=Chrome", args);
        Assert.Contains("--fingerprint-brand-version=148.0.7778.215", args);
        Assert.Contains("--fingerprint-platform=macos", args);
        Assert.DoesNotContain(args, a => a.StartsWith("--user-agent=", StringComparison.Ordinal));
        Assert.DoesNotContain(args, a => a.Contains("Chrome/131", StringComparison.Ordinal));
        Assert.Contains("--lang=vi-VN", args);
        Assert.Contains("--timezone=Asia/Ho_Chi_Minh", args);
        Assert.Contains($"--fingerprint-gpu-vendor={fp.WebGl.UnmaskedVendor}", args);
        Assert.Contains($"--fingerprint-gpu-renderer={fp.WebGl.UnmaskedRenderer}", args);
        Assert.Contains(args, a => a.StartsWith("--fingerprint-canvas-noise=0.", StringComparison.Ordinal));
        Assert.Contains(args, a => a.StartsWith("--fingerprint-audio-noise=0.", StringComparison.Ordinal));
        Assert.Contains(args, a => a.StartsWith("--fingerprint-client-rects-noise=0.", StringComparison.Ordinal));
        Assert.Contains($"--fingerprint-hardware-concurrency={fp.HardwareConcurrency}", args);
        Assert.Contains($"--fingerprint-device-memory={fp.DeviceMemoryGb}", args);
        Assert.Contains("--proxy-server=http://127.0.0.1:19999", args);

        if (expectedWebRtcFlag is not null)
        {
            Assert.Contains(expectedWebRtcFlag, args);
        }
        else
        {
            Assert.DoesNotContain(args, a => a.Contains("webrtc", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Unknown")]
    public void Build_PortableChromium_OmitsBrandVersionWhenUnknown_AndOmitsTimezoneLangWhenEmptyOrAuto(string? realVersion)
    {
        var fp = _fingerprintGenerator.Generate(new FingerprintGenerationOptions(
            "987654",
            FingerprintOs.Linux,
            BrowserEngineType.PortableChromium,
            Timezone: "Auto",
            Locale: ""));

        var args = _builder.Build(new ChromiumArgumentContext
        {
            EngineType = BrowserEngineType.PortableChromium,
            BrowserVersion = realVersion,
            UserDataDir = "/profiles/portable-auto",
            RemoteDebuggingPort = 9334,
            Fingerprint = fp,
        });

        Assert.Contains("--fingerprint=987654", args);
        Assert.Contains("--fingerprint-brand=Chrome", args);
        Assert.DoesNotContain(args, a => a.StartsWith("--fingerprint-brand-version=", StringComparison.Ordinal));
        Assert.DoesNotContain(args, a => a.StartsWith("--user-agent=", StringComparison.Ordinal));
        Assert.DoesNotContain(args, a => a.StartsWith("--timezone=", StringComparison.Ordinal));
        Assert.DoesNotContain(args, a => a.StartsWith("--lang=", StringComparison.Ordinal));
    }

    [Fact]
    public void DebugPortAllocator_AllocatesDistinctPorts_AndReleasesCleanly()
    {
        var allocator = new DebugPortAllocator();
        var ports = new HashSet<int>();

        for (var i = 0; i < 20; i++)
        {
            var port = allocator.Allocate();
            Assert.InRange(port, 1, 65535);
            Assert.True(ports.Add(port), $"Duplicate port allocated: {port}");
        }

        Assert.Equal(20, allocator.AllocatedCount);

        foreach (var port in ports)
        {
            allocator.Release(port);
        }

        Assert.Equal(0, allocator.AllocatedCount);
    }

    [Fact]
    public void Build_AppendsMultipleValidStartupUrlsAtEnd_FiltersUnsafeAndDeduplicates()
    {
        var args = _builder.Build(new ChromiumArgumentContext
        {
            EngineType = BrowserEngineType.Chrome,
            UserDataDir = "/profiles/urls",
            RemoteDebuggingPort = 9244,
            StartupUrls =
            [
                "https://first.example/page",
                "--evil-flag",
                "javascript:alert(1)",
                "http://second.example:8080/home",
                "https://first.example/page",
            ],
            StartUrl = "https://first.example/page",
        });

        Assert.Equal("https://first.example/page", args[^2]);
        Assert.Equal("http://second.example:8080/home", args[^1]);
        Assert.DoesNotContain("--evil-flag", args);
        Assert.DoesNotContain(args, a => a.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, args.Count(a => a == "https://first.example/page"));
    }

    [Fact]
    public void Build_ContainerFlags_EmittedOnlyWhenExplicitlyEnabled_AndReadFromEnvironment()
    {
        var defaultArgs = _builder.Build(new ChromiumArgumentContext
        {
            EngineType = BrowserEngineType.Chrome,
            UserDataDir = "/profiles/default",
            RemoteDebuggingPort = 9250,
            IsLinuxOverride = false,
        });

        Assert.DoesNotContain("--no-sandbox", defaultArgs);
        Assert.DoesNotContain("--disable-dev-shm-usage", defaultArgs);

        var containerArgs = _builder.Build(new ChromiumArgumentContext
        {
            EngineType = BrowserEngineType.Chrome,
            UserDataDir = "/profiles/container",
            RemoteDebuggingPort = 9251,
            DisableSandbox = true,
            DisableDevShmUsage = true,
        });

        Assert.Contains("--no-sandbox", containerArgs);
        Assert.Contains("--disable-dev-shm-usage", containerArgs);

        var prevSandbox = Environment.GetEnvironmentVariable(ChromiumLauncherOptions.DisableSandboxEnvVar);
        var prevShm = Environment.GetEnvironmentVariable(ChromiumLauncherOptions.DisableDevShmUsageEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(ChromiumLauncherOptions.DisableSandboxEnvVar, "1");
            Environment.SetEnvironmentVariable(ChromiumLauncherOptions.DisableDevShmUsageEnvVar, "true");
            var opts = ChromiumLauncherOptions.FromEnvironment();
            Assert.True(opts.DisableSandbox);
            Assert.True(opts.DisableDevShmUsage);

            Environment.SetEnvironmentVariable(ChromiumLauncherOptions.DisableSandboxEnvVar, "0");
            Environment.SetEnvironmentVariable(ChromiumLauncherOptions.DisableDevShmUsageEnvVar, null);
            var offOpts = ChromiumLauncherOptions.FromEnvironment();
            Assert.False(offOpts.DisableSandbox);
            Assert.False(offOpts.DisableDevShmUsage);
        }
        finally
        {
            Environment.SetEnvironmentVariable(ChromiumLauncherOptions.DisableSandboxEnvVar, prevSandbox);
            Environment.SetEnvironmentVariable(ChromiumLauncherOptions.DisableDevShmUsageEnvVar, prevShm);
        }
    }

    [Fact]
    public void Build_DisableSetuidSandbox_AndAutoDisableSandboxOnLinuxLogic()
    {
        var builder = new ChromiumArgumentBuilder();
        var args = builder.Build(new ChromiumArgumentContext
        {
            EngineType = BrowserEngineType.CocCoc,
            UserDataDir = "/tmp/udd-cc",
            RemoteDebuggingPort = 9222,
            DisableSandbox = true,
            DisableSetuidSandbox = true,
        });

        Assert.Contains("--no-sandbox", args);
        Assert.Contains("--disable-setuid-sandbox", args);

        Assert.True(ChromiumArgumentBuilder.ShouldAutoDisableSandboxOnLinux(isLinux: true, isSystemBrowser: false, hasRootSuidSandbox: false));
        Assert.False(ChromiumArgumentBuilder.ShouldAutoDisableSandboxOnLinux(isLinux: true, isSystemBrowser: false, hasRootSuidSandbox: true));
        Assert.False(ChromiumArgumentBuilder.ShouldAutoDisableSandboxOnLinux(isLinux: true, isSystemBrowser: true, hasRootSuidSandbox: false));
        Assert.False(ChromiumArgumentBuilder.ShouldAutoDisableSandboxOnLinux(isLinux: false, isSystemBrowser: false, hasRootSuidSandbox: false));
    }

    [Fact]
    public void Build_IsolationAndLowRamFlags_LinuxAndMergedDisableFeatures()
    {
        var profileId = Guid.Parse("12345678-1111-2222-3333-444455556666");
        var args = _builder.Build(new ChromiumArgumentContext
        {
            ProfileId = profileId,
            EngineType = BrowserEngineType.Brave,
            UserDataDir = "/profiles/12345678-1111-2222-3333-444455556666/brave",
            RemoteDebuggingPort = 9260,
            IsLinuxOverride = true,
            DisableBraveShieldsAndRewards = true,
        });

        Assert.Contains("--profile-directory=Default", args);
        Assert.Contains("--disable-sync", args);
        Assert.Contains("--password-store=basic", args);
        Assert.Contains("--class=ManagerProfile-12345678", args);
        Assert.Contains("--disable-dev-shm-usage", args);
        Assert.Contains("--disable-background-networking", args);
        Assert.Contains("--disable-component-update", args);
        Assert.Contains("--disable-domain-reliability", args);
        Assert.Contains("--disable-default-apps", args);
        Assert.Contains("--metrics-recording-only", args);
        Assert.Contains("--no-pings", args);
        Assert.Contains("--disable-breakpad", args);
        Assert.Contains("--js-flags=--max-old-space-size=384 --optimize-for-size", args);
        Assert.Contains("--process-per-site", args);
        Assert.Contains("--renderer-process-limit=2", args);
        Assert.Contains("--disk-cache-size=33554432", args);
        Assert.Contains("--media-cache-size=16777216", args);
        Assert.Contains("--enable-features=HighEfficiencyModeAvailable", args);

        // Must emit a SINGLE merged --disable-features=... flag containing both base + Brave features.
        var disableFeatureFlags = args.Where(a => a.StartsWith("--disable-features=", StringComparison.Ordinal)).ToArray();
        Assert.Single(disableFeatureFlags);
        Assert.Contains("Translate", disableFeatureFlags[0]);
        Assert.Contains("BackForwardCache", disableFeatureFlags[0]);
        Assert.Contains("BraveRewards", disableFeatureFlags[0]);

        // Standard preset omits renderer, process-per-site, disk/media cache limits.
        var standardArgs = _builder.Build(new ChromiumArgumentContext
        {
            ProfileId = profileId,
            EngineType = BrowserEngineType.Chrome,
            UserDataDir = "/profiles/p2/chrome",
            RemoteDebuggingPort = 9261,
            IsLinuxOverride = false,
            ResourceLimits = new ResourceLimitConfig { RamOptimizationMode = RamOptimizationMode.Standard },
        });
        Assert.DoesNotContain(standardArgs, a => a.StartsWith("--renderer-process-limit=", StringComparison.Ordinal));
        Assert.DoesNotContain(standardArgs, a => a.StartsWith("--disk-cache-size=", StringComparison.Ordinal));
        Assert.DoesNotContain(standardArgs, a => a.StartsWith("--media-cache-size=", StringComparison.Ordinal));
        Assert.DoesNotContain("--process-per-site", standardArgs);
        Assert.DoesNotContain("--password-store=basic", standardArgs);
        Assert.DoesNotContain("--single-process", standardArgs);
        Assert.DoesNotContain("--disable-gpu", standardArgs);
    }

    [Fact]
    public void Build_RamOptimizationPresets_StandardBalancedUltraLowRam()
    {
        var balanced = _builder.Build(new ChromiumArgumentContext
        {
            EngineType = BrowserEngineType.Chrome,
            UserDataDir = "/profiles/bal",
            RemoteDebuggingPort = 9270,
            ResourceLimits = new ResourceLimitConfig { RamOptimizationMode = RamOptimizationMode.Balanced },
        });
        Assert.Contains("--js-flags=--max-old-space-size=384 --optimize-for-size", balanced);
        Assert.Contains("--process-per-site", balanced);
        Assert.Contains("--renderer-process-limit=2", balanced);
        Assert.Contains("--disk-cache-size=33554432", balanced);
        Assert.Contains("--media-cache-size=16777216", balanced);
        Assert.Contains("--enable-features=HighEfficiencyModeAvailable", balanced);
        Assert.DoesNotContain("--single-process", balanced);
        Assert.DoesNotContain("--disable-gpu", balanced);

        // UltraLowRam with NO extensions adds --disable-extensions.
        var ultraNoExt = _builder.Build(new ChromiumArgumentContext
        {
            EngineType = BrowserEngineType.CocCoc,
            UserDataDir = "/profiles/ultra1",
            RemoteDebuggingPort = 9271,
            ResourceLimits = new ResourceLimitConfig { RamOptimizationMode = RamOptimizationMode.UltraLowRam },
        });
        Assert.Contains("--js-flags=--max-old-space-size=256 --optimize-for-size", ultraNoExt);
        Assert.Contains("--process-per-site", ultraNoExt);
        Assert.Contains("--renderer-process-limit=1", ultraNoExt);
        Assert.Contains("--disable-site-isolation-trials", ultraNoExt);
        Assert.Contains("--disk-cache-size=20971520", ultraNoExt);
        Assert.Contains("--media-cache-size=10485760", ultraNoExt);
        Assert.Contains("--disable-extensions-file-access-check", ultraNoExt);
        Assert.Contains("--disable-extensions", ultraNoExt);
        Assert.DoesNotContain("--single-process", ultraNoExt);
        Assert.DoesNotContain("--disable-gpu", ultraNoExt);

        // UltraLowRam WITH extensions must NOT emit --disable-extensions.
        var ultraWithExt = _builder.Build(new ChromiumArgumentContext
        {
            EngineType = BrowserEngineType.CocCoc,
            UserDataDir = "/profiles/ultra2",
            RemoteDebuggingPort = 9272,
            ExtensionPaths = ["/ext/ublock"],
            ResourceLimits = new ResourceLimitConfig { RamOptimizationMode = RamOptimizationMode.UltraLowRam },
        });
        Assert.DoesNotContain("--disable-extensions", ultraWithExt);
        Assert.Contains("--load-extension=/ext/ublock", ultraWithExt);
    }
}
