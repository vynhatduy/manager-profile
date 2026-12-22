using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Platform.Windows;

namespace ManagerProfile.Platform.Sync;

public sealed class WindowsInputDispatcher : IInputDispatcher
{
    public WindowsInputDispatcher()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WindowsInputDispatcher is only supported on Windows.");
        }
    }

    public bool IsSupported => OperatingSystem.IsWindows();
    public string? UnsupportedReason => OperatingSystem.IsWindows() ? null : "WindowsInputDispatcher requires Windows.";

    public bool IsTargetFocused(WindowTarget target)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var fg = WindowsInputNative.GetForegroundWindow();
        if (fg == IntPtr.Zero)
        {
            return false;
        }

        _ = WindowsWindowNative.GetWindowThreadProcessId(fg, out var fgPid);
        if (fgPid == 0)
        {
            return false;
        }

        var snapshot = SnapshotProcesses();
        var pids = WindowsWindowNative.ExpandDescendantPids(target.ProcessId, snapshot);
        return pids.Contains(unchecked((int)fgPid));
    }

    public bool TryGetClientArea(WindowTarget target, out WindowBounds bounds)
    {
        bounds = new WindowBounds(0, 0, 0, 0);
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var hWnd = FindWindowHandle(target.ProcessId);
        if (hWnd == IntPtr.Zero)
        {
            return false;
        }

        if (!WindowsInputNative.GetClientRect(hWnd, out var rect))
        {
            return false;
        }

        var topLeft = new WindowsInputNative.POINT { X = 0, Y = 0 };
        if (!WindowsInputNative.ClientToScreen(hWnd, ref topLeft))
        {
            return false;
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        bounds = new WindowBounds(topLeft.X, topLeft.Y, width, height);
        return true;
    }

    public Task DispatchAsync(
        WindowTarget target,
        SyncInputEvent inputEvent,
        int? slaveClientX,
        int? slaveClientY,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows() || cancellationToken.IsCancellationRequested)
        {
            return Task.CompletedTask;
        }

        DispatchWindows(target, inputEvent, slaveClientX, slaveClientY);
        return Task.CompletedTask;
    }

    [SupportedOSPlatform("windows")]
    private static void DispatchWindows(WindowTarget target, SyncInputEvent ev, int? clientX, int? clientY)
    {
        var hWnd = FindWindowHandle(target.ProcessId);
        if (hWnd == IntPtr.Zero)
        {
            return;
        }

        switch (ev.EventType)
        {
            case SyncInputEventType.MouseMove when clientX.HasValue && clientY.HasValue:
                WindowsInputNative.PostMessageW(hWnd, WindowsInputNative.WM_MOUSEMOVE, IntPtr.Zero, WindowsInputNative.MakeLParam(clientX.Value, clientY.Value));
                break;

            case SyncInputEventType.MouseDown when clientX.HasValue && clientY.HasValue:
            {
                var (msg, wParam) = ev.Button switch
                {
                    SyncMouseButton.Right => (WindowsInputNative.WM_RBUTTONDOWN, (IntPtr)WindowsInputNative.MK_RBUTTON),
                    SyncMouseButton.Middle => (WindowsInputNative.WM_MBUTTONDOWN, (IntPtr)WindowsInputNative.MK_MBUTTON),
                    _ => (WindowsInputNative.WM_LBUTTONDOWN, (IntPtr)WindowsInputNative.MK_LBUTTON),
                };
                WindowsInputNative.PostMessageW(hWnd, msg, wParam, WindowsInputNative.MakeLParam(clientX.Value, clientY.Value));
                break;
            }

            case SyncInputEventType.MouseUp when clientX.HasValue && clientY.HasValue:
            {
                var msg = ev.Button switch
                {
                    SyncMouseButton.Right => WindowsInputNative.WM_RBUTTONUP,
                    SyncMouseButton.Middle => WindowsInputNative.WM_MBUTTONUP,
                    _ => WindowsInputNative.WM_LBUTTONUP,
                };
                WindowsInputNative.PostMessageW(hWnd, msg, IntPtr.Zero, WindowsInputNative.MakeLParam(clientX.Value, clientY.Value));
                break;
            }

            case SyncInputEventType.MouseWheel when clientX.HasValue && clientY.HasValue:
            {
                var screenPt = new WindowsInputNative.POINT { X = clientX.Value, Y = clientY.Value };
                WindowsInputNative.ClientToScreen(hWnd, ref screenPt);
                WindowsInputNative.PostMessageW(
                    hWnd,
                    WindowsInputNative.WM_MOUSEWHEEL,
                    WindowsInputNative.MakeWheelWParam(ev.WheelDelta),
                    WindowsInputNative.MakeLParam(screenPt.X, screenPt.Y));
                break;
            }

            case SyncInputEventType.KeyDown:
            {
                var scan = ev.ScanCode != 0 ? ev.ScanCode : WindowsInputNative.MapVirtualKeyW(ev.VirtualKeyCode, WindowsInputNative.MAPVK_VK_TO_VSC);
                WindowsInputNative.PostMessageW(
                    hWnd,
                    WindowsInputNative.WM_KEYDOWN,
                    (IntPtr)ev.VirtualKeyCode,
                    WindowsInputNative.MakeKeyLParam(scan, ev.IsExtendedKey, isKeyUp: false));
                break;
            }

            case SyncInputEventType.KeyUp:
            {
                var scan = ev.ScanCode != 0 ? ev.ScanCode : WindowsInputNative.MapVirtualKeyW(ev.VirtualKeyCode, WindowsInputNative.MAPVK_VK_TO_VSC);
                WindowsInputNative.PostMessageW(
                    hWnd,
                    WindowsInputNative.WM_KEYUP,
                    (IntPtr)ev.VirtualKeyCode,
                    WindowsInputNative.MakeKeyLParam(scan, ev.IsExtendedKey, isKeyUp: true));
                break;
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static IntPtr FindWindowHandle(int rootPid)
    {
        var pids = WindowsWindowNative.ExpandDescendantPids(rootPid, SnapshotProcesses());
        IntPtr found = IntPtr.Zero;

        WindowsWindowNative.EnumWindows((hWnd, lParam) =>
        {
            if (!WindowsWindowNative.IsWindowVisible(hWnd) ||
                WindowsWindowNative.GetWindow(hWnd, WindowsWindowNative.GW_OWNER) != IntPtr.Zero ||
                WindowsWindowNative.GetWindowTextLengthW(hWnd) <= 0)
            {
                return true;
            }

            _ = WindowsWindowNative.GetWindowThreadProcessId(hWnd, out var pid);
            if (pid > 0 && pids.Contains(unchecked((int)pid)))
            {
                found = hWnd;
                return false;
            }

            return true;
        }, IntPtr.Zero);

        return found;
    }

    [SupportedOSPlatform("windows")]
    private static List<(int Pid, int ParentPid)> SnapshotProcesses()
    {
        var result = new List<(int Pid, int ParentPid)>();
        var snapshot = WindowsWindowNative.CreateToolhelp32Snapshot(WindowsWindowNative.TH32CS_SNAPPROCESS, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return result;
        }

        try
        {
            var entry = new WindowsWindowNative.PROCESSENTRY32W
            {
                dwSize = (uint)Marshal.SizeOf<WindowsWindowNative.PROCESSENTRY32W>(),
            };

            if (WindowsWindowNative.Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    result.Add((unchecked((int)entry.th32ProcessID), unchecked((int)entry.th32ParentProcessID)));
                }
                while (WindowsWindowNative.Process32NextW(snapshot, ref entry));
            }
        }
        finally
        {
            WindowsWindowNative.CloseHandle(snapshot);
        }

        return result;
    }
}
