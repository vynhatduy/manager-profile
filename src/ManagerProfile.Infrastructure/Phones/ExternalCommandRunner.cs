using System.Diagnostics;
using System.Text;

namespace ManagerProfile.Infrastructure.Phones;

public sealed record ExternalCommandResult(
    int ExitCode,
    byte[] StandardOutputBytes,
    string StandardError)
{
    public bool IsSuccess => ExitCode == 0;

    public string StandardOutputText => Encoding.UTF8.GetString(StandardOutputBytes).Trim();
}

public interface IExternalCommandRunner
{
    Task<ExternalCommandResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    async Task<ExternalCommandResult> RunStreamingAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<string>? onOutputLine = null,
        Action<string>? onErrorLine = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(fileName, arguments, timeout, cancellationToken).ConfigureAwait(false);
        if (onOutputLine is not null && result.StandardOutputBytes.Length > 0)
        {
            foreach (var line in SplitLinesAndCarriageReturns(Encoding.UTF8.GetString(result.StandardOutputBytes)))
            {
                onOutputLine(line);
            }
        }

        if (onErrorLine is not null && !string.IsNullOrEmpty(result.StandardError))
        {
            foreach (var line in SplitLinesAndCarriageReturns(result.StandardError))
            {
                onErrorLine(line);
            }
        }

        return result;
    }

    private static IEnumerable<string> SplitLinesAndCarriageReturns(string text)
    {
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            yield return line;
        }
    }
}

public sealed class ProcessCommandRunner : IExternalCommandRunner
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
    private const int MaxCapturedTextChars = 2 * 1024 * 1024;

    public async Task<ExternalCommandResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("Executable file name cannot be empty.", nameof(fileName));
        }

        ArgumentNullException.ThrowIfNull(arguments);

        var startInfo = BuildStartInfo(fileName, arguments);
        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new ExternalCommandResult(-1, [], $"Không thể khởi chạy lệnh '{fileName}'.");
            }
        }
        catch (Exception ex)
        {
            return new ExternalCommandResult(-1, [], $"Lỗi chạy lệnh '{fileName}': {ex.Message}");
        }

        using var effectiveCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        effectiveCts.CancelAfter(timeout ?? DefaultTimeout);

        using var stdoutMs = new MemoryStream();
        var stdoutTask = process.StandardOutput.BaseStream.CopyToAsync(stdoutMs, effectiveCts.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(effectiveCts.Token);

        try
        {
            await process.WaitForExitAsync(effectiveCts.Token).ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            return new ExternalCommandResult(
                process.ExitCode,
                stdoutMs.ToArray(),
                (await stderrTask.ConfigureAwait(false)).Trim());
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return new ExternalCommandResult(-1, stdoutMs.ToArray(), $"Lệnh '{fileName}' đã quá thời gian chờ ({(timeout ?? DefaultTimeout).TotalSeconds:0}s).");
        }
    }

    public async Task<ExternalCommandResult> RunStreamingAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<string>? onOutputLine = null,
        Action<string>? onErrorLine = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("Executable file name cannot be empty.", nameof(fileName));
        }

        ArgumentNullException.ThrowIfNull(arguments);

        var startInfo = BuildStartInfo(fileName, arguments);
        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new ExternalCommandResult(-1, [], $"Không thể khởi chạy lệnh '{fileName}'.");
            }
        }
        catch (Exception ex)
        {
            return new ExternalCommandResult(-1, [], $"Lỗi chạy lệnh '{fileName}': {ex.Message}");
        }

        using var effectiveCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        effectiveCts.CancelAfter(timeout ?? DefaultTimeout);

        var stdoutBuilder = new StringBuilder();
        var stderrBuilder = new StringBuilder();

        var stdoutTask = PumpStreamLinesAsync(process.StandardOutput, stdoutBuilder, onOutputLine, effectiveCts.Token);
        var stderrTask = PumpStreamLinesAsync(process.StandardError, stderrBuilder, onErrorLine, effectiveCts.Token);

        try
        {
            await process.WaitForExitAsync(effectiveCts.Token).ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            return new ExternalCommandResult(
                process.ExitCode,
                Encoding.UTF8.GetBytes(stdoutBuilder.ToString()),
                stderrBuilder.ToString().Trim());
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return new ExternalCommandResult(
                -1,
                Encoding.UTF8.GetBytes(stdoutBuilder.ToString()),
                $"Lệnh '{fileName}' đã quá thời gian chờ ({(timeout ?? DefaultTimeout).TotalSeconds:0}s).");
        }
    }

    private static ProcessStartInfo BuildStartInfo(string fileName, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        return startInfo;
    }

    private static async Task PumpStreamLinesAsync(
        StreamReader reader,
        StringBuilder captured,
        Action<string>? onLine,
        CancellationToken cancellationToken)
    {
        var chunk = new char[1024];
        var lineBuffer = new StringBuilder();

        while (true)
        {
            var read = await reader.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            for (var i = 0; i < read; i++)
            {
                var ch = chunk[i];
                if (ch is '\r' or '\n')
                {
                    if (lineBuffer.Length > 0)
                    {
                        var line = lineBuffer.ToString();
                        lineBuffer.Clear();
                        AppendCaptured(captured, line);
                        onLine?.Invoke(line);
                    }
                }
                else
                {
                    lineBuffer.Append(ch);
                }
            }
        }

        if (lineBuffer.Length > 0)
        {
            var finalLine = lineBuffer.ToString();
            AppendCaptured(captured, finalLine);
            onLine?.Invoke(finalLine);
        }
    }

    private static void AppendCaptured(StringBuilder captured, string line)
    {
        if (captured.Length >= MaxCapturedTextChars)
        {
            return;
        }

        if (captured.Length > 0)
        {
            captured.Append('\n');
        }

        var remaining = MaxCapturedTextChars - captured.Length;
        if (remaining <= 0)
        {
            return;
        }

        captured.Append(line.Length <= remaining ? line : line[..remaining]);
    }

    private static void TryKillProcess(Process process)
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
}
