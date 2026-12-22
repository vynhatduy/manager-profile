using ManagerProfile.Core.Interfaces;

namespace ManagerProfile.Platform.Processes;

public static class ProcessManagerFactory
{
    public static IProcessManager Create(ProcessManagerOptions? options = null)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsJobObjectProcessManager(options);
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            return new PosixProcessGroupManager(options);
        }

        throw new PlatformNotSupportedException($"Unsupported OS for process management: {PlatformInfo.CurrentOsName}.");
    }
}
