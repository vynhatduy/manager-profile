using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Interfaces;

namespace ManagerProfile.Infrastructure.Phones;

public interface IScrcpyProcessHandle : IDisposable
{
    int? Id { get; }
    bool HasExited { get; }
    event EventHandler? Exited;
    void Terminate();
}

public sealed class ScrcpyLauncher : IScrcpyLauncher
{
    public const string DefaultInstallHint = "sudo apt install -y adb scrcpy";
    public const string DefaultAdbBinary = "adb";
    public const string DefaultScrcpyBinary = "scrcpy";

    private readonly IExternalCommandRunner _commandRunner;
    private readonly Func<string, IReadOnlyList<string>, IScrcpyProcessHandle> _processStarter;
    private readonly ConcurrentDictionary<Guid, ScrcpyRuntimeEntry> _sessions = new();

    public ScrcpyLauncher(
        IExternalCommandRunner commandRunner,
        Func<string, IReadOnlyList<string>, IScrcpyProcessHandle>? processStarter = null)
    {
        ArgumentNullException.ThrowIfNull(commandRunner);
        _commandRunner = commandRunner;
        _processStarter = processStarter ?? StartRealProcess;
    }

    public async Task<ScrcpyAvailabilityResult> CheckAvailabilityAsync(
        string? adbBinary = null,
        string? scrcpyBinary = null,
        CancellationToken cancellationToken = default)
    {
        var adb = string.IsNullOrWhiteSpace(adbBinary) ? DefaultAdbBinary : adbBinary.Trim();
        var scrcpy = string.IsNullOrWhiteSpace(scrcpyBinary) ? DefaultScrcpyBinary : scrcpyBinary.Trim();

        var adbRes = await _commandRunner.RunAsync(adb, ["version"], TimeSpan.FromSeconds(5), cancellationToken)
            .ConfigureAwait(false);
        var scrcpyRes = await _commandRunner.RunAsync(scrcpy, ["--version"], TimeSpan.FromSeconds(5), cancellationToken)
            .ConfigureAwait(false);

        string? version = null;
        if (scrcpyRes.IsSuccess && !string.IsNullOrWhiteSpace(scrcpyRes.StandardOutputText))
        {
            var firstLine = scrcpyRes.StandardOutputText
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault()?.Trim();
            version = firstLine;
        }

        var available = adbRes.IsSuccess && scrcpyRes.IsSuccess;
        return new ScrcpyAvailabilityResult(
            IsAvailable: available,
            AdbPath: adbRes.IsSuccess ? adb : null,
            ScrcpyPath: scrcpyRes.IsSuccess ? scrcpy : null,
            ScrcpyVersion: version,
            InstallHint: DefaultInstallHint);
    }

    public async Task<ScrcpySession> OpenAsync(
        PhoneProfile profile,
        string adbEndpoint,
        ScrcpyLaunchOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var endpoint = NormalizeAdbEndpoint(adbEndpoint);
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            throw new ArgumentException($"ADB endpoint không hợp lệ: '{adbEndpoint}'.", nameof(adbEndpoint));
        }

        if (_sessions.TryGetValue(profile.Id, out var existing))
        {
            if (!existing.Process.HasExited)
            {
                return existing.Session;
            }

            _sessions.TryRemove(profile.Id, out _);
            existing.Process.Dispose();
        }

        var opts = options ?? new ScrcpyLaunchOptions();
        var adb = string.IsNullOrWhiteSpace(opts.AdbBinary) ? DefaultAdbBinary : opts.AdbBinary.Trim();
        var scrcpy = string.IsNullOrWhiteSpace(opts.ScrcpyBinary) ? DefaultScrcpyBinary : opts.ScrcpyBinary.Trim();

        var connectRes = await _commandRunner.RunAsync(
            adb,
            ["connect", endpoint],
            TimeSpan.FromSeconds(10),
            cancellationToken).ConfigureAwait(false);

        if (!connectRes.IsSuccess)
        {
            throw new InvalidOperationException(
                $"Không thể kết nối ADB tới {endpoint}: {connectRes.StandardError}");
        }

