using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Platform.Sync;

internal static class LinuxX11Native
{
    internal const string LibX11 = "libX11.so.6";
    internal const string LibXtst = "libXtst.so.6";

    // X11 Event Types
    internal const int KeyPress = 2;
    internal const int KeyRelease = 3;
    internal const int ButtonPress = 4;
    internal const int ButtonRelease = 5;
    internal const int MotionNotify = 6;

    // X11 Event Masks
    internal const long KeyPressMask = 1L << 0;
    internal const long KeyReleaseMask = 1L << 1;
    internal const long ButtonPressMask = 1L << 2;
    internal const long ButtonReleaseMask = 1L << 3;
    internal const long PointerMotionMask = 1L << 6;

    // X11 Mouse Buttons & State Masks
    internal const uint Button1 = 1;
    internal const uint Button2 = 2;
    internal const uint Button3 = 3;
    internal const uint Button4 = 4; // Wheel Up
    internal const uint Button5 = 5; // Wheel Down

    internal const uint Button1Mask = 1u << 8;
    internal const uint Button2Mask = 1u << 9;
    internal const uint Button3Mask = 1u << 10;

    internal const int NotifyNormal = 0;
    internal const int PropModeReplace = 0;
    internal const int XA_CARDINAL = 6;
    internal const int IsViewable = 2;

    internal const uint SyncExtraInfoTag = WindowSyncConstants.SyncExtraInfoTag;

