using System.Collections.Concurrent;
using System.Diagnostics;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Platform.Processes;

public sealed class PosixProcessGroupManager : IProcessManager
{
    private const int StateRunning = 0;
    private const int StateStoppingByRequest = 1;
    private const int StateHandlingUnexpectedExit = 2;
    private const int StateFinalized = 3;

    private readonly ProcessManagerOptions _options;
    private readonly int _parentPgid;
    private readonly string? _setsidPath;
    private readonly ConcurrentDictionary<Guid, ManagedEntry> _entries = new();
    private int _disposed;

    public PosixProcessGroupManager(ProcessManagerOptions? options = null)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException("PosixProcessGroupManager is only supported on Linux and macOS.");
        }

        _options = options ?? new ProcessManagerOptions();
        _parentPgid = PosixProcessNative.GetCurrentProcessGroupId();
        _setsidPath = PosixProcessNative.TryFindSetsidPath(_options.SetsidPathOverride);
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

        var startInfo = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        var usedSetsid = _setsidPath is not null;
        if (usedSetsid)
        {
            startInfo.FileName = _setsidPath!;
            startInfo.ArgumentList.Add("--");
            startInfo.ArgumentList.Add(executablePath);
        }
        else
        {
            startInfo.FileName = executablePath;
        }

        foreach (var arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        var stderrBuffer = new StderrTailBuffer();
        var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException($"Failed to start process '{executablePath}'.");
        }

        int? isolatedPgid = null;
        try
        {
            var pid = process.Id;
            if (!usedSetsid)
            {
                PosixProcessNative.TrySetProcessGroupId(pid, pid);
            }

            var pgid = PosixProcessNative.GetProcessGroupId(pid);
            if (PosixProcessNative.ShouldSignalProcessGroup(pgid, _parentPgid))
            {
                isolatedPgid = pgid;
            }
            else if (usedSetsid && PosixProcessNative.ShouldSignalProcessGroup(pid, _parentPgid))
            {
                // setsid establishes SID == PGID == PID; fall back to pid if process exited before getpgid ran.
                isolatedPgid = pid;
            }

            if (launchOptions is not null)
            {
                ProcessPriorityHelper.TryApplyPriority(process, launchOptions.CpuPriority);
            }

            var startedAt = DateTimeOffset.UtcNow;
            var maxMemoryBytes = launchOptions is { MaxMemoryMb: > 0 } ? launchOptions.MaxMemoryMb * 1024L * 1024L : 0L;
            var entry = new ManagedEntry(this, profileId, process, isolatedPgid, startedAt, maxMemoryBytes, stderrBuffer);
            if (!_entries.TryAdd(profileId, entry))
            {
                TryForceKillRaw(process, isolatedPgid);
                throw new InvalidOperationException($"Profile '{profileId}' already has a running managed process.");
            }

            entry.StartMonitoring();
            return entry.Handle;
        }
        catch
        {
            TryForceKillRaw(process, isolatedPgid);
            throw;
        }
    }

    public bool IsRunning(Guid profileId) =>
        _entries.TryGetValue(profileId, out var entry) && !entry.HasExited;

    public ManagedProcessSnapshot? GetSnapshot(Guid profileId) =>
        _entries.TryGetValue(profileId, out var entry) ? BuildSnapshot(entry) : null;

    public IReadOnlyList<ManagedProcessSnapshot> GetAllSnapshots() =>
        _entries.Values.Select(BuildSnapshot).ToArray();

    public async Task<bool> StopAsync(
        Guid profileId,
        TimeSpan? gracefulTimeout = null,
        CancellationToken cancellationToken = default)
    {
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
        var timeout = gracefulTimeout ?? _options.DefaultGracefulTimeout;
        var snapshot = _entries.Values.ToArray();
        await Task.WhenAll(snapshot.Select(entry => StopEntryAsync(entry, timeout, cancellationToken)))
            .ConfigureAwait(false);
    }

    public Task<int> TrimWorkingSetAsync(int pid, CancellationToken cancellationToken = default) =>
        // Linux/macOS rely on CDP Memory.forciblyPurgeJavaScriptMemory instead of EmptyWorkingSet.
        Task.FromResult(0);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAllAsync(_options.DefaultGracefulTimeout, CancellationToken.None).ConfigureAwait(false);
    }

    private ManagedProcessSnapshot BuildSnapshot(ManagedEntry entry)
    {
        var measurement = MeasureTree(entry.ProcessId, entry.ProcessGroupId);
        return new ManagedProcessSnapshot(
            ProfileId: entry.ProfileId,
            ProcessId: entry.ProcessId,
            ProcessGroupId: entry.ProcessGroupId,
            IsAlive: !entry.HasExited || measurement.ProcessCount > 0,
            MemoryBytes: measurement.MemoryBytes,
            ProcessCount: measurement.ProcessCount,
            StartedAt: entry.StartedAt,
            ExitedAt: entry.ExitedAt,
            ExitCode: entry.ExitCode,
            MaxMemoryBytes: entry.MaxMemoryBytes,
            IsOverMemoryLimit: entry.MaxMemoryBytes > 0 && measurement.MemoryBytes > entry.MaxMemoryBytes);
    }

    private ProcessTreeMeasurement MeasureTree(int rootPid, int? targetPgid)
    {
        if (OperatingSystem.IsLinux())
        {
            return LinuxProcMemoryReader.MeasureProcessTree(rootPid, targetPgid, _parentPgid);
        }

        if (OperatingSystem.IsMacOS())
        {
            return MacOsProcessMemoryReader.MeasureProcessTree(rootPid, targetPgid, _parentPgid);
        }

        return new ProcessTreeMeasurement(0L, 0, []);
    }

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
            await TerminateGroupAsync(entry, gracefulTimeout, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            FinalizeEntry(entry, wasRequestedStop: true);
        }
    }

    private async Task TerminateGroupAsync(
        ManagedEntry entry,
        TimeSpan gracefulTimeout,
        CancellationToken cancellationToken)
    {
        var beforeSignal = MeasureTree(entry.ProcessId, entry.ProcessGroupId);
        if (entry.ParentExitedTask.IsCompleted && beforeSignal.ProcessCount == 0)
        {
            return;
        }

        SignalTree(entry, beforeSignal.Pids, PosixProcessNative.SigTerm);

        if (gracefulTimeout > TimeSpan.Zero)
        {
            var exitedGracefully = await WaitForTreeExitAsync(entry, gracefulTimeout, cancellationToken)
                .ConfigureAwait(false);
            if (exitedGracefully)
            {
                return;
            }
        }

        var remaining = MeasureTree(entry.ProcessId, entry.ProcessGroupId);
        SignalTree(entry, remaining.Pids, PosixProcessNative.SigKill);

        await WaitForTreeExitAsync(entry, _options.ForceKillWaitTimeout, CancellationToken.None)
            .ConfigureAwait(false);
    }

    private void SignalTree(ManagedEntry entry, IReadOnlyList<int> discoveredPids, int signal)
    {
        var signaledGroup = false;
        if (entry.ProcessGroupId is int pgid &&
            PosixProcessNative.ShouldSignalProcessGroup(pgid, _parentPgid))
        {
            signaledGroup = PosixProcessNative.TrySignalProcessGroup(pgid, _parentPgid, signal);
        }

        if (!signaledGroup || discoveredPids.Count > 0)
        {
            var selfPid = Environment.ProcessId;
            foreach (var pid in discoveredPids)
            {
                if (pid > 1 && pid != _parentPgid && pid != selfPid)
                {
                    PosixProcessNative.TrySignalProcess(pid, signal);
                }
            }

            if (!signaledGroup && entry.ProcessId != selfPid)
            {
                PosixProcessNative.TrySignalProcess(entry.ProcessId, signal);
            }
        }
    }

    private async Task<bool> WaitForTreeExitAsync(
        ManagedEntry entry,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + (long)Math.Max(0, timeout.TotalMilliseconds);
        while (true)
        {
            var measurement = MeasureTree(entry.ProcessId, entry.ProcessGroupId);
            if (entry.ParentExitedTask.IsCompleted && measurement.ProcessCount == 0)
            {
                return true;
            }

            var remainingMs = deadline - Environment.TickCount64;
            if (remainingMs <= 0)
            {
                return false;
            }

            var delayMs = (int)Math.Min(remainingMs, Math.Max(10, (long)_options.PollInterval.TotalMilliseconds));
            await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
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
        entry.DisposeProcess();

        var args = new ManagedProcessExitedEventArgs(
            entry.ProfileId,
            entry.ProcessId,
            exitCode,
            exitedAt,
            wasRequestedStop);

        entry.CompleteAndRaiseExited(args);
        ProcessExited?.Invoke(this, args);
    }

    private void TryForceKillRaw(Process process, int? isolatedPgid)
    {
        if (isolatedPgid is int pgid && PosixProcessNative.ShouldSignalProcessGroup(pgid, _parentPgid))
        {
            PosixProcessNative.TrySignalProcessGroup(pgid, _parentPgid, PosixProcessNative.SigKill);
        }
        else
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }
        }

        try { process.Dispose(); } catch { }
    }

    private sealed class ManagedEntry
    {
        private readonly PosixProcessGroupManager _owner;
        private readonly TaskCompletionSource _parentExitedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _completionTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _processLock = new();
        private readonly StderrTailBuffer _stderrBuffer;
        private readonly CancellationTokenSource _stderrCts = new();
        private Task _stderrTask = Task.CompletedTask;
        private int _state = StateRunning;
        private int _wasStopRequested;
        private bool _disposed;
        private long _exitedAtTicks;
        private int _hasExitCode;
        private int _exitCode;

        public ManagedEntry(
            PosixProcessGroupManager owner,
            Guid profileId,
            Process process,
            int? processGroupId,
            DateTimeOffset startedAt,
            long maxMemoryBytes,
            StderrTailBuffer stderrBuffer)
        {
            _owner = owner;
            ProfileId = profileId;
            Process = process;
            ProcessId = process.Id;
            ProcessGroupId = processGroupId;
            StartedAt = startedAt;
            MaxMemoryBytes = maxMemoryBytes;
            _stderrBuffer = stderrBuffer;
            Handle = new PosixProcessHandle(this);
        }

        public Guid ProfileId { get; }
        public Process Process { get; }
        public int ProcessId { get; }
        public int? ProcessGroupId { get; }
        public long MaxMemoryBytes { get; }
        public DateTimeOffset StartedAt { get; }
        public PosixProcessHandle Handle { get; }
        public string? StandardErrorTail => _stderrBuffer.GetTail();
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

        public Task StopViaOwnerAsync(CancellationToken cancellationToken) =>
            _owner.StopEntryAsync(this, _owner._options.DefaultGracefulTimeout, cancellationToken);

        public void DisposeProcess()
        {
            try { _stderrCts.Cancel(); } catch { }
            lock (_processLock)
            {
                if (_disposed) return;
                _disposed = true;
                try { Process.Dispose(); } catch { }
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
            // Poll Process.HasExited instead of Process.WaitForExitAsync() so orphan grandchildren
            // inheriting the redirected stderr pipe fd cannot block exit detection.
            var pollMs = Math.Clamp((int)_owner._options.PollInterval.TotalMilliseconds, 10, 50);
            try
            {
                while (true)
                {
                    bool exited;
                    lock (_processLock)
                    {
                        exited = _disposed || Process.HasExited;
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
                    if (_owner._options.KillRemainingGroupOnUnexpectedExit)
                    {
                        await _owner.TerminateGroupAsync(
                            this,
                            _owner._options.UnexpectedExitGroupGraceTimeout,
                            CancellationToken.None).ConfigureAwait(false);
                    }

                    try
                    {
                        await _stderrTask.WaitAsync(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }
                finally
                {
                    _owner.FinalizeEntry(this, wasRequestedStop: false);
                }
            }
        }

        private void CaptureExitMetadata()
        {
            Volatile.Write(ref _exitedAtTicks, DateTimeOffset.UtcNow.UtcTicks);
            lock (_processLock)
            {
                if (_disposed) return;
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

    private sealed class PosixProcessHandle(ManagedEntry entry) : IManagedProcessHandle
    {
        public Guid ProfileId => entry.ProfileId;
        public int ProcessId => entry.ProcessId;
        public int? ProcessGroupId => entry.ProcessGroupId;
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
                : entry.StopViaOwnerAsync(cancellationToken);

        public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));
    }
}
