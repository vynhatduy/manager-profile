namespace ManagerProfile.Core.Windows;

/// <summary>
/// Thread-safe short-window echo-suppression tracker for platforms (such as X11 polling)
/// whose input query APIs do not carry an OS-level userData tag.
/// </summary>
public sealed class SyntheticEventTracker
{
    private readonly object _lock = new();
    private readonly TimeSpan _window;
    private readonly Func<long> _utcNowMs;
    private readonly Dictionary<string, long> _entries = new(StringComparer.Ordinal);

    public SyntheticEventTracker(TimeSpan? window = null, Func<long>? utcNowMs = null)
    {
        _window = window ?? TimeSpan.FromMilliseconds(250);
        _utcNowMs = utcNowMs ?? (() => Environment.TickCount64);
    }

    public void Record(string signature)
    {
        if (string.IsNullOrEmpty(signature))
        {
            return;
        }

        var now = _utcNowMs();
        var expiresAt = now + (long)_window.TotalMilliseconds;
        lock (_lock)
        {
            PruneExpired(now);
            _entries[signature] = expiresAt;
        }
    }

    public bool IsSuppressed(string signature)
    {
        if (string.IsNullOrEmpty(signature))
        {
            return false;
        }

        var now = _utcNowMs();
        lock (_lock)
        {
            PruneExpired(now);
            return _entries.TryGetValue(signature, out var expiresAt) && expiresAt >= now;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }

    private void PruneExpired(long now)
    {
        if (_entries.Count == 0)
        {
            return;
        }

        List<string>? toRemove = null;
        foreach (var (key, expires) in _entries)
        {
            if (expires < now)
            {
                toRemove ??= [];
                toRemove.Add(key);
            }
        }

        if (toRemove is not null)
        {
            foreach (var key in toRemove)
            {
                _entries.Remove(key);
            }
        }
    }
}
