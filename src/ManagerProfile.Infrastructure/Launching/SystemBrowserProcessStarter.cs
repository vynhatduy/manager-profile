using System.Diagnostics;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Launching;

public sealed class SystemBrowserProcessStarter : IBrowserProcessStarter
{
    public IBrowserProcessHandle Start(string executablePath, IReadOnlyList<string> arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(arguments);

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start browser process '{executablePath}'.");

        return new SystemBrowserProcessHandle(process);
    }

    private sealed class SystemBrowserProcessHandle(Process process) : IBrowserProcessHandle
    {
        public int ProcessId => process.Id;
        public bool HasExited => process.HasExited;

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
                }
            }
            catch
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        public ValueTask DisposeAsync() => new(StopAsync());
    }
}
