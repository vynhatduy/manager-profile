using ManagerProfile.Core.Interfaces;

namespace ManagerProfile.Platform.Windows;

public static class WindowManagerFactory
{
    public static IWindowManager Create(IWindowLayoutCalculator? calculator = null)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsWindowManager(calculator);
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacOsWindowManager(calculator);
        }

        if (OperatingSystem.IsLinux())
        {
            return new LinuxWindowManager(calculator);
        }

        throw new PlatformNotSupportedException($"Unsupported OS for window management: {PlatformInfo.CurrentOsName}.");
    }
}
