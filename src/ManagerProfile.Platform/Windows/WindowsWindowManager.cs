using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Windows;

namespace ManagerProfile.Platform.Windows;

public sealed class WindowsWindowManager : IWindowManager
{
    private readonly IWindowLayoutCalculator _calculator;

    public WindowsWindowManager(IWindowLayoutCalculator? calculator = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WindowsWindowManager is only supported on Windows.");
        }

        _calculator = calculator ?? new WindowLayoutCalculator();
    }

    public Task<WindowArrangeResult> ArrangeWindowsAsync(
        IReadOnlyList<WindowTarget> targets,
        ScreenWorkArea workArea,
        WindowLayoutOptions options,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WindowsWindowManager is only supported on Windows.");
        }

        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(workArea);
        ArgumentNullException.ThrowIfNull(options);

        if (targets.Count == 0)
        {
            return Task.FromResult(new WindowArrangeResult(true, 0, 0, "No running windows to arrange."));
        }

        var boundsList = _calculator.Calculate(targets.Count, workArea, options);
        var processSnapshot = SnapshotProcesses();
        var topLevelWindows = EnumerateTopLevelWindows();
        var arranged = 0;

        for (var i = 0; i < targets.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetPids = WindowsWindowNative.ExpandDescendantPids(targets[i].ProcessId, processSnapshot);
            var hWnd = topLevelWindows.FirstOrDefault(w => targetPids.Contains(w.Pid)).Handle;
            if (hWnd == IntPtr.Zero)
            {
                continue;
            }

            var bounds = boundsList[i];
            WindowsWindowNative.ShowWindow(hWnd, WindowsWindowNative.SW_RESTORE);
            if (WindowsWindowNative.SetWindowPos(
                    hWnd,
                    IntPtr.Zero,
                    bounds.X,
                    bounds.Y,
                    bounds.Width,
                    bounds.Height,
                    WindowsWindowNative.DefaultWindowPosFlags))
            {
                arranged++;
            }
        }

        var msg = arranged == targets.Count
            ? $"Arranged {arranged} window(s)."
            : $"Arranged {arranged}/{targets.Count} window(s).";

        return Task.FromResult(new WindowArrangeResult(arranged > 0, arranged, targets.Count, msg));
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

    [SupportedOSPlatform("windows")]
    private static List<(IntPtr Handle, int Pid)> EnumerateTopLevelWindows()
    {
        var windows = new List<(IntPtr Handle, int Pid)>();
        WindowsWindowNative.EnumWindows((hWnd, lParam) =>
        {
            if (!WindowsWindowNative.IsWindowVisible(hWnd))
            {
                return true;
            }

            if (WindowsWindowNative.GetWindow(hWnd, WindowsWindowNative.GW_OWNER) != IntPtr.Zero)
            {
                return true;
            }

            if (WindowsWindowNative.GetWindowTextLengthW(hWnd) <= 0)
            {
                return true;
            }

            _ = WindowsWindowNative.GetWindowThreadProcessId(hWnd, out var pid);
            if (pid > 0)
            {
                windows.Add((hWnd, unchecked((int)pid)));
            }

            return true;
        }, IntPtr.Zero);

        return windows;
    }
}
