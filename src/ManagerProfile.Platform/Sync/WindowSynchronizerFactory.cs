using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Windows;

namespace ManagerProfile.Platform.Sync;

public static class WindowSynchronizerFactory
{
    public static IWindowSynchronizer Create(IBrowserLauncher? browserLauncher = null)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowSyncCoordinator(new WindowsInputHook(), new WindowsInputDispatcher(), browserLauncher);
        }

        if (OperatingSystem.IsMacOS())
        {
            return new WindowSyncCoordinator(new MacOsInputHook(), new MacOsInputDispatcher(), browserLauncher);
        }

        if (OperatingSystem.IsLinux())
        {
            return new WindowSyncCoordinator(new LinuxInputHook(), new LinuxInputDispatcher(), browserLauncher);
        }

        throw new PlatformNotSupportedException($"Unsupported OS for window synchronization: {PlatformInfo.CurrentOsName}.");
    }
}
