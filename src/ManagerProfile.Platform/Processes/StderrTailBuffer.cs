using System.Text;

namespace ManagerProfile.Platform.Processes;

internal sealed class StderrTailBuffer
{
    private readonly int _maxChars;
    private readonly object _lock = new();
    private readonly StringBuilder _buffer = new();

    public StderrTailBuffer(int maxChars = 4096)
    {
        _maxChars = Math.Max(256, maxChars);
    }

    public void Append(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        lock (_lock)
        {
            _buffer.Append(text);
            TrimLocked();
        }
    }

    public string? GetTail()
    {
        lock (_lock)
        {
            if (_buffer.Length == 0)
            {
                return null;
            }

            var text = _buffer.ToString().Trim();
            return text.Length == 0 ? null : text;
        }
    }

    public static async Task PumpAsync(StreamReader reader, StderrTailBuffer target, CancellationToken cancellationToken)
    {
        var charBuffer = new char[1024];
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var read = await reader.ReadAsync(charBuffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                target.Append(new string(charBuffer, 0, read));
            }
        }
        catch
        {
            // Pipe closed or process disposed.
        }
    }

    private void TrimLocked()
    {
        if (_buffer.Length > _maxChars)
        {
            _buffer.Remove(0, _buffer.Length - _maxChars);
        }
    }
}
