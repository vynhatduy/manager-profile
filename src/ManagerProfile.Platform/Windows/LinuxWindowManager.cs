using System.Diagnostics;
using System.Globalization;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Windows;
using ManagerProfile.Platform.Processes;

namespace ManagerProfile.Platform.Windows;

internal sealed record WmctrlWindow(string WindowId, int Desktop, int Pid, string Title);

public sealed class LinuxWindowManager : IWindowManager
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(3);
    private static readonly string[] DefaultWmctrlPaths = ["/usr/bin/wmctrl", "/bin/wmctrl"];

    private readonly IWindowLayoutCalculator _calculator;
    private readonly string? _wmctrlPathOverride;

    public LinuxWindowManager(IWindowLayoutCalculator? calculator = null, string? wmctrlPathOverride = null)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("LinuxWindowManager is only supported on Linux.");
        }

        _calculator = calculator ?? new WindowLayoutCalculator();
        _wmctrlPathOverride = wmctrlPathOverride;
    }

    public async Task<WindowArrangeResult> ArrangeWindowsAsync(
        IReadOnlyList<WindowTarget> targets,
        ScreenWorkArea workArea,
        WindowLayoutOptions options,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("LinuxWindowManager is only supported on Linux.");
        }

        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(workArea);
        ArgumentNullException.ThrowIfNull(options);

        if (targets.Count == 0)
        {
            return new WindowArrangeResult(true, 0, 0, "No running windows to arrange.");
        }

        var envError = CheckEnvironment(Environment.GetEnvironmentVariable, () => TryFindWmctrlPath(_wmctrlPathOverride));
        if (envError is not null)
        {
            return new WindowArrangeResult(false, 0, targets.Count, envError);
        }

        var wmctrlPath = TryFindWmctrlPath(_wmctrlPathOverride)!;
        var (listOk, listOutput, listError) = await RunWmctrlAsync(wmctrlPath, ["-lp"], cancellationToken).ConfigureAwait(false);
        if (!listOk)
        {
            return new WindowArrangeResult(false, 0, targets.Count, $"wmctrl -lp failed: {listError}".Trim());
        }

        var windows = ParseWmctrlOutput(listOutput);
        var boundsList = _calculator.Calculate(targets.Count, workArea, options);
        var parentPgid = PosixProcessNative.GetCurrentProcessGroupId();
        var arranged = 0;

        for (var i = 0; i < targets.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = targets[i];
            var measurement = LinuxProcMemoryReader.MeasureProcessTree(target.ProcessId, target.ProcessGroupId, parentPgid);
            var candidatePids = new HashSet<int>(measurement.Pids) { target.ProcessId };

            var window = FindBestMatchingWindow(windows, candidatePids);
            if (window is null)
            {
                continue;
            }

            var bounds = boundsList[i];
            _ = await RunWmctrlAsync(wmctrlPath, BuildUnmaximizeArguments(window.WindowId), cancellationToken).ConfigureAwait(false);
            var (moveOk, _, _) = await RunWmctrlAsync(wmctrlPath, BuildMoveResizeArguments(window.WindowId, bounds), cancellationToken).ConfigureAwait(false);
            if (moveOk)
            {
                arranged++;
            }
        }

        var msg = arranged == targets.Count
            ? $"Arranged {arranged} window(s)."
            : $"Arranged {arranged}/{targets.Count} window(s) via wmctrl.";

        return new WindowArrangeResult(arranged > 0, arranged, targets.Count, msg);
    }

    internal static string? CheckEnvironment(Func<string, string?> getEnv, Func<string?> findWmctrl)
    {
        var sessionType = getEnv("XDG_SESSION_TYPE");
        var waylandDisplay = getEnv("WAYLAND_DISPLAY");
        var x11Display = getEnv("DISPLAY");

        if (string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(x11Display))
        {
            return "Window tiling via wmctrl is not supported on pure Wayland sessions without X11/XWayland.";
        }

        if (!string.IsNullOrWhiteSpace(waylandDisplay) && string.IsNullOrWhiteSpace(x11Display))
        {
            return "Wayland session detected without X11 DISPLAY; wmctrl requires X11/XWayland.";
        }

        if (string.IsNullOrWhiteSpace(x11Display))
        {
            return "No X11 DISPLAY environment variable is set for window tiling.";
        }

        if (string.IsNullOrWhiteSpace(findWmctrl()))
        {
            return "wmctrl is not installed. Install it (e.g. 'sudo apt install wmctrl') to enable window tiling on Linux X11.";
        }

        return null;
    }

    internal static IReadOnlyList<WmctrlWindow> ParseWmctrlOutput(string? output)
    {
        var result = new List<WmctrlWindow>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return result;
        }

        using var reader = new StringReader(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            // Format: <wid> <desktop> <pid> <client-host> <title...>
            var parts = trimmed.Split((char[]?)null, 5, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4)
            {
                continue;
            }

            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var desktop) ||
                !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid))
            {
                continue;
            }

            var title = parts.Length >= 5 ? parts[4] : string.Empty;
            result.Add(new WmctrlWindow(parts[0], desktop, pid, title));
        }

        return result;
    }

    internal static WmctrlWindow? FindBestMatchingWindow(
        IReadOnlyList<WmctrlWindow> windows,
        IReadOnlySet<int> candidatePids)
    {
        WmctrlWindow? fallback = null;
        foreach (var w in windows)
        {
            if (!candidatePids.Contains(w.Pid))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(w.Title))
            {
                return w;
            }

            fallback ??= w;
        }

        return fallback;
    }

    internal static IReadOnlyList<string> BuildUnmaximizeArguments(string windowId) =>
        ["-i", "-r", windowId, "-b", "remove,maximized_vert,maximized_horz"];

    internal static IReadOnlyList<string> BuildMoveResizeArguments(string windowId, WindowBounds bounds) =>
        ["-i", "-r", windowId, "-e", string.Create(CultureInfo.InvariantCulture, $"0,{bounds.X},{bounds.Y},{bounds.Width},{bounds.Height}")];

    private static string? TryFindWmctrlPath(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return File.Exists(overridePath) ? overridePath : null;
        }

        foreach (var path in DefaultWmctrlPaths)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(dir, "wmctrl");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static async Task<(bool Success, string Stdout, string Stderr)> RunWmctrlAsync(
        string wmctrlPath,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(CommandTimeout);

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = wmctrlPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            foreach (var arg in arguments)
            {
                startInfo.ArgumentList.Add(arg);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return (false, string.Empty, "Failed to start wmctrl.");
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            return (process.ExitCode == 0, stdout, stderr);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, string.Empty, ex.Message);
        }
    }
}
