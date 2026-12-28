using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Platform.Sync;

internal static class MacOsInputNative
{
    internal const string ApplicationServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    internal const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    internal const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    internal const uint SyncExtraInfoTag = WindowSyncConstants.SyncExtraInfoTag;

    // CGEventTap constants
    internal const uint kCGHIDEventTap = 0u;
    internal const uint kCGSessionEventTap = 1u;
    internal const uint kCGHeadInsertEventTap = 0u;
    internal const uint kCGEventTapOptionListenOnly = 1u;

    // CGEventType constants
    internal const uint kCGEventLeftMouseDown = 1u;
    internal const uint kCGEventLeftMouseUp = 2u;
    internal const uint kCGEventRightMouseDown = 3u;
    internal const uint kCGEventRightMouseUp = 4u;
    internal const uint kCGEventMouseMoved = 5u;
    internal const uint kCGEventLeftMouseDragged = 6u;
    internal const uint kCGEventRightMouseDragged = 7u;
    internal const uint kCGEventKeyDown = 10u;
    internal const uint kCGEventKeyUp = 11u;
    internal const uint kCGEventScrollWheel = 22u;
    internal const uint kCGEventOtherMouseDown = 25u;
    internal const uint kCGEventOtherMouseUp = 26u;
    internal const uint kCGEventOtherMouseDragged = 27u;
    internal const uint kCGEventTapDisabledByTimeout = 0xFFFFFFFEu;

    // CGMouseButton constants
    internal const uint kCGMouseButtonLeft = 0u;
    internal const uint kCGMouseButtonRight = 1u;
    internal const uint kCGMouseButtonCenter = 2u;

    // CGEventField constants
    internal const uint kCGKeyboardEventKeycode = 9u;
    internal const uint kCGScrollWheelEventDeltaAxis1 = 11u;
    internal const uint kCGEventSourceUserData = 42u;

    // CGScrollEventUnit constants
    internal const uint kCGScrollEventUnitLine = 1u;

    internal const string AccessibilityPermissionMessage =
        "Chưa được cấp quyền Accessibility trên macOS. Vui lòng mở System Settings → Privacy & Security → Accessibility và bật quyền cho ManagerProfile.";

    [StructLayout(LayoutKind.Sequential)]
    internal struct CGPoint
    {
        public double X;
        public double Y;
    }

    internal delegate IntPtr CGEventTapCallBack(IntPtr proxy, uint type, IntPtr eventRef, IntPtr userInfo);

    internal static bool IsSyntheticEvent(long userData) =>
        unchecked((uint)userData) == SyncExtraInfoTag;

    internal static ulong BuildEventMask() =>
        (1UL << (int)kCGEventLeftMouseDown) |
        (1UL << (int)kCGEventLeftMouseUp) |
        (1UL << (int)kCGEventRightMouseDown) |
        (1UL << (int)kCGEventRightMouseUp) |
        (1UL << (int)kCGEventMouseMoved) |
        (1UL << (int)kCGEventLeftMouseDragged) |
        (1UL << (int)kCGEventRightMouseDragged) |
        (1UL << (int)kCGEventKeyDown) |
        (1UL << (int)kCGEventKeyUp) |
        (1UL << (int)kCGEventScrollWheel) |
        (1UL << (int)kCGEventOtherMouseDown) |
        (1UL << (int)kCGEventOtherMouseUp);

    internal static uint MapMouseButton(SyncMouseButton button) => button switch
    {
        SyncMouseButton.Right => kCGMouseButtonRight,
        SyncMouseButton.Middle => kCGMouseButtonCenter,
        _ => kCGMouseButtonLeft,
    };

    [SupportedOSPlatform("macos")]
    internal static IntPtr GetRunLoopCommonModes()
    {
        if (NativeLibrary.TryLoad(CoreFoundation, out var lib) &&
            NativeLibrary.TryGetExport(lib, "kCFRunLoopCommonModes", out var sym))
        {
            return Marshal.ReadIntPtr(sym);
        }

        return IntPtr.Zero;
    }

    [SupportedOSPlatform("macos")]
    [DllImport(ApplicationServices)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool AXIsProcessTrusted();

    [SupportedOSPlatform("macos")]
    [DllImport(CoreGraphics)]
    internal static extern IntPtr CGEventTapCreate(
        uint tap,
        uint place,
        uint options,
        ulong eventsOfInterest,
        CGEventTapCallBack callback,
        IntPtr userInfo);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreGraphics)]
    internal static extern void CGEventTapEnable(
        IntPtr tap,
        [MarshalAs(UnmanagedType.I1)] bool enable);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreFoundation)]
    internal static extern IntPtr CFMachPortCreateRunLoopSource(
        IntPtr allocator,
        IntPtr tap,
        nint order);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreFoundation)]
    internal static extern IntPtr CFRunLoopGetCurrent();

    [SupportedOSPlatform("macos")]
    [DllImport(CoreFoundation)]
    internal static extern void CFRunLoopAddSource(IntPtr rl, IntPtr source, IntPtr mode);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreFoundation)]
    internal static extern void CFRunLoopRemoveSource(IntPtr rl, IntPtr source, IntPtr mode);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreFoundation)]
    internal static extern void CFRunLoopRun();

    [SupportedOSPlatform("macos")]
    [DllImport(CoreFoundation)]
    internal static extern void CFRunLoopStop(IntPtr rl);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreFoundation)]
    internal static extern void CFRelease(IntPtr cf);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreGraphics)]
    internal static extern CGPoint CGEventGetLocation(IntPtr eventRef);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreGraphics)]
    internal static extern long CGEventGetIntegerValueField(IntPtr eventRef, uint field);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreGraphics)]
    internal static extern void CGEventSetIntegerValueField(IntPtr eventRef, uint field, long value);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreGraphics)]
    internal static extern IntPtr CGEventCreateMouseEvent(
        IntPtr source,
        uint mouseType,
        CGPoint mouseCursorPosition,
        uint mouseButton);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreGraphics)]
    internal static extern IntPtr CGEventCreateKeyboardEvent(
        IntPtr source,
        ushort virtualKey,
        [MarshalAs(UnmanagedType.I1)] bool keyDown);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreGraphics)]
    internal static extern IntPtr CGEventCreateScrollWheelEvent(
        IntPtr source,
        uint units,
        uint wheelCount,
        int wheel1);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreGraphics)]
    internal static extern void CGEventPost(uint tap, IntPtr eventRef);

    [SupportedOSPlatform("macos")]
    [DllImport(CoreGraphics)]
    internal static extern void CGEventPostToPid(int pid, IntPtr eventRef);
}