    [StructLayout(LayoutKind.Sequential)]
    internal struct XKeyEvent
    {
        public int type;
        public nuint serial;
        public int send_event;
        public IntPtr display;
        public IntPtr window;
        public IntPtr root;
        public IntPtr subwindow;
        public nuint time;
        public int x;
        public int y;
        public int x_root;
        public int y_root;
        public uint state;
        public uint keycode;
        public int same_screen;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct XButtonEvent
    {
        public int type;
        public nuint serial;
        public int send_event;
        public IntPtr display;
        public IntPtr window;
        public IntPtr root;
        public IntPtr subwindow;
        public nuint time;
        public int x;
        public int y;
        public int x_root;
        public int y_root;
        public uint state;
        public uint button;
        public int same_screen;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct XMotionEvent
    {
        public int type;
        public nuint serial;
        public int send_event;
        public IntPtr display;
        public IntPtr window;
        public IntPtr root;
        public IntPtr subwindow;
        public nuint time;
        public int x;
        public int y;
        public int x_root;
        public int y_root;
        public uint state;
        public byte is_hint;
        public int same_screen;
    }

    [StructLayout(LayoutKind.Explicit, Size = 192)]
    internal struct XEvent
    {
        [FieldOffset(0)]
        public int type;

        [FieldOffset(0)]
        public XKeyEvent xkey;

        [FieldOffset(0)]
        public XButtonEvent xbutton;

        [FieldOffset(0)]
        public XMotionEvent xmotion;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct XWindowAttributes
    {
        public int x;
        public int y;
        public int width;
        public int height;
        public int border_width;
        public int depth;
        public IntPtr visual;
        public IntPtr root;
        public int windowClass;
        public int bit_gravity;
        public int win_gravity;
        public int backing_store;
        public nuint backing_planes;
        public nuint backing_pixel;
        public int save_under;
        public IntPtr colormap;
        public int map_installed;
        public int map_state;
        public nint all_event_masks;
        public nint your_event_mask;
        public nint do_not_propagate_mask;
        public int override_redirect;
        public IntPtr screen;
    }

    /// <summary>
    /// Validates the Linux display session environment without touching native libraries.
    /// Returns null when X11 appears usable, or a clear Vietnamese error message otherwise.
    /// </summary>
    internal static string? CheckEnvironment(Func<string, string?>? getEnv = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var sessionType = env("XDG_SESSION_TYPE");
        var waylandDisplay = env("WAYLAND_DISPLAY");
        var x11Display = env("DISPLAY");

        if (string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(waylandDisplay))
        {
            return "Phiên hiển thị Linux Wayland không cho phép bắt/phát sự kiện chuột và bàn phím toàn cục giữa các cửa sổ. Vui lòng đăng xuất và chuyển sang phiên X11 (Xorg) để sử dụng Đồng bộ cửa sổ.";
        }

        if (string.IsNullOrWhiteSpace(x11Display))
        {
            return "Không tìm thấy biến môi trường DISPLAY cho phiên X11. Vui lòng chạy ứng dụng trong môi trường đồ họa X11 để sử dụng Đồng bộ cửa sổ.";
        }

        return null;
    }

    internal static uint MapButtonToX11(SyncMouseButton button) => button switch
    {
        SyncMouseButton.Right => Button3,
        SyncMouseButton.Middle => Button2,
        _ => Button1,
    };

    internal static string BuildSyntheticSignature(SyncInputEventType type, uint code) =>
        $"{(int)type}:{code}";

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    internal static extern IntPtr XOpenDisplay(string? displayName);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    internal static extern int XCloseDisplay(IntPtr display);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    internal static extern IntPtr XDefaultRootWindow(IntPtr display);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    internal static extern int XFlush(IntPtr display);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    internal static extern int XGetInputFocus(IntPtr display, out IntPtr focusReturn, out int revertToReturn);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool XQueryPointer(
        IntPtr display,
        IntPtr window,
        out IntPtr rootReturn,
        out IntPtr childReturn,
        out int rootXReturn,
        out int rootYReturn,
        out int winXReturn,
        out int winYReturn,
        out uint maskReturn);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    internal static extern int XGetWindowAttributes(IntPtr display, IntPtr window, out XWindowAttributes attrs);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool XTranslateCoordinates(
        IntPtr display,
        IntPtr srcW,
        IntPtr destW,
        int srcX,
        int srcY,
        out int destX,
        out int destY,
        out IntPtr childReturn);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    internal static extern int XQueryTree(
        IntPtr display,
        IntPtr window,
        out IntPtr rootReturn,
        out IntPtr parentReturn,
        out IntPtr childrenReturn,
        out uint nChildrenReturn);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    internal static extern int XFree(IntPtr data);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    internal static extern IntPtr XInternAtom(
        IntPtr display,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string atomName,
        [MarshalAs(UnmanagedType.Bool)] bool onlyIfExists);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    internal static extern int XGetWindowProperty(
        IntPtr display,
        IntPtr window,
        IntPtr property,
        nint longOffset,
        nint longLength,
        [MarshalAs(UnmanagedType.Bool)] bool delete,
        IntPtr reqType,
        out IntPtr actualTypeReturn,
        out int actualFormatReturn,
        out nuint nItemsReturn,
        out nuint bytesAfterReturn,
        out IntPtr propReturn);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    internal static extern int XQueryKeymap(IntPtr display, [Out] byte[] keysReturn);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    internal static extern byte XKeysymToKeycode(IntPtr display, nuint keysym);

    [SupportedOSPlatform("linux")]
    [DllImport(LibX11)]
    internal static extern int XSendEvent(
        IntPtr display,
        IntPtr window,
        [MarshalAs(UnmanagedType.Bool)] bool propagate,
        nint eventMask,
        ref XEvent eventSend);

    [SupportedOSPlatform("linux")]
    [DllImport(LibXtst)]
    internal static extern int XTestFakeMotionEvent(
        IntPtr display,
        int screenNumber,
        int x,
        int y,
        nuint delay);

    [SupportedOSPlatform("linux")]
    [DllImport(LibXtst)]
    internal static extern int XTestFakeButtonEvent(
        IntPtr display,
        uint button,
        [MarshalAs(UnmanagedType.Bool)] bool isPress,
        nuint delay);

    [SupportedOSPlatform("linux")]
    [DllImport(LibXtst)]
    internal static extern int XTestFakeKeyEvent(
        IntPtr display,
        uint keycode,
        [MarshalAs(UnmanagedType.Bool)] bool isPress,
        nuint delay);
}
