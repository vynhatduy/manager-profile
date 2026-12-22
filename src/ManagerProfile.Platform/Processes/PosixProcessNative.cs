using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ManagerProfile.Platform.Processes;

internal static class PosixProcessNative
{
    internal const int SigTerm = 15;
    internal const int SigKill = 9;
    internal const int Esrch = 3;
    internal const int Eperm = 1;

    private static readonly string[] DefaultSetsidPaths = ["/usr/bin/setsid", "/bin/setsid"];

    internal static bool ShouldSignalProcessGroup(int pgid, int parentPgid) =>
        pgid > 1 && pgid != parentPgid;

    internal static string? TryFindSetsidPath(string? overridePath = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return File.Exists(overridePath) ? overridePath : null;
        }

        foreach (var path in DefaultSetsidPaths)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    internal static int GetCurrentProcessGroupId()
    {
        if (OperatingSystem.IsLinux())
        {
            return LinuxLibc.getpgrp();
        }

        if (OperatingSystem.IsMacOS())
        {
            return MacOsLibSystem.getpgrp();
        }

        return -1;
    }

    internal static int GetProcessGroupId(int pid)
    {
        if (OperatingSystem.IsLinux())
        {
            return LinuxLibc.getpgid(pid);
        }

        if (OperatingSystem.IsMacOS())
        {
            return MacOsLibSystem.getpgid(pid);
        }

        return -1;
    }

    internal static bool TrySetProcessGroupId(int pid, int pgid)
    {
        if (OperatingSystem.IsLinux())
        {
            return LinuxLibc.setpgid(pid, pgid) == 0;
        }

        if (OperatingSystem.IsMacOS())
        {
            return MacOsLibSystem.setpgid(pid, pgid) == 0;
        }

        return false;
    }

    internal static bool TrySignalProcessGroup(int pgid, int parentPgid, int signal)
    {
        if (!ShouldSignalProcessGroup(pgid, parentPgid))
        {
            return false;
        }

        int rc;
        if (OperatingSystem.IsLinux())
        {
            rc = LinuxLibc.killpg(pgid, signal);
        }
        else if (OperatingSystem.IsMacOS())
        {
            rc = MacOsLibSystem.killpg(pgid, signal);
        }
        else
        {
            return false;
        }

        if (rc == 0)
        {
            return true;
        }

        return Marshal.GetLastPInvokeError() == Esrch;
    }

    internal static bool TrySignalProcess(int pid, int signal)
    {
        if (pid <= 1)
        {
            return false;
        }

        int rc;
        if (OperatingSystem.IsLinux())
        {
            rc = LinuxLibc.kill(pid, signal);
        }
        else if (OperatingSystem.IsMacOS())
        {
            rc = MacOsLibSystem.kill(pid, signal);
        }
        else
        {
            return false;
        }

        if (rc == 0)
        {
            return true;
        }

        return Marshal.GetLastPInvokeError() == Esrch;
    }

    [SupportedOSPlatform("linux")]
    private static class LinuxLibc
    {
        private const string LibName = "libc";

        [DllImport(LibName, SetLastError = true)]
        internal static extern int kill(int pid, int sig);

        [DllImport(LibName, SetLastError = true)]
        internal static extern int killpg(int pgrp, int sig);

        [DllImport(LibName, SetLastError = true)]
        internal static extern int setpgid(int pid, int pgid);

        [DllImport(LibName, SetLastError = true)]
        internal static extern int getpgid(int pid);

        [DllImport(LibName, SetLastError = true)]
        internal static extern int getpgrp();
    }

    [SupportedOSPlatform("macos")]
    private static class MacOsLibSystem
    {
        private const string LibName = "/usr/lib/libSystem.dylib";

        [DllImport(LibName, SetLastError = true)]
        internal static extern int kill(int pid, int sig);

        [DllImport(LibName, SetLastError = true)]
        internal static extern int killpg(int pgrp, int sig);

        [DllImport(LibName, SetLastError = true)]
        internal static extern int setpgid(int pid, int pgid);

        [DllImport(LibName, SetLastError = true)]
        internal static extern int getpgid(int pid);

        [DllImport(LibName, SetLastError = true)]
        internal static extern int getpgrp();
    }
}
