namespace ManagerProfile.Platform;

public static class PlatformInfo
{
    public static string CurrentOsName =>
        OperatingSystem.IsWindows() ? "Windows" :
        OperatingSystem.IsMacOS() ? "macOS" :
        OperatingSystem.IsLinux() ? "Linux" :
        "Unknown";
}