        var args = BuildScrcpyArguments(profile, endpoint, opts);
        var handle = _processStarter(scrcpy, args);
        var session = new ScrcpySession(profile.Id, endpoint, handle.Id, DateTimeOffset.UtcNow);
        var entry = new ScrcpyRuntimeEntry(adb, endpoint, handle, session);

        handle.Exited += (_, _) =>
        {
            if (_sessions.TryRemove(profile.Id, out var removed))
            {
                removed.Process.Dispose();
            }
        };

        _sessions[profile.Id] = entry;
        return session;
    }

    public bool IsRunning(Guid phoneId)
    {
        if (!_sessions.TryGetValue(phoneId, out var entry))
        {
            return false;
        }

        if (entry.Process.HasExited)
        {
            _sessions.TryRemove(phoneId, out _);
            entry.Process.Dispose();
            return false;
        }

        return true;
    }

    public async Task CloseAsync(Guid phoneId, CancellationToken cancellationToken = default)
    {
        if (!_sessions.TryRemove(phoneId, out var entry))
        {
            return;
        }

        try
        {
            if (!entry.Process.HasExited)
            {
                entry.Process.Terminate();
            }
        }
        catch
        {
        }
        finally
        {
            entry.Process.Dispose();
        }

        try
        {
            await _commandRunner.RunAsync(
                entry.AdbBinary,
                ["disconnect", entry.Endpoint],
                TimeSpan.FromSeconds(5),
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    public async Task CloseAllAsync(CancellationToken cancellationToken = default)
    {
        var ids = _sessions.Keys.ToArray();
        foreach (var id in ids)
        {
            await CloseAsync(id, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Builds arguments compatible with both scrcpy 1.25 (Ubuntu/Mint apt) and 2.x.
    /// Always uses short flag <c>-b</c> instead of <c>--video-bit-rate</c>.
    /// </summary>
    public static IReadOnlyList<string> BuildScrcpyArguments(
        PhoneProfile profile,
        string endpoint,
        ScrcpyLaunchOptions options)
    {
        var fps = Math.Clamp(options.MaxFps, 15, 120);
        var bitrate = string.IsNullOrWhiteSpace(options.Bitrate) ? "4M" : options.Bitrate.Trim();
        var model = string.IsNullOrWhiteSpace(profile.DeviceSpec.DeviceName)
            ? profile.DeviceSpec.Model
            : profile.DeviceSpec.DeviceName;
        var title = string.IsNullOrWhiteSpace(model)
            ? profile.Name
            : $"{profile.Name} — {model}";

        return
        [
            "-s", endpoint,
            "--max-fps", fps.ToString(CultureInfo.InvariantCulture),
            "-b", bitrate,
            "--window-title", title,
        ];
    }

    public static string NormalizeAdbEndpoint(string? rawEndpoint)
    {
        if (string.IsNullOrWhiteSpace(rawEndpoint))
        {
            return string.Empty;
        }

        var trimmed = rawEndpoint.Trim();
        const string prefix = "adb://";
        if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[prefix.Length..].TrimEnd('/');
        }

        return trimmed;
    }

    private static IScrcpyProcessHandle StartRealProcess(string fileName, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
        };

        foreach (var arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true,
        };

        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException($"Không thể khởi chạy tiến trình '{fileName}'.");
        }

        return new RealScrcpyProcessHandle(process);
    }

    private sealed record ScrcpyRuntimeEntry(
        string AdbBinary,
        string Endpoint,
        IScrcpyProcessHandle Process,
        ScrcpySession Session);

    private sealed class RealScrcpyProcessHandle(Process process) : IScrcpyProcessHandle
    {
        public int? Id
        {
            get
            {
                try { return process.Id; } catch { return null; }
            }
        }

        public bool HasExited
        {
            get
            {
                try { return process.HasExited; } catch { return true; }
            }
        }

        public event EventHandler? Exited
        {
            add => process.Exited += value;
            remove => process.Exited -= value;
        }

        public void Terminate()
        {
            if (!HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }

        public void Dispose() => process.Dispose();
    }
}
