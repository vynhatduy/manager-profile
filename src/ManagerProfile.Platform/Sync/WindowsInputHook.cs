using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Platform.Sync;

public sealed class WindowsInputHook : IInputHook
{
    private readonly object _lock = new();
    private Thread? _hookThread;
    private ManualResetEventSlim? _readyEvent;
    private uint _threadId;
    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;
    private WindowsInputNative.LowLevelHookProc? _mouseProc;
    private WindowsInputNative.LowLevelHookProc? _keyboardProc;
    private string? _startError;
    private bool _disposed;

    public WindowsInputHook()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WindowsInputHook is only supported on Windows.");
        }
    }

    public bool IsSupported => OperatingSystem.IsWindows();
    public bool IsRunning => _hookThread is { IsAlive: true };
    public string? UnsupportedReason => OperatingSystem.IsWindows() ? null : "WindowsInputHook requires Windows.";

    public event EventHandler<SyncInputEvent>? InputReceived;

    public WindowSyncResult Start()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new WindowSyncResult(false, UnsupportedReason);
        }

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_hookThread is { IsAlive: true })
            {
                return new WindowSyncResult(true, "Input hook already running.");
            }

            _startError = null;
            _readyEvent = new ManualResetEventSlim(false);
            _hookThread = new Thread(() =>
            {
                if (OperatingSystem.IsWindows())
                {
                    RunMessageLoop();
                }
            })
            {
                IsBackground = true,
                Name = "ManagerProfile.Win32InputHook",
            };
            _hookThread.Start();

            if (!_readyEvent.Wait(TimeSpan.FromSeconds(2)))
            {
                StopInternal();
                return new WindowSyncResult(false, "Timed out starting Win32 low-level input hook thread.");
            }

            if (_startError is not null)
            {
                StopInternal();
                return new WindowSyncResult(false, _startError);
            }

            return new WindowSyncResult(true, "Win32 input hook active.");
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            StopInternal();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopInternal();
        }
    }

    [SupportedOSPlatform("windows")]
    private void RunMessageLoop()
    {
        _threadId = WindowsInputNative.GetCurrentThreadId();
        _mouseProc = MouseHookCallback;
        _keyboardProc = KeyboardHookCallback;

        var moduleHandle = WindowsInputNative.GetModuleHandleW(null);
        _mouseHook = WindowsInputNative.SetWindowsHookExW(WindowsInputNative.WH_MOUSE_LL, _mouseProc, moduleHandle, 0);
        _keyboardHook = WindowsInputNative.SetWindowsHookExW(WindowsInputNative.WH_KEYBOARD_LL, _keyboardProc, moduleHandle, 0);

        if (_mouseHook == IntPtr.Zero || _keyboardHook == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            _startError = $"Failed to install Win32 low-level hooks (error {err}).";
            CleanupHooks();
            _readyEvent?.Set();
            return;
        }

        _readyEvent?.Set();

        while (WindowsInputNative.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            WindowsInputNative.TranslateMessage(ref msg);
            WindowsInputNative.DispatchMessageW(ref msg);
        }

        CleanupHooks();
    }

    [SupportedOSPlatform("windows")]
    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var hookStruct = Marshal.PtrToStructure<WindowsInputNative.MSLLHOOKSTRUCT>(lParam);
            if (!WindowsInputNative.IsInjectedMouse(hookStruct.flags, hookStruct.dwExtraInfo))
            {
                var msg = unchecked((uint)wParam.ToInt64());
                var ev = TranslateMouseMessage(msg, hookStruct);
                if (ev is not null)
                {
                    InputReceived?.Invoke(this, ev);
                }
            }
        }

        return WindowsInputNative.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    [SupportedOSPlatform("windows")]
    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var hookStruct = Marshal.PtrToStructure<WindowsInputNative.KBDLLHOOKSTRUCT>(lParam);
            if (!WindowsInputNative.IsInjectedKeyboard(hookStruct.flags, hookStruct.dwExtraInfo))
            {
                var msg = unchecked((uint)wParam.ToInt64());
                SyncInputEventType? type = msg is WindowsInputNative.WM_KEYDOWN or WindowsInputNative.WM_SYSKEYDOWN
                    ? SyncInputEventType.KeyDown
                    : msg is WindowsInputNative.WM_KEYUP or WindowsInputNative.WM_SYSKEYUP
                        ? SyncInputEventType.KeyUp
                        : null;

                if (type.HasValue)
                {
                    var isExtended = (hookStruct.flags & WindowsInputNative.LLKHF_EXTENDED) != 0;
                    InputReceived?.Invoke(this, new SyncInputEvent(
                        EventType: type.Value,
                        VirtualKeyCode: hookStruct.vkCode,
                        ScanCode: hookStruct.scanCode,
                        IsExtendedKey: isExtended,
                        IsSynthetic: false));
                }
            }
        }

        return WindowsInputNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private static SyncInputEvent? TranslateMouseMessage(uint msg, WindowsInputNative.MSLLHOOKSTRUCT data) => msg switch
    {
        WindowsInputNative.WM_MOUSEMOVE => new(SyncInputEventType.MouseMove, data.pt.X, data.pt.Y),
        WindowsInputNative.WM_LBUTTONDOWN => new(SyncInputEventType.MouseDown, data.pt.X, data.pt.Y, SyncMouseButton.Left),
        WindowsInputNative.WM_LBUTTONUP => new(SyncInputEventType.MouseUp, data.pt.X, data.pt.Y, SyncMouseButton.Left),
        WindowsInputNative.WM_RBUTTONDOWN => new(SyncInputEventType.MouseDown, data.pt.X, data.pt.Y, SyncMouseButton.Right),
        WindowsInputNative.WM_RBUTTONUP => new(SyncInputEventType.MouseUp, data.pt.X, data.pt.Y, SyncMouseButton.Right),
        WindowsInputNative.WM_MBUTTONDOWN => new(SyncInputEventType.MouseDown, data.pt.X, data.pt.Y, SyncMouseButton.Middle),
        WindowsInputNative.WM_MBUTTONUP => new(SyncInputEventType.MouseUp, data.pt.X, data.pt.Y, SyncMouseButton.Middle),
        WindowsInputNative.WM_MOUSEWHEEL => new(SyncInputEventType.MouseWheel, data.pt.X, data.pt.Y, WheelDelta: unchecked((short)((data.mouseData >> 16) & 0xFFFF))),
        _ => null,
    };

    [SupportedOSPlatform("windows")]
    private void CleanupHooks()
    {
        if (_mouseHook != IntPtr.Zero)
        {
            WindowsInputNative.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }

        if (_keyboardHook != IntPtr.Zero)
        {
            WindowsInputNative.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }
    }

    private void StopInternal()
    {
        var thread = _hookThread;
        var threadId = _threadId;
        _hookThread = null;
        _threadId = 0;

        if (OperatingSystem.IsWindows() && threadId != 0)
        {
            WindowsInputNative.PostThreadMessageW(threadId, WindowsInputNative.WM_QUIT, UIntPtr.Zero, IntPtr.Zero);
        }

        if (thread is { IsAlive: true })
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }

        _readyEvent?.Dispose();
        _readyEvent = null;
    }
}
