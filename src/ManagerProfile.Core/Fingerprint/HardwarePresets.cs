using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Fingerprint;

public sealed record HardwarePreset(
    string Id,
    FingerprintOs Os,
    string NavigatorPlatform,
    string SecChUaPlatform,
    string UserAgentOsToken,
    IReadOnlyList<ScreenFingerprint> Screens,
    IReadOnlyList<WebGlFingerprint> WebGls,
    IReadOnlyList<(int Cores, int MemoryGb)> ComputeProfiles,
    IReadOnlyList<string> BaseFonts,
    IReadOnlyList<string> OptionalFonts);

public static class HardwarePresets
{
    public static readonly int[] AllowedDeviceMemoryValues = [2, 4, 8, 16];

    public static readonly IReadOnlyList<string> WindowsExclusiveFonts =
    [
        "Segoe UI",
        "Segoe UI Symbol",
        "Calibri",
        "Cambria",
        "Consolas",
        "Tahoma",
    ];

    public static readonly IReadOnlyList<string> MacExclusiveFonts =
    [
        "SF Pro Text",
        "Helvetica Neue",
        "Menlo",
        "Monaco",
        "Apple Color Emoji",
        "Lucida Grande",
    ];

    public static readonly IReadOnlyList<string> LinuxExclusiveFonts =
    [
        "Ubuntu",
        "DejaVu Sans",
        "DejaVu Sans Mono",
        "Liberation Sans",
        "Liberation Mono",
        "FreeSans",
    ];

    public static readonly IReadOnlyDictionary<BrowserEngineType, string> DefaultBrowserVersions =
        new Dictionary<BrowserEngineType, string>
        {
            [BrowserEngineType.Chrome] = "131.0.6778.108",
            [BrowserEngineType.Edge] = "131.0.2903.70",
            [BrowserEngineType.Brave] = "131.1.73.91",
            [BrowserEngineType.CocCoc] = "128.0.6613.138",
            [BrowserEngineType.PortableChromium] = "131.0.6778.85",
        };

    private static readonly HardwarePreset WindowsPreset = new(
        Id: "win10-win11-desktop",
        Os: FingerprintOs.Windows,
        NavigatorPlatform: "Win32",
        SecChUaPlatform: "\"Windows\"",
        UserAgentOsToken: "Windows NT 10.0; Win64; x64",
        Screens:
        [
            new(1920, 1080, 1920, 1040, 24, 24, 1.0),
            new(2560, 1440, 2560, 1400, 24, 24, 1.0),
            new(1536, 864, 1536, 824, 24, 24, 1.25),
            new(1366, 768, 1366, 728, 24, 24, 1.0),
            new(1680, 1050, 1680, 1010, 24, 24, 1.0),
        ],
        WebGls:
        [
            new(
                "Google Inc. (NVIDIA)",
                "ANGLE (NVIDIA, NVIDIA GeForce RTX 3060 Direct3D11 vs_5_0 ps_5_0, D3D11)",
                "Google Inc. (NVIDIA)",
                "ANGLE (NVIDIA, NVIDIA GeForce RTX 3060 Direct3D11 vs_5_0 ps_5_0, D3D11)"),
            new(
                "Google Inc. (NVIDIA)",
                "ANGLE (NVIDIA, NVIDIA GeForce RTX 4060 Direct3D11 vs_5_0 ps_5_0, D3D11)",
                "Google Inc. (NVIDIA)",
                "ANGLE (NVIDIA, NVIDIA GeForce RTX 4060 Direct3D11 vs_5_0 ps_5_0, D3D11)"),
            new(
                "Google Inc. (AMD)",
                "ANGLE (AMD, AMD Radeon RX 6600 Direct3D11 vs_5_0 ps_5_0, D3D11)",
                "Google Inc. (AMD)",
                "ANGLE (AMD, AMD Radeon RX 6600 Direct3D11 vs_5_0 ps_5_0, D3D11)"),
            new(
                "Google Inc. (Intel)",
                "ANGLE (Intel, Intel(R) Iris(R) Xe Graphics Direct3D11 vs_5_0 ps_5_0, D3D11)",
                "Google Inc. (Intel)",
                "ANGLE (Intel, Intel(R) Iris(R) Xe Graphics Direct3D11 vs_5_0 ps_5_0, D3D11)"),
            new(
                "Google Inc. (Intel)",
                "ANGLE (Intel, Intel(R) UHD Graphics 770 Direct3D11 vs_5_0 ps_5_0, D3D11)",
                "Google Inc. (Intel)",
                "ANGLE (Intel, Intel(R) UHD Graphics 770 Direct3D11 vs_5_0 ps_5_0, D3D11)"),
        ],
        ComputeProfiles:
        [
            (4, 4),
            (4, 8),
            (6, 8),
            (8, 8),
            (8, 16),
            (12, 16),
            (16, 16),
        ],
        BaseFonts:
        [
            "Arial",
            "Courier New",
            "Georgia",
            "Segoe UI",
            "Tahoma",
            "Times New Roman",
            "Verdana",
        ],
        OptionalFonts:
        [
            "Calibri",
            "Cambria",
            "Consolas",
            "Malgun Gothic",
            "Microsoft Sans Serif",
            "Segoe UI Symbol",
            "Trebuchet MS",
        ]);

