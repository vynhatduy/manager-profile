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
            var echoTracker = new SyntheticEventTracker();
            return new WindowSyncCoordinator(
                new LinuxX11InputHook(echoTracker),
                new LinuxX11InputDispatcher(echoTracker),
                browserLauncher);
        }

        throw new PlatformNotSupportedException($"Unsupported OS for window synchronization: {PlatformInfo.CurrentOsName}.");
    }
}
