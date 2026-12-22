using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ManagerProfile.Platform.Sync;

internal static class WindowsInputNative
{
    internal const string User32 = "user32.dll";
    internal const string Kernel32 = "kernel32.dll";

    internal const int WH_KEYBOARD_LL = 13;
    internal const int WH_MOUSE_LL = 14;
    internal const uint LLMHF_INJECTED = 0x00000001u;
    internal const uint LLKHF_INJECTED = 0x00000010u;
    internal const uint LLKHF_EXTENDED = 0x00000001u;
    internal const uint SyncExtraInfoTag = 0x4D505359u; // "MPSY"

    internal const uint WM_QUIT = 0x0012u;
    internal const uint WM_KEYDOWN = 0x0100u;
    internal const uint WM_KEYUP = 0x0101u;
    internal const uint WM_SYSKEYDOWN = 0x0104u;
    internal const uint WM_SYSKEYUP = 0x0105u;
    internal const uint WM_MOUSEMOVE = 0x0200u;
    internal const uint WM_LBUTTONDOWN = 0x0201u;
    internal const uint WM_LBUTTONUP = 0x0202u;
    internal const uint WM_RBUTTONDOWN = 0x0204u;
    internal const uint WM_RBUTTONUP = 0x0205u;
    internal const uint WM_MBUTTONDOWN = 0x0207u;
    internal const uint WM_MBUTTONUP = 0x0208u;
    internal const uint WM_MOUSEWHEEL = 0x020Au;

    internal const uint MK_LBUTTON = 0x0001u;
    internal const uint MK_RBUTTON = 0x0002u;
    internal const uint MK_MBUTTON = 0x0010u;
    internal const uint MAPVK_VK_TO_VSC = 0u;

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public UIntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    internal delegate IntPtr LowLevelHookProc(int nCode, IntPtr wParam, IntPtr lParam);

    internal static bool IsInjectedMouse(uint flags, UIntPtr extraInfo) =>
        (flags & LLMHF_INJECTED) != 0 || extraInfo == (UIntPtr)SyncExtraInfoTag;

    internal static bool IsInjectedKeyboard(uint flags, UIntPtr extraInfo) =>
        (flags & LLKHF_INJECTED) != 0 || extraInfo == (UIntPtr)SyncExtraInfoTag;

    internal static IntPtr MakeLParam(int x, int y) =>
        (IntPtr)(((y & 0xFFFF) << 16) | (x & 0xFFFF));

    internal static IntPtr MakeWheelWParam(int delta) =>
        (IntPtr)((delta & 0xFFFF) << 16);

    internal static IntPtr MakeKeyLParam(uint scanCode, bool isExtended, bool isKeyUp)
    {
        uint value = 1u | ((scanCode & 0xFFu) << 16);
        if (isExtended)
        {
            value |= 1u << 24;
        }

        if (isKeyUp)
        {
            value |= (1u << 30) | (1u << 31);
        }

        return (IntPtr)unchecked((int)value);
    }

    [SupportedOSPlatform("windows")]
    [DllImport(User32, SetLastError = true)]
    internal static extern IntPtr SetWindowsHookExW(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId);

    [SupportedOSPlatform("windows")]
    [DllImport(User32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [SupportedOSPlatform("windows")]
    [DllImport(User32)]
    internal static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [SupportedOSPlatform("windows")]
    [DllImport(User32)]
    internal static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [SupportedOSPlatform("windows")]
    [DllImport(User32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool TranslateMessage(ref MSG lpMsg);

    [SupportedOSPlatform("windows")]
    [DllImport(User32)]
    internal static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [SupportedOSPlatform("windows")]
    [DllImport(User32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PostThreadMessageW(uint idThread, uint msg, UIntPtr wParam, IntPtr lParam);

    [SupportedOSPlatform("windows")]
    [DllImport(User32)]
    internal static extern IntPtr GetForegroundWindow();

    [SupportedOSPlatform("windows")]
    [DllImport(User32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetClientRect(IntPtr hWnd, out Windows.WindowsWindowNative.RECT lpRect);

    [SupportedOSPlatform("windows")]
    [DllImport(User32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [SupportedOSPlatform("windows")]
    [DllImport(User32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [SupportedOSPlatform("windows")]
    [DllImport(User32)]
    internal static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [SupportedOSPlatform("windows")]
    [DllImport(Kernel32)]
    internal static extern uint GetCurrentThreadId();

    [SupportedOSPlatform("windows")]
    [DllImport(Kernel32, CharSet = CharSet.Unicode)]
    internal static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
