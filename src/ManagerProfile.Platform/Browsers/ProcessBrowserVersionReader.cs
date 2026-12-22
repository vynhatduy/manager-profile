using System.ComponentModel;
using System.Diagnostics;
using System.Xml.Linq;
using ManagerProfile.Core.Browsers;

namespace ManagerProfile.Platform.Browsers;

public sealed class ProcessBrowserVersionReader : IBrowserVersionReader
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);
    private readonly TimeSpan _timeout;

    public ProcessBrowserVersionReader(TimeSpan? timeout = null)
    {
        _timeout = timeout ?? DefaultTimeout;
    }

    public async Task<string?> ReadVersionAsync(string executablePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(executablePath);
                return BrowserVersionParser.Parse(info.ProductVersion)
                    ?? BrowserVersionParser.Parse(info.FileVersion);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException)
            {
                return null;
            }
        }

        if (OperatingSystem.IsMacOS())
        {
            var plistVersion = TryReadMacInfoPlistVersion(executablePath);
            if (!string.IsNullOrWhiteSpace(plistVersion))
            {
                return plistVersion;
            }
        }

        return await TryReadVersionFromCliAsync(executablePath, cancellationToken).ConfigureAwait(false);
    }

    private static string? TryReadMacInfoPlistVersion(string executablePath)
    {
        try
        {
            var macOsDir = Path.GetDirectoryName(executablePath);
            if (string.IsNullOrWhiteSpace(macOsDir))
            {
                return null;
            }

            var plistPath = Path.GetFullPath(Path.Combine(macOsDir, "..", "Info.plist"));
            if (!File.Exists(plistPath))
            {
                return null;
            }

            var doc = XDocument.Load(plistPath);
            var dict = doc.Root?.Element("dict");
            if (dict is null)
            {
                return null;
            }

            var elements = dict.Elements().ToArray();
            string? shortVersion = null;
            string? bundleVersion = null;

            for (var i = 0; i < elements.Length - 1; i++)
            {
                if (elements[i].Name != "key")
                {
                    continue;
                }

                var key = elements[i].Value;
                var value = elements[i + 1].Value;
                if (string.Equals(key, "CFBundleShortVersionString", StringComparison.Ordinal))
                {
                    shortVersion = BrowserVersionParser.Parse(value);
                }
                else if (string.Equals(key, "CFBundleVersion", StringComparison.Ordinal))
                {
                    bundleVersion = BrowserVersionParser.Parse(value);
                }
            }

            return shortVersion ?? bundleVersion;
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> TryReadVersionFromCliAsync(string executablePath, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                Arguments = "--version",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKillProcessTree(process);
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                return null;
            }

            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            return BrowserVersionParser.Parse(stdout) ?? BrowserVersionParser.Parse(stderr);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        {
            return null;
        }
    }

    private static void TryKillProcessTree(Process process)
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
            // Ignore cleanup exceptions on already-exited or inaccessible processes.
        }
    }
}
