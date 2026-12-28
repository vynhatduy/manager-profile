using System.Runtime.Versioning;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Platform.Sync;

/// <summary>
/// macOS CoreGraphics <c>CGEventTap</c> input hook. Requires Accessibility permission (<c>AXIsProcessTrusted</c>).
/// </summary>
public sealed class MacOsInputHook : IInputHook
{
    public const string Note = MacOsInputNative.AccessibilityPermissionMessage;

    private readonly object _lock = new();
    private Thread? _runLoopThread;
    private ManualResetEventSlim? _readyEvent;
    private IntPtr _runLoop;
    private IntPtr _eventTap;
    private IntPtr _runLoopSource;
    private MacOsInputNative.CGEventTapCallBack? _callback;
    private string? _startError;
    private bool _disposed;

    public bool IsSupported
    {
        get
        {
            if (!OperatingSystem.IsMacOS())
            {
                return false;
            }

            try
            {
                return MacOsInputNative.AXIsProcessTrusted();
            }
            catch
            {
                return false;
            }
        }
    }

    public bool IsRunning => _runLoopThread is { IsAlive: true };

    public string? UnsupportedReason
    {
        get
        {
            if (!OperatingSystem.IsMacOS())
            {
                return Note;
            }

            try
            {
                return MacOsInputNative.AXIsProcessTrusted() ? null : Note;
            }
            catch
            {
                return Note;
            }
        }
    }

    public event EventHandler<SyncInputEvent>? InputReceived;

