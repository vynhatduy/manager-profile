using System.Runtime.InteropServices;
using ManagerProfile.Platform.Processes;

namespace ManagerProfile.Infra.Tests;

public sealed class WindowsJobObjectLayoutTests
{
    [Fact]
    public void Constants_MatchWin32SdkValues()
    {
        Assert.Equal(0x00002000u, WindowsJobObjectNative.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE);
        Assert.Equal(234, WindowsJobObjectNative.ERROR_MORE_DATA);
        Assert.Equal(3, (int)WindowsJobObjectNative.JobObjectInfoClass.BasicProcessIdList);
        Assert.Equal(9, (int)WindowsJobObjectNative.JobObjectInfoClass.ExtendedLimitInformation);
    }

    [Fact]
    public void StructSizesAndOffsets_MatchWinNtHeaderLayout()
    {
        var is64Bit = IntPtr.Size == 8;

        Assert.Equal(48, Marshal.SizeOf<WindowsJobObjectNative.IO_COUNTERS>());
        Assert.Equal(is64Bit ? 64 : 48, Marshal.SizeOf<WindowsJobObjectNative.JOBOBJECT_BASIC_LIMIT_INFORMATION>());
        Assert.Equal(is64Bit ? 144 : 112, Marshal.SizeOf<WindowsJobObjectNative.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>());

        Assert.Equal(16, (int)Marshal.OffsetOf<WindowsJobObjectNative.JOBOBJECT_BASIC_LIMIT_INFORMATION>(
            nameof(WindowsJobObjectNative.JOBOBJECT_BASIC_LIMIT_INFORMATION.LimitFlags)));
        Assert.Equal(is64Bit ? 24 : 20, (int)Marshal.OffsetOf<WindowsJobObjectNative.JOBOBJECT_BASIC_LIMIT_INFORMATION>(
            nameof(WindowsJobObjectNative.JOBOBJECT_BASIC_LIMIT_INFORMATION.MinimumWorkingSetSize)));
        Assert.Equal(is64Bit ? 40 : 28, (int)Marshal.OffsetOf<WindowsJobObjectNative.JOBOBJECT_BASIC_LIMIT_INFORMATION>(
            nameof(WindowsJobObjectNative.JOBOBJECT_BASIC_LIMIT_INFORMATION.ActiveProcessLimit)));
        Assert.Equal(is64Bit ? 48 : 32, (int)Marshal.OffsetOf<WindowsJobObjectNative.JOBOBJECT_BASIC_LIMIT_INFORMATION>(
            nameof(WindowsJobObjectNative.JOBOBJECT_BASIC_LIMIT_INFORMATION.Affinity)));
        Assert.Equal(is64Bit ? 56 : 36, (int)Marshal.OffsetOf<WindowsJobObjectNative.JOBOBJECT_BASIC_LIMIT_INFORMATION>(
            nameof(WindowsJobObjectNative.JOBOBJECT_BASIC_LIMIT_INFORMATION.PriorityClass)));
        Assert.Equal(is64Bit ? 60 : 40, (int)Marshal.OffsetOf<WindowsJobObjectNative.JOBOBJECT_BASIC_LIMIT_INFORMATION>(
            nameof(WindowsJobObjectNative.JOBOBJECT_BASIC_LIMIT_INFORMATION.SchedulingClass)));

        Assert.Equal(is64Bit ? 64 : 48, (int)Marshal.OffsetOf<WindowsJobObjectNative.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>(
            nameof(WindowsJobObjectNative.JOBOBJECT_EXTENDED_LIMIT_INFORMATION.IoInfo)));
        Assert.Equal(is64Bit ? 112 : 96, (int)Marshal.OffsetOf<WindowsJobObjectNative.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>(
            nameof(WindowsJobObjectNative.JOBOBJECT_EXTENDED_LIMIT_INFORMATION.ProcessMemoryLimit)));
        Assert.Equal(is64Bit ? 136 : 108, (int)Marshal.OffsetOf<WindowsJobObjectNative.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>(
            nameof(WindowsJobObjectNative.JOBOBJECT_EXTENDED_LIMIT_INFORMATION.PeakJobMemoryUsed)));
        Assert.Equal(8, (int)Marshal.OffsetOf<WindowsJobObjectNative.JOBOBJECT_BASIC_PROCESS_ID_LIST>(
            nameof(WindowsJobObjectNative.JOBOBJECT_BASIC_PROCESS_ID_LIST.ProcessIdList)));
    }

    [Fact]
    public void CreateKillOnCloseLimitInfo_SetsOnlyKillOnJobCloseFlag()
    {
        var info = WindowsJobObjectNative.CreateKillOnCloseLimitInfo();
        Assert.Equal(WindowsJobObjectNative.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE, info.BasicLimitInformation.LimitFlags);
        Assert.Equal(0L, info.BasicLimitInformation.PerProcessUserTimeLimit);
        Assert.Equal(0L, info.BasicLimitInformation.PerJobUserTimeLimit);
        Assert.Equal(0u, info.BasicLimitInformation.ActiveProcessLimit);
        Assert.Equal(UIntPtr.Zero, info.ProcessMemoryLimit);
        Assert.Equal(UIntPtr.Zero, info.JobMemoryLimit);
    }

    [Fact]
    public void WindowsJobObjectProcessManager_ThrowsOnNonWindows()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Throws<PlatformNotSupportedException>(() => new WindowsJobObjectProcessManager());
    }

    [Theory]
    [InlineData(-1, 500, false)]
    [InlineData(0, 500, false)]
    [InlineData(1, 500, false)]
    [InlineData(500, 500, false)]
    [InlineData(501, 500, true)]
    public void PosixProcessNative_ShouldSignalProcessGroup_RejectsInvalidAndParentGroups(
        int pgid,
        int parentPgid,
        bool expected)
    {
        Assert.Equal(expected, PosixProcessNative.ShouldSignalProcessGroup(pgid, parentPgid));
    }
}
