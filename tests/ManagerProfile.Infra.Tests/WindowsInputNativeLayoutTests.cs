using System.Runtime.InteropServices;
using ManagerProfile.Platform.Sync;

namespace ManagerProfile.Infra.Tests;

public sealed class WindowsInputNativeLayoutTests
{
    [Fact]
    public void HookConstantsAndStructLayouts_MatchWin32Sdk()
    {
        var is64 = IntPtr.Size == 8;

        Assert.Equal(13, WindowsInputNative.WH_KEYBOARD_LL);
        Assert.Equal(14, WindowsInputNative.WH_MOUSE_LL);
        Assert.Equal(0x00000001u, WindowsInputNative.LLMHF_INJECTED);
        Assert.Equal(0x00000010u, WindowsInputNative.LLKHF_INJECTED);

        Assert.Equal(8, Marshal.SizeOf<WindowsInputNative.POINT>());
        Assert.Equal(is64 ? 32 : 24, Marshal.SizeOf<WindowsInputNative.MSLLHOOKSTRUCT>());
        Assert.Equal(is64 ? 24 : 20, Marshal.SizeOf<WindowsInputNative.KBDLLHOOKSTRUCT>());

        Assert.Equal(is64 ? 24 : 20, (int)Marshal.OffsetOf<WindowsInputNative.MSLLHOOKSTRUCT>(
            nameof(WindowsInputNative.MSLLHOOKSTRUCT.dwExtraInfo)));
        Assert.Equal(16, (int)Marshal.OffsetOf<WindowsInputNative.KBDLLHOOKSTRUCT>(
            nameof(WindowsInputNative.KBDLLHOOKSTRUCT.dwExtraInfo)));
    }

    [Fact]
    public void PackingAndEchoDetectionHelpers_BehaveAccurately()
    {
        Assert.Equal((IntPtr)((250 << 16) | 120), WindowsInputNative.MakeLParam(120, 250));
        Assert.Equal((IntPtr)((120 << 16)), WindowsInputNative.MakeWheelWParam(120));

        var downLParam = WindowsInputNative.MakeKeyLParam(0x1E, isExtended: false, isKeyUp: false).ToInt64();
        Assert.Equal(0x001E0001L, downLParam);

        var upExtLParam = unchecked((uint)WindowsInputNative.MakeKeyLParam(0x48, isExtended: true, isKeyUp: true).ToInt32());
        Assert.True((upExtLParam & (1u << 24)) != 0);
        Assert.True((upExtLParam & (1u << 30)) != 0);
        Assert.True((upExtLParam & (1u << 31)) != 0);

        Assert.True(WindowsInputNative.IsInjectedMouse(WindowsInputNative.LLMHF_INJECTED, UIntPtr.Zero));
        Assert.True(WindowsInputNative.IsInjectedMouse(0, (UIntPtr)WindowsInputNative.SyncExtraInfoTag));
        Assert.False(WindowsInputNative.IsInjectedMouse(0, UIntPtr.Zero));

        Assert.True(WindowsInputNative.IsInjectedKeyboard(WindowsInputNative.LLKHF_INJECTED, UIntPtr.Zero));
        Assert.True(WindowsInputNative.IsInjectedKeyboard(0, (UIntPtr)WindowsInputNative.SyncExtraInfoTag));
        Assert.False(WindowsInputNative.IsInjectedKeyboard(0, UIntPtr.Zero));
    }

    [Fact]
    public void NonWindowsAdapters_ReturnClearUnsupportedReasons_AndWin32ThrowsOnLinux()
    {
        var macHook = new MacOsInputHook();
        Assert.False(macHook.IsSupported);
        Assert.Contains("Accessibility", macHook.UnsupportedReason);
        Assert.False(macHook.Start().Success);

        var linuxHook = new LinuxInputHook();
        Assert.False(linuxHook.IsSupported);
        Assert.Contains("Wayland", LinuxInputHook.BuildReason(k => k == "XDG_SESSION_TYPE" ? "wayland" : null));
        Assert.Contains("X11", LinuxInputHook.BuildReason(_ => null));

        if (!OperatingSystem.IsWindows())
        {
            Assert.Throws<PlatformNotSupportedException>(() => new WindowsInputHook());
            Assert.Throws<PlatformNotSupportedException>(() => new WindowsInputDispatcher());
        }
    }
}
