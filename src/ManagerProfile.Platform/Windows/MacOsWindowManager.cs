using System.Diagnostics;
using System.Globalization;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Windows;

namespace ManagerProfile.Platform.Windows;

public sealed class MacOsWindowManager : IWindowManager
{
    private static readonly TimeSpan ScriptTimeout = TimeSpan.FromSeconds(3);
    private readonly IWindowLayoutCalculator _calculator;

    public MacOsWindowManager(IWindowLayoutCalculator? calculator = null)
    {
        if (!OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException("MacOsWindowManager is only supported on macOS.");
        }

        _calculator = calculator ?? new WindowLayoutCalculator();
    }

    public async Task<WindowArrangeResult> ArrangeWindowsAsync(
        IReadOnlyList<WindowTarget> targets,
        ScreenWorkArea workArea,
        WindowLayoutOptions options,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException("MacOsWindowManager is only supported on macOS.");
        }

        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(workArea);
        ArgumentNullException.ThrowIfNull(options);

        if (targets.Count == 0)
        {
            return new WindowArrangeResult(true, 0, 0, "No running windows to arrange.");
        }

        var boundsList = _calculator.Calculate(targets.Count, workArea, options);
        var arranged = 0;
        string? lastError = null;

        for (var i = 0; i < targets.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var script = BuildAppleScript(targets[i].ProcessId, boundsList[i]);
            var (ok, stderr) = await RunOsascriptAsync(script, cancellationToken).ConfigureAwait(false);
            if (ok)
            {
                arranged++;
            }
            else
            {
                lastError = ClassifyOsascriptError(stderr);
            }
        }

        var msg = arranged == targets.Count
            ? $"Arranged {arranged} window(s)."
            : $"Arranged {arranged}/{targets.Count} window(s). {lastError}".Trim();

        return new WindowArrangeResult(arranged > 0, arranged, targets.Count, msg);
    }

    internal static string BuildAppleScript(int pid, WindowBounds bounds) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"tell application \"System Events\" to tell (first process whose unix id is {pid}) to if (count of windows) > 0 then set {{position of window 1, size of window 1}} to {{{{{bounds.X}, {bounds.Y}}}, {{{bounds.Width}, {bounds.Height}}}}}");

    internal static string ClassifyOsascriptError(string? stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr))
        {
            return "osascript failed to move window.";
        }

        if (stderr.Contains("not allowed assistive access", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("-1719", StringComparison.Ordinal) ||
            stderr.Contains("-25211", StringComparison.Ordinal) ||
            stderr.Contains("accessibility", StringComparison.OrdinalIgnoreCase))
        {
            return "Accessibility permission required: grant access in System Settings > Privacy & Security > Accessibility.";
        }

        return stderr.Trim();
    }

    private static async Task<(bool Success, string Stderr)> RunOsascriptAsync(string script, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(ScriptTimeout);

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "/usr/bin/osascript",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("-e");
            startInfo.ArgumentList.Add(script);

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return (false, "Failed to start /usr/bin/osascript.");
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            _ = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            return (process.ExitCode == 0, stderr);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
