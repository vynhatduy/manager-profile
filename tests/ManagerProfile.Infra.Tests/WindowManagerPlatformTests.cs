using System.Runtime.InteropServices;
using ManagerProfile.Core.Models;
using ManagerProfile.Platform.Windows;

namespace ManagerProfile.Infra.Tests;

public sealed class WindowManagerPlatformTests
{
    [Fact]
    public void LinuxWindowManager_ParseWmctrlOutput_AndMatchProcessTreePids()
    {
        const string wmctrlSample = """
            0x04000003  0 1010   host1 Google Chrome - Shop US
            0x04000007  0 2022   host1
            0x04000009  0 2022   host1 Brave - Ads EU
            0x04000012 -1 9999   host1 Desktop Panel
            malformed line
            """;

        var windows = LinuxWindowManager.ParseWmctrlOutput(wmctrlSample);
        Assert.Equal(4, windows.Count);
        Assert.Equal("0x04000003", windows[0].WindowId);
        Assert.Equal(1010, windows[0].Pid);
        Assert.Equal("Google Chrome - Shop US", windows[0].Title);
        Assert.Equal(string.Empty, windows[1].Title);

        // Prefers titled window over empty-title helper window for the same child PID.
        var matched = LinuxWindowManager.FindBestMatchingWindow(windows, new HashSet<int> { 2000, 2022 });
        Assert.NotNull(matched);
        Assert.Equal("0x04000009", matched.WindowId);
        Assert.Equal("Brave - Ads EU", matched.Title);

        Assert.Null(LinuxWindowManager.FindBestMatchingWindow(windows, new HashSet<int> { 5555 }));
    }

    [Fact]
    public void LinuxWindowManager_BuildArguments_RemovesMaximize_AndFormatsMoveResize()
    {
        var unmax = LinuxWindowManager.BuildUnmaximizeArguments("0x04000003");
        Assert.Equal(["-i", "-r", "0x04000003", "-b", "remove,maximized_vert,maximized_horz"], unmax);

        var move = LinuxWindowManager.BuildMoveResizeArguments("0x04000003", new WindowBounds(-1908, 112, 940, 500));
        Assert.Equal(["-i", "-r", "0x04000003", "-e", "0,-1908,112,940,500"], move);
    }

    [Fact]
    public void LinuxWindowManager_DetectsWayland_MissingDisplay_AndMissingWmctrl()
    {
        // Pure Wayland without DISPLAY.
        var waylandMsg = LinuxWindowManager.CheckEnvironment(
            key => key == "XDG_SESSION_TYPE" ? "wayland" : null,
            () => "/usr/bin/wmctrl");
        Assert.NotNull(waylandMsg);
        Assert.Contains("Wayland", waylandMsg, StringComparison.OrdinalIgnoreCase);

        // Missing DISPLAY.
        var noDisplayMsg = LinuxWindowManager.CheckEnvironment(
            _ => null,
            () => "/usr/bin/wmctrl");
        Assert.NotNull(noDisplayMsg);
        Assert.Contains("DISPLAY", noDisplayMsg, StringComparison.OrdinalIgnoreCase);

        // X11 present but wmctrl missing.
        var noWmctrlMsg = LinuxWindowManager.CheckEnvironment(
            key => key == "DISPLAY" ? ":0" : null,
            () => null);
        Assert.NotNull(noWmctrlMsg);
        Assert.Contains("wmctrl", noWmctrlMsg, StringComparison.OrdinalIgnoreCase);

        // Ready X11 + wmctrl.
        Assert.Null(LinuxWindowManager.CheckEnvironment(
            key => key == "DISPLAY" ? ":0" : null,
            () => "/usr/bin/wmctrl"));
    }

    [Fact]
    public void MacOsWindowManager_BuildAppleScript_AndClassifyAccessibilityErrors()
    {
        var script = MacOsWindowManager.BuildAppleScript(4321, new WindowBounds(100, 50, 900, 600));
        Assert.Contains("unix id is 4321", script);
        Assert.Contains("{{100, 50}, {900, 600}}", script);

        var accessErr = MacOsWindowManager.ClassifyOsascriptError("System Events got an error: osascript is not allowed assistive access. (-1719)");
        Assert.Contains("Accessibility permission required", accessErr);

        var otherErr = MacOsWindowManager.ClassifyOsascriptError("Some generic failure");
        Assert.Equal("Some generic failure", otherErr);
    }

    [Fact]
    public void WindowsWindowNative_LayoutFlagsAndDescendantExpansion_MatchSpec()
    {
        Assert.Equal(9, WindowsWindowNative.SW_RESTORE);
        Assert.Equal(4u, WindowsWindowNative.GW_OWNER);
        Assert.Equal(0x0054u, WindowsWindowNative.DefaultWindowPosFlags);
        Assert.Equal(16, Marshal.SizeOf<WindowsWindowNative.RECT>());
        Assert.Equal(IntPtr.Size == 8 ? 568 : 556, Marshal.SizeOf<WindowsWindowNative.PROCESSENTRY32W>());

        var expanded = WindowsWindowNative.ExpandDescendantPids(100, [
            (100, 1),
            (101, 100),
            (102, 101),
            (200, 1),
        ]);
        Assert.Equal([100, 101, 102], expanded.OrderBy(x => x).ToArray());

        if (!OperatingSystem.IsWindows())
        {
            Assert.Throws<PlatformNotSupportedException>(() => new WindowsWindowManager());
            Assert.Throws<PlatformNotSupportedException>(() => new MacOsWindowManager());
        }
    }
}
