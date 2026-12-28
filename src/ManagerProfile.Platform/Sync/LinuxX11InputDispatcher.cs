using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Windows;
using ManagerProfile.Platform.Processes;

namespace ManagerProfile.Platform.Sync;

/// <summary>
/// Linux X11 input dispatcher delivering synchronized pointer/scroll/keyboard events
/// to slave browser windows using <c>libX11</c> (<c>XSendEvent</c>) and optional <c>libXtst</c> helpers.
/// </summary>
public sealed class LinuxX11InputDispatcher : IInputDispatcher, IDisposable
{
    private readonly object _displayLock = new();
    private readonly SyntheticEventTracker _echoTracker;
    private readonly Func<string, string?> _getEnv;
    private IntPtr _display;
    private IntPtr _netWmPidAtom;
    private bool _disposed;

    public LinuxX11InputDispatcher(
        SyntheticEventTracker? echoTracker = null,
        Func<string, string?>? getEnv = null)
    {
        _echoTracker = echoTracker ?? new SyntheticEventTracker();
        _getEnv = getEnv ?? Environment.GetEnvironmentVariable;
    }

    public bool IsSupported => OperatingSystem.IsLinux() && LinuxX11Native.CheckEnvironment(_getEnv) is null;

    public string? UnsupportedReason =>
        !OperatingSystem.IsLinux()
            ? "LinuxX11InputDispatcher chỉ hỗ trợ trên Linux X11."
            : LinuxX11Native.CheckEnvironment(_getEnv);

    public bool IsTargetFocused(WindowTarget target)
    {
        if (!IsSupported || !OperatingSystem.IsLinux())
        {
            return false;
        }

        lock (_displayLock)
        {
            var dpy = EnsureDisplay();
            if (dpy == IntPtr.Zero)
            {
                return false;
            }

            _ = LinuxX11Native.XGetInputFocus(dpy, out var focused, out _);
            if (focused == IntPtr.Zero)
            {
                return false;
            }

            var candidatePids = ExpandProcessTreePids(target);
            var root = LinuxX11Native.XDefaultRootWindow(dpy);
            var current = focused;

            // Walk ancestor windows up to root to match Chromium's top-level _NET_WM_PID.
            for (var depth = 0; depth < 12 && current != IntPtr.Zero && current != root; depth++)
            {
                if (TryGetWindowPid(dpy, current, out var pid) && candidatePids.Contains(pid))
                {
                    return true;
                }

                if (LinuxX11Native.XQueryTree(dpy, current, out _, out var parent, out var children, out _) == 0)
                {
                    break;
                }

                if (children != IntPtr.Zero)
                {
                    _ = LinuxX11Native.XFree(children);
                }

                current = parent;
            }

            return false;
        }
    }

    public bool TryGetClientArea(WindowTarget target, out WindowBounds bounds)
    {
        bounds = new WindowBounds(0, 0, 0, 0);
        if (!IsSupported || !OperatingSystem.IsLinux())
        {
            return false;
        }

        lock (_displayLock)
        {
            var dpy = EnsureDisplay();
            if (dpy == IntPtr.Zero)
            {
                return false;
            }

            var window = FindTopLevelWindowForTarget(dpy, target);
            if (window == IntPtr.Zero)
            {
                return false;
            }

            if (LinuxX11Native.XGetWindowAttributes(dpy, window, out var attrs) == 0 ||
                attrs.width <= 0 || attrs.height <= 0)
            {
                return false;
            }

            var root = LinuxX11Native.XDefaultRootWindow(dpy);
            if (!LinuxX11Native.XTranslateCoordinates(dpy, window, root, 0, 0, out var absX, out var absY, out _))
            {
                absX = attrs.x;
                absY = attrs.y;
            }

            bounds = new WindowBounds(absX, absY, attrs.width, attrs.height);
            return true;
        }
    }

