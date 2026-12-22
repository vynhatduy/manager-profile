using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ManagerProfile.Platform.Windows;

internal static class WindowsWindowNative
{
    internal const string User32 = "user32.dll";
    internal const string Kernel32 = "kernel32.dll";

    internal const int SW_RESTORE = 9;
    internal const uint GW_OWNER = 4;
    internal const uint SWP_NOZORDER = 0x0004u;
    internal const uint SWP_NOACTIVATE = 0x0010u;
    internal const uint SWP_SHOWWINDOW = 0x0040u;
    internal const uint DefaultWindowPosFlags = SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW;
    internal const uint TH32CS_SNAPPROCESS = 0x00000002u;

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public UIntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    internal delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    internal static HashSet<int> ExpandDescendantPids(int rootPid, IReadOnlyList<(int Pid, int ParentPid)> snapshot)
    {
        var result = new HashSet<int>();
        if (rootPid <= 0)
        {
            return result;
        }

        var childrenByParent = new Dictionary<int, List<int>>();
        foreach (var (pid, parentPid) in snapshot)
        {
            if (!childrenByParent.TryGetValue(parentPid, out var children))
            {
                children = [];
                childrenByParent[parentPid] = children;
            }

            children.Add(pid);
        }

        var queue = new Queue<int>();
        queue.Enqueue(rootPid);
        result.Add(rootPid);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (childrenByParent.TryGetValue(current, out var children))
            {
                foreach (var child in children)
                {
                    if (result.Add(child))
                    {
                        queue.Enqueue(child);
                    }
                }
            }
        }

        return result;
    }

    [SupportedOSPlatform("windows")]
    [DllImport(User32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [SupportedOSPlatform("windows")]
    [DllImport(User32, SetLastError = true)]
    internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [SupportedOSPlatform("windows")]
    [DllImport(User32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(IntPtr hWnd);

    [SupportedOSPlatform("windows")]
    [DllImport(User32)]
    internal static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [SupportedOSPlatform("windows")]
    [DllImport(User32, CharSet = CharSet.Unicode)]
    internal static extern int GetWindowTextLengthW(IntPtr hWnd);

    [SupportedOSPlatform("windows")]
    [DllImport(User32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [SupportedOSPlatform("windows")]
    [DllImport(User32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [SupportedOSPlatform("windows")]
    [DllImport(Kernel32, SetLastError = true)]
    internal static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [SupportedOSPlatform("windows")]
    [DllImport(Kernel32, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [SupportedOSPlatform("windows")]
    [DllImport(Kernel32, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [SupportedOSPlatform("windows")]
    [DllImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseHandle(IntPtr hObject);
}
