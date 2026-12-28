using System.Runtime.Versioning;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Windows;

namespace ManagerProfile.Platform.Sync;

/// <summary>
/// Linux X11 input hook using <c>libX11</c> (<c>XQueryPointer</c> &amp; <c>XQueryKeymap</c>) polling.
/// Gracefully reports clear Vietnamese errors on Wayland or when <c>DISPLAY</c> is missing.
/// </summary>
public sealed class LinuxX11InputHook : IInputHook
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(12);

    private readonly object _lock = new();
    private readonly SyntheticEventTracker _echoTracker;
    private readonly Func<string, string?> _getEnv;
    private Thread? _pollThread;
    private CancellationTokenSource? _cts;
    private ManualResetEventSlim? _readyEvent;
    private string? _startError;
    private bool _disposed;

    public LinuxX11InputHook(
        SyntheticEventTracker? echoTracker = null,
        Func<string, string?>? getEnv = null)
    {
        _echoTracker = echoTracker ?? new SyntheticEventTracker();
        _getEnv = getEnv ?? Environment.GetEnvironmentVariable;
    }

    public bool IsSupported => OperatingSystem.IsLinux() && LinuxX11Native.CheckEnvironment(_getEnv) is null;
    public bool IsRunning => _pollThread is { IsAlive: true };

    public string? UnsupportedReason =>
        !OperatingSystem.IsLinux()
            ? "LinuxX11InputHook chỉ hỗ trợ trên Linux X11."
            : LinuxX11Native.CheckEnvironment(_getEnv);

    public event EventHandler<SyncInputEvent>? InputReceived;

    public WindowSyncResult Start()
    {
        if (!OperatingSystem.IsLinux())
        {
            return new WindowSyncResult(false, UnsupportedReason);
        }

        var envError = LinuxX11Native.CheckEnvironment(_getEnv);
        if (envError is not null)
        {
            return new WindowSyncResult(false, envError);
        }

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pollThread is { IsAlive: true })
            {
                return new WindowSyncResult(true, "Bộ bắt sự kiện X11 đang chạy.");
            }

            _startError = null;
            _cts = new CancellationTokenSource();
            _readyEvent = new ManualResetEventSlim(false);
            var token = _cts.Token;

            _pollThread = new Thread(() =>
            {
                if (OperatingSystem.IsLinux())
                {
                    RunPollLoop(token);
                }
            })
            {
                IsBackground = true,
                Name = "ManagerProfile.X11InputHook",
            };
            _pollThread.Start();

            if (!_readyEvent.Wait(TimeSpan.FromSeconds(2)))
            {
                StopInternal();
                return new WindowSyncResult(false, "Quá thời gian khởi tạo kết nối X11 cho Đồng bộ cửa sổ.");
            }

            if (_startError is not null)
            {
                var err = _startError;
                StopInternal();
                return new WindowSyncResult(false, err);
            }

            return new WindowSyncResult(true, "Đã bật bộ bắt sự kiện Linux X11.");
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

    [SupportedOSPlatform("linux")]
    private void RunPollLoop(CancellationToken cancellationToken)
    {
        IntPtr display = IntPtr.Zero;
        try
        {
            try
            {
                display = LinuxX11Native.XOpenDisplay(null);
            }
            catch (DllNotFoundException)
            {
                _startError = "Thiếu thư viện libX11.so.6 trên hệ thống Linux (vui lòng cài libx11-6 và libxtst6).";
                _readyEvent?.Set();
                return;
            }
            catch (EntryPointNotFoundException ex)
            {
                _startError = $"Thư viện X11 không tương thích: {ex.Message}";
                _readyEvent?.Set();
                return;
            }

            if (display == IntPtr.Zero)
            {
                _startError = "Không thể kết nối tới X11 Display (XOpenDisplay trả về null). Kiểm tra biến DISPLAY và quyền truy cập Xorg.";
                _readyEvent?.Set();
                return;
            }

            var root = LinuxX11Native.XDefaultRootWindow(display);
            var prevKeymap = new byte[32];
            var currKeymap = new byte[32];
            _ = LinuxX11Native.XQueryKeymap(display, prevKeymap);

            int prevX = int.MinValue;
            int prevY = int.MinValue;
            uint prevMask = 0;

            _readyEvent?.Set();

            while (!cancellationToken.IsCancellationRequested)
            {
                if (LinuxX11Native.XQueryPointer(
                        display,
                        root,
                        out _,
                        out _,
                        out var rootX,
                        out var rootY,
                        out _,
                        out _,
                        out var mask))
                {
                    if (prevX != int.MinValue && (rootX != prevX || rootY != prevY))
                    {
                        var moveSig = LinuxX11Native.BuildSyntheticSignature(SyncInputEventType.MouseMove, 0);
                        if (!_echoTracker.IsSuppressed(moveSig))
                        {
                            InputReceived?.Invoke(this, new SyncInputEvent(SyncInputEventType.MouseMove, rootX, rootY));
                        }
                    }

                    EmitButtonTransition(prevMask, mask, LinuxX11Native.Button1Mask, SyncMouseButton.Left, rootX, rootY);
                    EmitButtonTransition(prevMask, mask, LinuxX11Native.Button2Mask, SyncMouseButton.Middle, rootX, rootY);
                    EmitButtonTransition(prevMask, mask, LinuxX11Native.Button3Mask, SyncMouseButton.Right, rootX, rootY);

                    prevX = rootX;
                    prevY = rootY;
                    prevMask = mask;
                }

                _ = LinuxX11Native.XQueryKeymap(display, currKeymap);
                for (var byteIdx = 0; byteIdx < 32; byteIdx++)
                {
                    var diff = currKeymap[byteIdx] ^ prevKeymap[byteIdx];
                    if (diff == 0)
                    {
                        continue;
                    }

                    for (var bit = 0; bit < 8; bit++)
                    {
                        if ((diff & (1 << bit)) == 0)
                        {
                            continue;
                        }

                        var keycode = (uint)(byteIdx * 8 + bit);
                        var isDown = (currKeymap[byteIdx] & (1 << bit)) != 0;
                        var type = isDown ? SyncInputEventType.KeyDown : SyncInputEventType.KeyUp;
                        var sig = LinuxX11Native.BuildSyntheticSignature(type, keycode);
                        if (!_echoTracker.IsSuppressed(sig))
                        {
                            InputReceived?.Invoke(this, new SyncInputEvent(
                                EventType: type,
                                VirtualKeyCode: keycode,
                                ScanCode: keycode,
                                IsSynthetic: false));
                        }
                    }
                }

                Buffer.BlockCopy(currKeymap, 0, prevKeymap, 0, 32);

                if (cancellationToken.WaitHandle.WaitOne(PollInterval))
                {
                    break;
                }
            }
        }
        finally
        {
            if (display != IntPtr.Zero)
            {
                try { _ = LinuxX11Native.XCloseDisplay(display); } catch { }
            }
        }
    }

    private void EmitButtonTransition(uint prevMask, uint currMask, uint flag, SyncMouseButton button, int x, int y)
    {
        var wasDown = (prevMask & flag) != 0;
        var isDown = (currMask & flag) != 0;
        if (wasDown == isDown)
        {
            return;
        }

        var type = isDown ? SyncInputEventType.MouseDown : SyncInputEventType.MouseUp;
        var xButton = LinuxX11Native.MapButtonToX11(button);
        var sig = LinuxX11Native.BuildSyntheticSignature(type, xButton);
        if (!_echoTracker.IsSuppressed(sig))
        {
            InputReceived?.Invoke(this, new SyncInputEvent(type, x, y, button));
        }
    }

    private void StopInternal()
    {
        var cts = _cts;
        var thread = _pollThread;
        _cts = null;
        _pollThread = null;

        try { cts?.Cancel(); } catch { }
        if (thread is { IsAlive: true })
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }

        cts?.Dispose();
        _readyEvent?.Dispose();
        _readyEvent = null;
        _echoTracker.Clear();
    }
}