    public Task DispatchAsync(
        WindowTarget target,
        SyncInputEvent inputEvent,
        int? slaveClientX,
        int? slaveClientY,
        CancellationToken cancellationToken = default)
    {
        if (!IsSupported || !OperatingSystem.IsLinux() || cancellationToken.IsCancellationRequested)
        {
            return Task.CompletedTask;
        }

        lock (_displayLock)
        {
            var dpy = EnsureDisplay();
            if (dpy == IntPtr.Zero)
            {
                return Task.CompletedTask;
            }

            var window = FindTopLevelWindowForTarget(dpy, target);
            if (window == IntPtr.Zero)
            {
                return Task.CompletedTask;
            }

            var root = LinuxX11Native.XDefaultRootWindow(dpy);
            var screenX = slaveClientX ?? 0;
            var screenY = slaveClientY ?? 0;
            if (slaveClientX.HasValue && slaveClientY.HasValue)
            {
                _ = LinuxX11Native.XTranslateCoordinates(
                    dpy,
                    window,
                    root,
                    slaveClientX.Value,
                    slaveClientY.Value,
                    out screenX,
                    out screenY,
                    out _);
            }

            switch (inputEvent.EventType)
            {
                case SyncInputEventType.MouseMove when slaveClientX.HasValue && slaveClientY.HasValue:
                {
                    _echoTracker.Record(LinuxX11Native.BuildSyntheticSignature(SyncInputEventType.MouseMove, 0));
                    var ev = new LinuxX11Native.XEvent
                    {
                        xmotion = new LinuxX11Native.XMotionEvent
                        {
                            type = LinuxX11Native.MotionNotify,
                            send_event = 1,
                            display = dpy,
                            window = window,
                            root = root,
                            x = slaveClientX.Value,
                            y = slaveClientY.Value,
                            x_root = screenX,
                            y_root = screenY,
                            same_screen = 1,
                        },
                    };
                    _ = LinuxX11Native.XSendEvent(dpy, window, false, (nint)LinuxX11Native.PointerMotionMask, ref ev);
                    break;
                }

                case SyncInputEventType.MouseDown when slaveClientX.HasValue && slaveClientY.HasValue:
                {
                    var xButton = LinuxX11Native.MapButtonToX11(inputEvent.Button);
                    _echoTracker.Record(LinuxX11Native.BuildSyntheticSignature(SyncInputEventType.MouseDown, xButton));
                    SendButtonEvent(dpy, window, root, LinuxX11Native.ButtonPress, LinuxX11Native.ButtonPressMask, xButton, slaveClientX.Value, slaveClientY.Value, screenX, screenY);
                    break;
                }

                case SyncInputEventType.MouseUp when slaveClientX.HasValue && slaveClientY.HasValue:
                {
                    var xButton = LinuxX11Native.MapButtonToX11(inputEvent.Button);
                    _echoTracker.Record(LinuxX11Native.BuildSyntheticSignature(SyncInputEventType.MouseUp, xButton));
                    SendButtonEvent(dpy, window, root, LinuxX11Native.ButtonRelease, LinuxX11Native.ButtonReleaseMask, xButton, slaveClientX.Value, slaveClientY.Value, screenX, screenY);
                    break;
                }

                case SyncInputEventType.MouseWheel when slaveClientX.HasValue && slaveClientY.HasValue && inputEvent.WheelDelta != 0:
                {
                    var wheelButton = inputEvent.WheelDelta > 0 ? LinuxX11Native.Button4 : LinuxX11Native.Button5;
                    var steps = Math.Clamp(Math.Abs(inputEvent.WheelDelta) / 120, 1, 5);
                    for (var i = 0; i < steps; i++)
                    {
                        _echoTracker.Record(LinuxX11Native.BuildSyntheticSignature(SyncInputEventType.MouseDown, wheelButton));
                        SendButtonEvent(dpy, window, root, LinuxX11Native.ButtonPress, LinuxX11Native.ButtonPressMask, wheelButton, slaveClientX.Value, slaveClientY.Value, screenX, screenY);
                        SendButtonEvent(dpy, window, root, LinuxX11Native.ButtonRelease, LinuxX11Native.ButtonReleaseMask, wheelButton, slaveClientX.Value, slaveClientY.Value, screenX, screenY);
                    }

                    break;
                }

                case SyncInputEventType.KeyDown:
                case SyncInputEventType.KeyUp:
                {
                    var keycode = inputEvent.ScanCode != 0
                        ? inputEvent.ScanCode
                        : LinuxX11Native.XKeysymToKeycode(dpy, inputEvent.VirtualKeyCode);
                    if (keycode == 0)
                    {
                        break;
                    }

                    var isDown = inputEvent.EventType == SyncInputEventType.KeyDown;
                    _echoTracker.Record(LinuxX11Native.BuildSyntheticSignature(inputEvent.EventType, keycode));
                    var ev = new LinuxX11Native.XEvent
                    {
                        xkey = new LinuxX11Native.XKeyEvent
                        {
                            type = isDown ? LinuxX11Native.KeyPress : LinuxX11Native.KeyRelease,
                            send_event = 1,
                            display = dpy,
                            window = window,
                            root = root,
                            keycode = keycode,
                            same_screen = 1,
                        },
                    };
                    var mask = isDown ? LinuxX11Native.KeyPressMask : LinuxX11Native.KeyReleaseMask;
                    _ = LinuxX11Native.XSendEvent(dpy, window, false, (nint)mask, ref ev);
                    break;
                }
            }

            _ = LinuxX11Native.XFlush(dpy);
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        lock (_displayLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (OperatingSystem.IsLinux() && _display != IntPtr.Zero)
            {
                try { _ = LinuxX11Native.XCloseDisplay(_display); } catch { }
                _display = IntPtr.Zero;
            }
        }
    }

    [SupportedOSPlatform("linux")]
    private IntPtr EnsureDisplay()
    {
        if (_disposed)
        {
            return IntPtr.Zero;
        }

        if (_display != IntPtr.Zero)
        {
            return _display;
        }

        try
        {
            _display = LinuxX11Native.XOpenDisplay(null);
            if (_display != IntPtr.Zero)
            {
                _netWmPidAtom = LinuxX11Native.XInternAtom(_display, "_NET_WM_PID", false);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _display = IntPtr.Zero;
        }

        return _display;
    }

    [SupportedOSPlatform("linux")]
    private static void SendButtonEvent(
        IntPtr dpy,
        IntPtr window,
        IntPtr root,
        int type,
        long mask,
        uint button,
        int x,
        int y,
        int screenX,
        int screenY)
    {
        var ev = new LinuxX11Native.XEvent
        {
            xbutton = new LinuxX11Native.XButtonEvent
            {
                type = type,
                send_event = 1,
                display = dpy,
                window = window,
                root = root,
                x = x,
                y = y,
                x_root = screenX,
                y_root = screenY,
                button = button,
                same_screen = 1,
            },
        };
        _ = LinuxX11Native.XSendEvent(dpy, window, false, (nint)mask, ref ev);
    }

    [SupportedOSPlatform("linux")]
    private IntPtr FindTopLevelWindowForTarget(IntPtr dpy, WindowTarget target)
    {
        var root = LinuxX11Native.XDefaultRootWindow(dpy);
        var pids = ExpandProcessTreePids(target);
        return SearchWindowTree(dpy, root, pids, maxDepth: 4);
    }

    [SupportedOSPlatform("linux")]
    private IntPtr SearchWindowTree(IntPtr dpy, IntPtr window, HashSet<int> candidatePids, int maxDepth)
    {
        if (maxDepth < 0 || LinuxX11Native.XQueryTree(dpy, window, out _, out _, out var childrenPtr, out var count) == 0)
        {
            return IntPtr.Zero;
        }

        try
        {
            if (childrenPtr == IntPtr.Zero || count == 0)
            {
                return IntPtr.Zero;
            }

            var children = new IntPtr[count];
            Marshal.Copy(childrenPtr, children, 0, (int)count);

            for (var i = children.Length - 1; i >= 0; i--)
            {
                var child = children[i];
                if (TryGetWindowPid(dpy, child, out var pid) &&
                    candidatePids.Contains(pid) &&
                    LinuxX11Native.XGetWindowAttributes(dpy, child, out var attrs) != 0 &&
                    attrs.map_state == LinuxX11Native.IsViewable &&
                    attrs.width >= 100 && attrs.height >= 100)
                {
                    return child;
                }
            }

            foreach (var child in children)
            {
                var nested = SearchWindowTree(dpy, child, candidatePids, maxDepth - 1);
                if (nested != IntPtr.Zero)
                {
                    return nested;
                }
            }

            return IntPtr.Zero;
        }
        finally
        {
            if (childrenPtr != IntPtr.Zero)
            {
                _ = LinuxX11Native.XFree(childrenPtr);
            }
        }
    }

    [SupportedOSPlatform("linux")]
    private bool TryGetWindowPid(IntPtr dpy, IntPtr window, out int pid)
    {
        pid = 0;
        if (_netWmPidAtom == IntPtr.Zero)
        {
            return false;
        }

        var status = LinuxX11Native.XGetWindowProperty(
            dpy,
            window,
            _netWmPidAtom,
            0,
            1,
            false,
            (IntPtr)LinuxX11Native.XA_CARDINAL,
            out _,
            out var format,
            out var items,
            out _,
            out var propPtr);

        if (status != 0 || propPtr == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (format == 32 && items >= 1)
            {
                pid = unchecked((int)Marshal.ReadInt32(propPtr));
                return pid > 0;
            }

            return false;
        }
        finally
        {
            _ = LinuxX11Native.XFree(propPtr);
        }
    }

    [SupportedOSPlatform("linux")]
    private static HashSet<int> ExpandProcessTreePids(WindowTarget target)
    {
        var parentPgid = PosixProcessNative.GetCurrentProcessGroupId();
        var measurement = LinuxProcMemoryReader.MeasureProcessTree(target.ProcessId, target.ProcessGroupId, parentPgid);
        var set = new HashSet<int>(measurement.Pids) { target.ProcessId };
        return set;
    }
}