    private static readonly HardwarePreset MacPreset = new(
        Id: "macos-apple-silicon-metal",
        Os: FingerprintOs.MacOS,
        NavigatorPlatform: "MacIntel",
        SecChUaPlatform: "\"macOS\"",
        UserAgentOsToken: "Macintosh; Intel Mac OS X 10_15_7",
        Screens:
        [
            new(1440, 900, 1440, 835, 24, 24, 2.0),
            new(1512, 982, 1512, 917, 24, 24, 2.0),
            new(1728, 1117, 1728, 1052, 24, 24, 2.0),
            new(1680, 1050, 1680, 985, 24, 24, 2.0),
            new(2560, 1440, 2560, 1375, 24, 24, 2.0),
        ],
        WebGls:
        [
            new(
                "Google Inc. (Apple)",
                "ANGLE (Apple, ANGLE Metal Renderer: Apple M1, Unspecified Version)",
                "Google Inc. (Apple)",
                "ANGLE (Apple, ANGLE Metal Renderer: Apple M1, Unspecified Version)"),
            new(
                "Google Inc. (Apple)",
                "ANGLE (Apple, ANGLE Metal Renderer: Apple M2, Unspecified Version)",
                "Google Inc. (Apple)",
                "ANGLE (Apple, ANGLE Metal Renderer: Apple M2, Unspecified Version)"),
            new(
                "Google Inc. (Apple)",
                "ANGLE (Apple, ANGLE Metal Renderer: Apple M3 Pro, Unspecified Version)",
                "Google Inc. (Apple)",
                "ANGLE (Apple, ANGLE Metal Renderer: Apple M3 Pro, Unspecified Version)"),
            new(
                "Google Inc. (Intel)",
                "ANGLE (Intel, ANGLE Metal Renderer: Intel(R) Iris(TM) Plus Graphics, Unspecified Version)",
                "Google Inc. (Intel)",
                "ANGLE (Intel, ANGLE Metal Renderer: Intel(R) Iris(TM) Plus Graphics, Unspecified Version)"),
        ],
        ComputeProfiles:
        [
            (8, 8),
            (8, 16),
            (10, 16),
            (12, 16),
        ],
        BaseFonts:
        [
            "Arial",
            "Courier New",
            "Georgia",
            "Helvetica Neue",
            "Menlo",
            "SF Pro Text",
            "Times New Roman",
            "Verdana",
        ],
        OptionalFonts:
        [
            "Apple Color Emoji",
            "Avenir",
            "Lucida Grande",
            "Monaco",
        ]);

    private static readonly HardwarePreset LinuxPreset = new(
        Id: "linux-x86_64-mesa",
        Os: FingerprintOs.Linux,
        NavigatorPlatform: "Linux x86_64",
        SecChUaPlatform: "\"Linux\"",
        UserAgentOsToken: "X11; Linux x86_64",
        Screens:
        [
            new(1920, 1080, 1920, 1053, 24, 24, 1.0),
            new(2560, 1440, 2560, 1413, 24, 24, 1.0),
            new(1366, 768, 1366, 741, 24, 24, 1.0),
            new(1600, 900, 1600, 873, 24, 24, 1.0),
        ],
        WebGls:
        [
            new(
                "Google Inc. (Intel)",
                "ANGLE (Intel, Mesa Intel(R) UHD Graphics 630 (CFL GT2), OpenGL 4.6)",
                "Google Inc. (Intel)",
                "ANGLE (Intel, Mesa Intel(R) UHD Graphics 630 (CFL GT2), OpenGL 4.6)"),
            new(
                "Google Inc. (Intel)",
                "ANGLE (Intel, Mesa Intel(R) Iris(R) Xe Graphics (ADL GT2), OpenGL 4.6)",
                "Google Inc. (Intel)",
                "ANGLE (Intel, Mesa Intel(R) Iris(R) Xe Graphics (ADL GT2), OpenGL 4.6)"),
            new(
                "Google Inc. (AMD)",
                "ANGLE (AMD, AMD Radeon RX 6600 (navi23, LLVM 15.0.7, DRM 3.49), OpenGL 4.6)",
                "Google Inc. (AMD)",
                "ANGLE (AMD, AMD Radeon RX 6600 (navi23, LLVM 15.0.7, DRM 3.49), OpenGL 4.6)"),
            new(
                "Google Inc. (NVIDIA Corporation)",
                "ANGLE (NVIDIA Corporation, NVIDIA GeForce GTX 1660/PCIe/SSE2, OpenGL 4.6)",
                "Google Inc. (NVIDIA Corporation)",
                "ANGLE (NVIDIA Corporation, NVIDIA GeForce GTX 1660/PCIe/SSE2, OpenGL 4.6)"),
        ],
        ComputeProfiles:
        [
            (4, 4),
            (4, 8),
            (6, 8),
            (8, 8),
            (8, 16),
            (12, 16),
        ],
        BaseFonts:
        [
            "DejaVu Sans",
            "DejaVu Sans Mono",
            "Liberation Mono",
            "Liberation Sans",
            "Noto Sans",
        ],
        OptionalFonts:
        [
            "Droid Sans",
            "FreeSans",
            "Ubuntu",
        ]);

    public static HardwarePreset GetPreset(FingerprintOs os) => os switch
    {
        FingerprintOs.Windows => WindowsPreset,
        FingerprintOs.MacOS => MacPreset,
        FingerprintOs.Linux => LinuxPreset,
        _ => throw new ArgumentOutOfRangeException(nameof(os), os, "Unsupported fingerprint OS."),
    };
}
