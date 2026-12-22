using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace ManagerProfile.Platform.Processes;

internal static class WindowsJobObjectNative
{
    internal const string Kernel32 = "kernel32.dll";
    internal const uint JOB_OBJECT_LIMIT_JOB_MEMORY = 0x00000200u;
    internal const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000u;
    internal const int ERROR_MORE_DATA = 234;

    internal enum JobObjectInfoClass
    {
        BasicProcessIdList = 3,
        ExtendedLimitInformation = 9,
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct JOBOBJECT_BASIC_PROCESS_ID_LIST
    {
        public uint NumberOfAssignedProcesses;
        public uint NumberOfProcessIdsInList;
        public UIntPtr ProcessIdList;
    }

    internal static JOBOBJECT_EXTENDED_LIMIT_INFORMATION CreateKillOnCloseLimitInfo() =>
        CreateLimitInfo(killOnClose: true, maxMemoryMb: 0);

    internal static JOBOBJECT_EXTENDED_LIMIT_INFORMATION CreateLimitInfo(bool killOnClose, int maxMemoryMb)
    {
        var flags = killOnClose ? JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE : 0u;
        var jobMemoryLimit = UIntPtr.Zero;
        if (maxMemoryMb > 0)
        {
            flags |= JOB_OBJECT_LIMIT_JOB_MEMORY;
            jobMemoryLimit = (UIntPtr)((ulong)maxMemoryMb * 1024UL * 1024UL);
        }

        return new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = flags,
            },
            JobMemoryLimit = jobMemoryLimit,
        };
    }

    [SupportedOSPlatform("windows")]
    [DllImport(Kernel32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    internal static extern SafeJobHandle CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [SupportedOSPlatform("windows")]
    [DllImport(Kernel32, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetInformationJobObject(
        SafeJobHandle hJob,
        JobObjectInfoClass jobObjectInfoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo,
        uint cbJobObjectInfoLength);

    [SupportedOSPlatform("windows")]
    [DllImport(Kernel32, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AssignProcessToJobObject(SafeJobHandle hJob, IntPtr hProcess);

    [SupportedOSPlatform("windows")]
    [DllImport(Kernel32, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool TerminateJobObject(SafeJobHandle hJob, uint uExitCode);

    [SupportedOSPlatform("windows")]
    [DllImport(Kernel32, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool QueryInformationJobObject(
        SafeJobHandle hJob,
        JobObjectInfoClass jobObjectInfoClass,
        IntPtr lpJobObjectInfo,
        uint cbJobObjectInfoLength,
        out uint lpReturnLength);

    [SupportedOSPlatform("windows")]
    [DllImport(Kernel32, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseHandle(IntPtr hObject);

    internal sealed class SafeJobHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeJobHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() =>
            OperatingSystem.IsWindows() && CloseHandle(handle);
    }
}
