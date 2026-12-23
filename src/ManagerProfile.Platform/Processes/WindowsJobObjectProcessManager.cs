using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Platform.Processes;

public sealed class WindowsJobObjectProcessManager : IProcessManager
{
    private const int StateRunning = 0;
    private const int StateStoppingByRequest = 1;
    private const int StateHandlingUnexpectedExit = 2;
    private const int StateFinalized = 3;

    private readonly ProcessManagerOptions _options;
    private readonly ConcurrentDictionary<Guid, ManagedEntry> _entries = new();
    private int _disposed;

    public WindowsJobObjectProcessManager(ProcessManagerOptions? options = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WindowsJobObjectProcessManager is only supported on Windows.");
        }

        _options = options ?? new ProcessManagerOptions();
    }

    public event EventHandler<ManagedProcessExitedEventArgs>? ProcessExited;

    public IReadOnlyList<ManagedProcessSnapshot> ActiveProcesses => GetAllSnapshots();

    public IManagedProcessHandle Start(
        Guid profileId,
        string executablePath,
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        ProcessLaunchOptions? launchOptions = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WindowsJobObjectProcessManager is only supported on Windows.");
        }

        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (profileId == Guid.Empty)
        {
            throw new ArgumentException("Profile Id cannot be empty.", nameof(profileId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(arguments);

        if (_entries.ContainsKey(profileId))
        {
            throw new InvalidOperationException($"Profile '{profileId}' already has a running managed process.");
        }

        return StartWindows(profileId, executablePath, arguments, workingDirectory, launchOptions);
    }

    public bool IsRunning(Guid profileId) =>
        _entries.TryGetValue(profileId, out var entry) && !entry.Handle.HasExited;

    public ManagedProcessSnapshot? GetSnapshot(Guid profileId)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        return _entries.TryGetValue(profileId, out var entry) ? BuildSnapshot(entry) : null;
    }

    public IReadOnlyList<ManagedProcessSnapshot> GetAllSnapshots()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        return _entries.Values.Select(BuildSnapshot).ToArray();
    }

    public async Task<bool> StopAsync(
        Guid profileId,
        TimeSpan? gracefulTimeout = null,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        if (!_entries.TryGetValue(profileId, out var entry))
        {
            return false;
        }

        await StopEntryAsync(entry, gracefulTimeout ?? _options.DefaultGracefulTimeout, cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

    public async Task StopAllAsync(TimeSpan? gracefulTimeout = null, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var timeout = gracefulTimeout ?? _options.DefaultGracefulTimeout;
        var snapshot = _entries.Values.ToArray();
        var tasks = new Task[snapshot.Length];
        for (var i = 0; i < snapshot.Length; i++)
        {
            tasks[i] = StopEntryAsync(snapshot[i], timeout, cancellationToken);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public Task<int> TrimWorkingSetAsync(int pid, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows() || pid <= 0 || cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(0);
        }

        return Task.FromResult(TrimWorkingSetWindows(pid));
    }

    [SupportedOSPlatform("windows")]
    private int TrimWorkingSetWindows(int pid)
    {
        const uint ProcessQueryInformation = 0x0400;
        const uint ProcessSetQuota = 0x0100;

        var targetPids = new HashSet<int> { pid };
        var matchingEntry = _entries.Values.FirstOrDefault(e => e.Handle.ProcessId == pid);
        if (matchingEntry is not null && !matchingEntry.JobHandle.IsInvalid && !matchingEntry.JobHandle.IsClosed)
        {
            try
            {
                foreach (var childPid in QueryJobProcessIds(matchingEntry.JobHandle))
                {
                    if (childPid > 0)
                    {
                        targetPids.Add(childPid);
                    }
                }
            }
            catch
            {
                // Still attempt trimming the root pid.
            }
        }

        var trimmed = 0;
        foreach (var targetPid in targetPids)
        {
            var handle = IntPtr.Zero;
            try
            {
                handle = OpenProcess(ProcessQueryInformation | ProcessSetQuota, bInheritHandle: false, targetPid);
                if (handle != IntPtr.Zero && EmptyWorkingSet(handle))
                {
                    trimmed++;
                }
            }
            catch
            {
                // Ignore processes that exited or denied access.
            }
            finally
            {
                if (handle != IntPtr.Zero)
                {
                    try { WindowsJobObjectNative.CloseHandle(handle); } catch { }
                }
            }
        }

        return trimmed;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [SupportedOSPlatform("windows")]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("psapi.dll", SetLastError = true)]
    [SupportedOSPlatform("windows")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAllAsync(_options.DefaultGracefulTimeout, CancellationToken.None).ConfigureAwait(false);
    }

    [SupportedOSPlatform("windows")]
    private IManagedProcessHandle StartWindows(
        Guid profileId,
        string executablePath,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        ProcessLaunchOptions? launchOptions)
    {
        var jobHandle = WindowsJobObjectNative.CreateJobObjectW(IntPtr.Zero, lpName: null);
        if (jobHandle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            jobHandle.Dispose();
            throw new Win32Exception(err, "Failed to create Windows Job Object.");
        }

        Process? process = null;
        try
        {
            var maxMemoryMb = launchOptions is { MaxMemoryMb: > 0 } ? launchOptions.MaxMemoryMb : 0;
            var limitInfo = WindowsJobObjectNative.CreateLimitInfo(killOnClose: true, maxMemoryMb);
            var infoSize = (uint)Marshal.SizeOf<WindowsJobObjectNative.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            if (!WindowsJobObjectNative.SetInformationJobObject(
                    jobHandle,
                    WindowsJobObjectNative.JobObjectInfoClass.ExtendedLimitInformation,
                    ref limitInfo,
                    infoSize))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to configure Windows Job Object limits.");
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = false,
                CreateNoWindow = false,
                RedirectStandardError = true,
            };

            if (!string.IsNullOrWhiteSpace(workingDirectory))
            {
                startInfo.WorkingDirectory = workingDirectory;
            }

            foreach (var arg in arguments)
            {
                startInfo.ArgumentList.Add(arg);
            }

            var stderrBuffer = new StderrTailBuffer();
            process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                process.Dispose();
                process = null;
                throw new InvalidOperationException($"Failed to start process '{executablePath}'.");
            }

            if (!WindowsJobObjectNative.AssignProcessToJobObject(jobHandle, process.Handle))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, $"Failed to assign PID {process.Id} to Windows Job Object.");
            }

            if (launchOptions is not null)
            {
                ProcessPriorityHelper.TryApplyPriority(process, launchOptions.CpuPriority);
            }

            var startedAt = DateTimeOffset.UtcNow;
            var maxMemoryBytes = maxMemoryMb > 0 ? maxMemoryMb * 1024L * 1024L : 0L;
            var entry = new ManagedEntry(this, profileId, process, jobHandle, startedAt, maxMemoryBytes, stderrBuffer);
            if (!_entries.TryAdd(profileId, entry))
            {
                TryTerminateAndDispose(process, jobHandle);
                throw new InvalidOperationException($"Profile '{profileId}' already has a running managed process.");
            }

            entry.StartMonitoring();
            return entry.Handle;
        }
        catch
        {
            TryTerminateAndDispose(process, jobHandle);
            throw;
        }
    }

    [SupportedOSPlatform("windows")]
    private ManagedProcessSnapshot BuildSnapshot(ManagedEntry entry)
    {
        var (memoryBytes, processCount) = MeasureJobMemory(entry);
        return new ManagedProcessSnapshot(
            ProfileId: entry.ProfileId,
            ProcessId: entry.ProcessId,
            ProcessGroupId: null,
            IsAlive: !entry.HasExited,
            MemoryBytes: memoryBytes,
            ProcessCount: processCount,
            StartedAt: entry.StartedAt,
            ExitedAt: entry.ExitedAt,
            ExitCode: entry.ExitCode,
            MaxMemoryBytes: entry.MaxMemoryBytes,
            IsOverMemoryLimit: entry.MaxMemoryBytes > 0 && memoryBytes > entry.MaxMemoryBytes);
    }

    [SupportedOSPlatform("windows")]
    private static (long MemoryBytes, int ProcessCount) MeasureJobMemory(ManagedEntry entry)
    {
        lock (entry.ResourceLock)
        {
            if (entry.Disposed)
            {
                return (0L, 0);
            }

            var pids = QueryJobProcessIds(entry.JobHandle);
            if (pids.Count == 0)
            {
                try
                {
                    if (!entry.Process.HasExited)
                    {
                        entry.Process.Refresh();
                        return (Math.Max(0L, entry.Process.WorkingSet64), 1);
                    }
                }
                catch
                {
                }

                return (0L, 0);
            }

            long total = 0;
            var liveCount = 0;
            foreach (var pid in pids)
            {
                try
                {
                    using var proc = Process.GetProcessById(pid);
                    if (!proc.HasExited)
                    {
                        total += Math.Max(0L, proc.WorkingSet64);
                        liveCount++;
                    }
                }
                catch
                {
                    // Process exited between query and inspection.
                }
            }

            return (total, liveCount);
        }
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<int> QueryJobProcessIds(WindowsJobObjectNative.SafeJobHandle jobHandle)
    {
        if (jobHandle.IsInvalid || jobHandle.IsClosed)
        {
            return [];
        }

        var capacity = 64;
        var headerSize = (int)Marshal.OffsetOf<WindowsJobObjectNative.JOBOBJECT_BASIC_PROCESS_ID_LIST>(
            nameof(WindowsJobObjectNative.JOBOBJECT_BASIC_PROCESS_ID_LIST.ProcessIdList));

        for (var attempt = 0; attempt < 6; attempt++)
        {
            var byteLength = checked(headerSize + capacity * IntPtr.Size);
            var buffer = Marshal.AllocHGlobal(byteLength);
            try
            {
                if (!WindowsJobObjectNative.QueryInformationJobObject(
                        jobHandle,
                        WindowsJobObjectNative.JobObjectInfoClass.BasicProcessIdList,
                        buffer,
                        (uint)byteLength,
                        out _))
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err == WindowsJobObjectNative.ERROR_MORE_DATA)
                    {
                        var assigned = unchecked((int)(uint)Marshal.ReadInt32(buffer, 0));
                        capacity = Math.Clamp(Math.Max(capacity * 2, assigned + 16), 64, 4096);
                        continue;
                    }

                    return [];
                }

                var count = unchecked((int)(uint)Marshal.ReadInt32(buffer, sizeof(uint)));
                var maxFit = Math.Min(count, capacity);
                var pids = new List<int>(maxFit);
                for (var i = 0; i < maxFit; i++)
                {
                    var rawPid = Marshal.ReadIntPtr(buffer, headerSize + i * IntPtr.Size);
                    pids.Add(rawPid.ToInt32());
                }

                return pids;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return [];
    }

    [SupportedOSPlatform("windows")]
    private async Task StopEntryAsync(
        ManagedEntry entry,
        TimeSpan gracefulTimeout,
        CancellationToken cancellationToken)
    {
        if (!entry.TryBeginStopByRequest())
        {
            await entry.CompletionTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            entry.TryCloseMainWindow();
            if (gracefulTimeout > TimeSpan.Zero)
            {
                try
                {
                    await entry.ParentExitedTask.WaitAsync(gracefulTimeout, cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                }
            }

            if (!entry.HasExited || MeasureJobMemory(entry).ProcessCount > 0)
            {
                entry.TryTerminateJob();
                try
                {
                    await entry.ParentExitedTask.WaitAsync(_options.ForceKillWaitTimeout, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                }
            }
        }
        finally
        {
            FinalizeEntry(entry, wasRequestedStop: true);
        }
    }

    private void FinalizeEntry(ManagedEntry entry, bool wasRequestedStop)
    {
        if (!entry.TryMarkFinalized())
        {
            return;
        }

        var exitedAt = entry.ExitedAt ?? DateTimeOffset.UtcNow;
        var exitCode = entry.ExitCode;

        _entries.TryRemove(entry.ProfileId, out _);
        entry.DisposeResources();

        var args = new ManagedProcessExitedEventArgs(
            entry.ProfileId,
            entry.ProcessId,
            exitCode,
            exitedAt,
            wasRequestedStop);

        entry.CompleteAndRaiseExited(args);
        ProcessExited?.Invoke(this, args);
    }

    [SupportedOSPlatform("windows")]
    private static void TryTerminateAndDispose(Process? process, WindowsJobObjectNative.SafeJobHandle jobHandle)
    {
        try
        {
            if (!jobHandle.IsInvalid && !jobHandle.IsClosed)
            {
                WindowsJobObjectNative.TerminateJobObject(jobHandle, 1);
            }
        }
        catch
        {
        }

        try
        {
            if (process is not null && !process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }

        process?.Dispose();
        jobHandle.Dispose();
    }

    private sealed class ManagedEntry
    {
        private readonly WindowsJobObjectProcessManager _owner;
        private readonly TaskCompletionSource _parentExitedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _completionTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly StderrTailBuffer _stderrBuffer;
        private readonly CancellationTokenSource _stderrCts = new();
        private Task _stderrTask = Task.CompletedTask;
        private int _state = StateRunning;
        private int _wasStopRequested;
        private long _exitedAtTicks;
        private int _hasExitCode;
        private int _exitCode;

        public ManagedEntry(
            WindowsJobObjectProcessManager owner,
            Guid profileId,
            Process process,
            WindowsJobObjectNative.SafeJobHandle jobHandle,
            DateTimeOffset startedAt,
            long maxMemoryBytes,
            StderrTailBuffer stderrBuffer)
        {
            _owner = owner;
            ProfileId = profileId;
            Process = process;
            JobHandle = jobHandle;
            ProcessId = process.Id;
            StartedAt = startedAt;
            MaxMemoryBytes = maxMemoryBytes;
            _stderrBuffer = stderrBuffer;
            Handle = new WindowsProcessHandle(this);
        }

        public object ResourceLock { get; } = new();
        public Guid ProfileId { get; }
        public Process Process { get; }
        public WindowsJobObjectNative.SafeJobHandle JobHandle { get; }
        public int ProcessId { get; }
        public long MaxMemoryBytes { get; }
        public DateTimeOffset StartedAt { get; }
        public WindowsProcessHandle Handle { get; }
        public string? StandardErrorTail => _stderrBuffer.GetTail();
        public bool Disposed { get; private set; }
        public bool WasStopRequested => Volatile.Read(ref _wasStopRequested) != 0;
        public DateTimeOffset? ExitedAt =>
            Volatile.Read(ref _exitedAtTicks) is var ticks && ticks > 0
                ? new DateTimeOffset(ticks, TimeSpan.Zero)
                : null;
        public int? ExitCode => Volatile.Read(ref _hasExitCode) != 0 ? Volatile.Read(ref _exitCode) : null;
        public bool HasExited => Volatile.Read(ref _state) == StateFinalized || _parentExitedTcs.Task.IsCompleted;
        public Task ParentExitedTask => _parentExitedTcs.Task;
        public Task CompletionTask => _completionTcs.Task;

        public void StartMonitoring()
        {
            try
            {
                _stderrTask = Task.Run(() => StderrTailBuffer.PumpAsync(Process.StandardError, _stderrBuffer, _stderrCts.Token));
            }
            catch
            {
                _stderrTask = Task.CompletedTask;
            }

            _ = Task.Run(MonitorExitAsync);
        }

        public bool TryBeginStopByRequest()
        {
            if (Interlocked.CompareExchange(ref _state, StateStoppingByRequest, StateRunning) == StateRunning)
            {
                Interlocked.Exchange(ref _wasStopRequested, 1);
                return true;
            }

            return false;
        }

        public bool TryMarkFinalized() => Interlocked.Exchange(ref _state, StateFinalized) != StateFinalized;

        [SupportedOSPlatform("windows")]
        public Task StopViaOwnerAsync(CancellationToken cancellationToken) =>
            _owner.StopEntryAsync(this, _owner._options.DefaultGracefulTimeout, cancellationToken);

        [SupportedOSPlatform("windows")]
        public void TryCloseMainWindow()
        {
            lock (ResourceLock)
            {
                if (Disposed) return;
                try
                {
                    if (!Process.HasExited)
                    {
                        Process.CloseMainWindow();
                    }
                }
                catch
                {
                }
            }
        }

        [SupportedOSPlatform("windows")]
        public void TryTerminateJob()
        {
            lock (ResourceLock)
            {
                if (Disposed) return;
                try
                {
                    if (!JobHandle.IsInvalid && !JobHandle.IsClosed)
                    {
                        WindowsJobObjectNative.TerminateJobObject(JobHandle, 0);
                    }
                }
                catch
                {
                }
            }
        }

        public void DisposeResources()
        {
            try { _stderrCts.Cancel(); } catch { }
            lock (ResourceLock)
            {
                if (Disposed) return;
                Disposed = true;
                try { Process.Dispose(); } catch { }
                try { JobHandle.Dispose(); } catch { }
            }

            _stderrCts.Dispose();
        }

        public void CompleteAndRaiseExited(ManagedProcessExitedEventArgs args)
        {
            _parentExitedTcs.TrySetResult();
            _completionTcs.TrySetResult();
            Handle.RaiseExited(args);
        }

        private async Task MonitorExitAsync()
        {
            // Poll Process.HasExited instead of Process.WaitForExitAsync() so child processes
            // inheriting the redirected stderr pipe handle cannot block exit detection.
            var pollMs = Math.Clamp((int)_owner._options.PollInterval.TotalMilliseconds, 10, 50);
            try
            {
                while (true)
                {
                    bool exited;
                    lock (ResourceLock)
                    {
                        exited = Disposed || Process.HasExited;
                    }

                    if (exited)
                    {
                        break;
                    }

                    await Task.Delay(pollMs).ConfigureAwait(false);
                }
            }
            catch
            {
            }

            CaptureExitMetadata();
            _parentExitedTcs.TrySetResult();

            if (Interlocked.CompareExchange(ref _state, StateHandlingUnexpectedExit, StateRunning) == StateRunning)
            {
                try
                {
                    await _stderrTask.WaitAsync(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
                }
                catch
                {
                }

                _owner.FinalizeEntry(this, wasRequestedStop: false);
            }
        }

        private void CaptureExitMetadata()
        {
            Volatile.Write(ref _exitedAtTicks, DateTimeOffset.UtcNow.UtcTicks);
            lock (ResourceLock)
            {
                if (Disposed) return;
                try
                {
                    if (Process.HasExited)
                    {
                        Volatile.Write(ref _exitCode, Process.ExitCode);
                        Volatile.Write(ref _hasExitCode, 1);
                    }
                }
                catch
                {
                }
            }
        }
    }

    private sealed class WindowsProcessHandle(ManagedEntry entry) : IManagedProcessHandle
    {
        public Guid ProfileId => entry.ProfileId;
        public int ProcessId => entry.ProcessId;
        public int? ProcessGroupId => null;
        public DateTimeOffset StartedAt => entry.StartedAt;
        public DateTimeOffset? ExitedAt => entry.ExitedAt;
        public int? ExitCode => entry.ExitCode;
        public string? StandardErrorTail => entry.StandardErrorTail;
        public bool WasStopRequested => entry.WasStopRequested;
        public bool HasExited => entry.HasExited;

        public event EventHandler<ManagedProcessExitedEventArgs>? Exited;

        public void RaiseExited(ManagedProcessExitedEventArgs args) => Exited?.Invoke(this, args);

        public Task StopAsync(CancellationToken cancellationToken = default) =>
            entry.CompletionTask.IsCompleted
                ? Task.CompletedTask
                : StopCoreAsync(cancellationToken);

        private async Task StopCoreAsync(CancellationToken cancellationToken)
        {
            if (OperatingSystem.IsWindows())
            {
                await entry.StopViaOwnerAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));
    }
}
