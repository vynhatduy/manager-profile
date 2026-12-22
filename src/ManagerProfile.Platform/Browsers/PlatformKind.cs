namespace ManagerProfile.Platform.Browsers;

public enum PlatformKind
{
    Unknown = 0,
    Windows = 1,
    MacOS = 2,
    Linux = 3,
}

public static class CurrentPlatform
{
    public static PlatformKind Kind =>
        OperatingSystem.IsWindows() ? PlatformKind.Windows :
        OperatingSystem.IsMacOS() ? PlatformKind.MacOS :
        OperatingSystem.IsLinux() ? PlatformKind.Linux :
        PlatformKind.Unknown;
}