    public WindowSyncResult Start()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return new WindowSyncResult(false, Note);
        }

        if (!IsSupported)
        {
            return new WindowSyncResult(false, Note);
        }

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_runLoopThread is { IsAlive: true })
            {
                return new WindowSyncResult(true, "Bộ bắt sự kiện macOS CGEventTap đang chạy.");
            }

            _startError = null;
            _readyEvent = new ManualResetEventSlim(false);
            _runLoopThread = new Thread(() =>
            {
                if (OperatingSystem.IsMacOS())
                {
                    RunEventTapLoop();
                }
            })
            {
                IsBackground = true,
                Name = "ManagerProfile.MacOsEventTap",
            };
            _runLoopThread.Start();

            if (!_readyEvent.Wait(TimeSpan.FromSeconds(2)))
            {
                StopInternal();
                return new WindowSyncResult(false, "Quá thời gian khởi tạo macOS CGEventTap.");
            }

            if (_startError is not null)
            {
                var err = _startError;
                StopInternal();
                return new WindowSyncResult(false, err);
            }

            return new WindowSyncResult(true, "Đã bật bộ bắt sự kiện macOS CGEventTap.");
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

    [SupportedOSPlatform("macos")]
    private void RunEventTapLoop()
    {
        try
        {
            _callback = EventTapCallback;
            _eventTap = MacOsInputNative.CGEventTapCreate(
                MacOsInputNative.kCGSessionEventTap,
                MacOsInputNative.kCGHeadInsertEventTap,
                MacOsInputNative.kCGEventTapOptionListenOnly,
                MacOsInputNative.BuildEventMask(),
                _callback,
                IntPtr.Zero);

            if (_eventTap == IntPtr.Zero)
            {
                _startError = Note;
                _readyEvent?.Set();
                return;
            }

            _runLoopSource = MacOsInputNative.CFMachPortCreateRunLoopSource(IntPtr.Zero, _eventTap, 0);
            if (_runLoopSource == IntPtr.Zero)
            {
                _startError = "Không thể tạo CFRunLoopSource cho CGEventTap.";
                CleanupNative();
                _readyEvent?.Set();
                return;
            }

            var mode = MacOsInputNative.GetRunLoopCommonModes();
            _runLoop = MacOsInputNative.CFRunLoopGetCurrent();
            MacOsInputNative.CFRunLoopAddSource(_runLoop, _runLoopSource, mode);
            MacOsInputNative.CGEventTapEnable(_eventTap, true);

            _readyEvent?.Set();
            MacOsInputNative.CFRunLoopRun();

            MacOsInputNative.CFRunLoopRemoveSource(_runLoop, _runLoopSource, mode);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _startError = $"Không thể nạp CoreGraphics/ApplicationServices trên macOS: {ex.Message}";
            _readyEvent?.Set();
        }
        finally
        {
            CleanupNative();
            _runLoop = IntPtr.Zero;
        }
    }

    [SupportedOSPlatform("macos")]
    private IntPtr EventTapCallback(IntPtr proxy, uint type, IntPtr eventRef, IntPtr userInfo)
    {
        if (type == MacOsInputNative.kCGEventTapDisabledByTimeout)
        {
            if (_eventTap != IntPtr.Zero)
            {
                MacOsInputNative.CGEventTapEnable(_eventTap, true);
            }

            return eventRef;
        }

        var tag = MacOsInputNative.CGEventGetIntegerValueField(eventRef, MacOsInputNative.kCGEventSourceUserData);
        if (MacOsInputNative.IsSyntheticEvent(tag))
        {
            return eventRef;
        }

        var location = MacOsInputNative.CGEventGetLocation(eventRef);
        var x = (int)Math.Round(location.X);
        var y = (int)Math.Round(location.Y);

        SyncInputEvent? translated = type switch
        {
            MacOsInputNative.kCGEventMouseMoved or
            MacOsInputNative.kCGEventLeftMouseDragged or
            MacOsInputNative.kCGEventRightMouseDragged or
            MacOsInputNative.kCGEventOtherMouseDragged
                => new(SyncInputEventType.MouseMove, x, y),
            MacOsInputNative.kCGEventLeftMouseDown => new(SyncInputEventType.MouseDown, x, y, SyncMouseButton.Left),
            MacOsInputNative.kCGEventLeftMouseUp => new(SyncInputEventType.MouseUp, x, y, SyncMouseButton.Left),
            MacOsInputNative.kCGEventRightMouseDown => new(SyncInputEventType.MouseDown, x, y, SyncMouseButton.Right),
            MacOsInputNative.kCGEventRightMouseUp => new(SyncInputEventType.MouseUp, x, y, SyncMouseButton.Right),
            MacOsInputNative.kCGEventOtherMouseDown => new(SyncInputEventType.MouseDown, x, y, SyncMouseButton.Middle),
            MacOsInputNative.kCGEventOtherMouseUp => new(SyncInputEventType.MouseUp, x, y, SyncMouseButton.Middle),
            MacOsInputNative.kCGEventScrollWheel => new(
                SyncInputEventType.MouseWheel,
                x,
                y,
                WheelDelta: (int)MacOsInputNative.CGEventGetIntegerValueField(eventRef, MacOsInputNative.kCGScrollWheelEventDeltaAxis1) * 120),
            MacOsInputNative.kCGEventKeyDown => new(
                SyncInputEventType.KeyDown,
                VirtualKeyCode: unchecked((uint)MacOsInputNative.CGEventGetIntegerValueField(eventRef, MacOsInputNative.kCGKeyboardEventKeycode))),
            MacOsInputNative.kCGEventKeyUp => new(
                SyncInputEventType.KeyUp,
                VirtualKeyCode: unchecked((uint)MacOsInputNative.CGEventGetIntegerValueField(eventRef, MacOsInputNative.kCGKeyboardEventKeycode))),
            _ => null,
        };

        if (translated is not null)
        {
            InputReceived?.Invoke(this, translated);
        }

        return eventRef;
    }

    [SupportedOSPlatform("macos")]
    private void CleanupNative()
    {
        if (_runLoopSource != IntPtr.Zero)
        {
            try { MacOsInputNative.CFRelease(_runLoopSource); } catch { }
            _runLoopSource = IntPtr.Zero;
        }

        if (_eventTap != IntPtr.Zero)
        {
            try { MacOsInputNative.CFRelease(_eventTap); } catch { }
            _eventTap = IntPtr.Zero;
        }
    }

    private void StopInternal()
    {
        var thread = _runLoopThread;
        var runLoop = _runLoop;
        _runLoopThread = null;

        if (OperatingSystem.IsMacOS() && runLoop != IntPtr.Zero)
        {
            try { MacOsInputNative.CFRunLoopStop(runLoop); } catch { }
        }

        if (thread is { IsAlive: true })
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }

        _readyEvent?.Dispose();
        _readyEvent = null;
    }
}

public sealed class MacOsInputDispatcher : IInputDispatcher
{
    public bool IsSupported
    {
        get
        {
            if (!OperatingSystem.IsMacOS())
            {
                return false;
            }

            try
            {
                return MacOsInputNative.AXIsProcessTrusted();
            }
            catch
            {
                return false;
            }
        }
    }

    public string? UnsupportedReason => IsSupported ? null : MacOsInputHook.Note;

    public bool IsTargetFocused(WindowTarget target) => IsSupported && target.ProcessId > 0;

    public bool TryGetClientArea(WindowTarget target, out WindowBounds bounds)
    {
        bounds = new WindowBounds(0, 0, 0, 0);
        return false;
    }

    public Task DispatchAsync(
        WindowTarget target,
        SyncInputEvent inputEvent,
        int? slaveClientX,
        int? slaveClientY,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsMacOS() || !IsSupported || cancellationToken.IsCancellationRequested)
        {
            return Task.CompletedTask;
        }

        DispatchMacOs(target, inputEvent, slaveClientX, slaveClientY);
        return Task.CompletedTask;
    }

    [SupportedOSPlatform("macos")]
    private static void DispatchMacOs(WindowTarget target, SyncInputEvent ev, int? x, int? y)
    {
        var point = new MacOsInputNative.CGPoint { X = x ?? 0, Y = y ?? 0 };
        IntPtr cgEvent = IntPtr.Zero;

        try
        {
            switch (ev.EventType)
            {
                case SyncInputEventType.MouseMove when x.HasValue && y.HasValue:
                    cgEvent = MacOsInputNative.CGEventCreateMouseEvent(IntPtr.Zero, MacOsInputNative.kCGEventMouseMoved, point, MacOsInputNative.kCGMouseButtonLeft);
                    break;
                case SyncInputEventType.MouseDown when x.HasValue && y.HasValue:
                {
                    var btn = MacOsInputNative.MapMouseButton(ev.Button);
                    var eventType = ev.Button switch
                    {
                        SyncMouseButton.Right => MacOsInputNative.kCGEventRightMouseDown,
                        SyncMouseButton.Middle => MacOsInputNative.kCGEventOtherMouseDown,
                        _ => MacOsInputNative.kCGEventLeftMouseDown,
                    };
                    cgEvent = MacOsInputNative.CGEventCreateMouseEvent(IntPtr.Zero, eventType, point, btn);
                    break;
                }
                case SyncInputEventType.MouseUp when x.HasValue && y.HasValue:
                {
                    var btn = MacOsInputNative.MapMouseButton(ev.Button);
                    var eventType = ev.Button switch
                    {
                        SyncMouseButton.Right => MacOsInputNative.kCGEventRightMouseUp,
                        SyncMouseButton.Middle => MacOsInputNative.kCGEventOtherMouseUp,
                        _ => MacOsInputNative.kCGEventLeftMouseUp,
                    };
                    cgEvent = MacOsInputNative.CGEventCreateMouseEvent(IntPtr.Zero, eventType, point, btn);
                    break;
                }
                case SyncInputEventType.MouseWheel when ev.WheelDelta != 0:
                {
                    var lines = Math.Clamp(ev.WheelDelta / 120, -10, 10);
                    if (lines == 0) lines = ev.WheelDelta > 0 ? 1 : -1;
                    cgEvent = MacOsInputNative.CGEventCreateScrollWheelEvent(IntPtr.Zero, MacOsInputNative.kCGScrollEventUnitLine, 1, lines);
                    break;
                }
                case SyncInputEventType.KeyDown:
                    cgEvent = MacOsInputNative.CGEventCreateKeyboardEvent(IntPtr.Zero, unchecked((ushort)ev.VirtualKeyCode), true);
                    break;
                case SyncInputEventType.KeyUp:
                    cgEvent = MacOsInputNative.CGEventCreateKeyboardEvent(IntPtr.Zero, unchecked((ushort)ev.VirtualKeyCode), false);
                    break;
            }

            if (cgEvent != IntPtr.Zero)
            {
                MacOsInputNative.CGEventSetIntegerValueField(cgEvent, MacOsInputNative.kCGEventSourceUserData, MacOsInputNative.SyncExtraInfoTag);
                MacOsInputNative.CGEventPostToPid(target.ProcessId, cgEvent);
            }
        }
        finally
        {
            if (cgEvent != IntPtr.Zero)
            {
                try { MacOsInputNative.CFRelease(cgEvent); } catch { }
            }
        }
    }
}
