using System.Globalization;

namespace ManagerProfile.Platform.Processes;

internal readonly record struct ProcStatEntry(int Pid, int ParentPid, int ProcessGroupId, char State);

internal readonly record struct ProcessTreeMeasurement(long MemoryBytes, int ProcessCount, IReadOnlyList<int> Pids);

internal static class LinuxProcMemoryReader
{
    public static ProcessTreeMeasurement MeasureProcessTree(
        int rootPid,
        int? targetPgid,
        int parentPgid,
        string procRoot = "/proc")
    {
        if (!Directory.Exists(procRoot))
        {
            return new ProcessTreeMeasurement(0L, 0, []);
        }

        var entries = new List<ProcStatEntry>();
        var childrenByParent = new Dictionary<int, List<int>>();
        var entryByPid = new Dictionary<int, ProcStatEntry>();

        IEnumerable<string> directories;
        try
        {
            directories = Directory.EnumerateDirectories(procRoot);
        }
        catch
        {
            return new ProcessTreeMeasurement(0L, 0, []);
        }

        foreach (var dir in directories)
        {
            var name = Path.GetFileName(dir);
            if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            {
                continue;
            }

            var statPath = Path.Combine(dir, "stat");
            string statText;
            try
            {
                statText = File.ReadAllText(statPath);
            }
            catch
            {
                continue;
            }

            if (!TryParseProcStat(statText, pid, out var entry))
            {
                continue;
            }

            entries.Add(entry);
            entryByPid[pid] = entry;
            if (!childrenByParent.TryGetValue(entry.ParentPid, out var children))
            {
                children = [];
                childrenByParent[entry.ParentPid] = children;
            }

            children.Add(pid);
        }

        var matched = new HashSet<int>();
        if (targetPgid is int pgid && PosixProcessNative.ShouldSignalProcessGroup(pgid, parentPgid))
        {
            foreach (var entry in entries)
            {
                if (entry.ProcessGroupId == pgid && entry.State != 'Z')
                {
                    matched.Add(entry.Pid);
                }
            }
        }

        if (rootPid > 0)
        {
            var queue = new Queue<int>();
            var visited = new HashSet<int>();
            queue.Enqueue(rootPid);
            visited.Add(rootPid);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (entryByPid.TryGetValue(current, out var currentEntry) && currentEntry.State != 'Z')
                {
                    matched.Add(current);
                }

                if (childrenByParent.TryGetValue(current, out var children))
                {
                    foreach (var child in children)
                    {
                        if (visited.Add(child))
                        {
                            queue.Enqueue(child);
                        }
                    }
                }
            }
        }

        if (matched.Count == 0)
        {
            return new ProcessTreeMeasurement(0L, 0, []);
        }

        long totalBytes = 0;
        var livePids = new List<int>(matched.Count);
        var pageSize = Environment.SystemPageSize;

        foreach (var pid in matched)
        {
            var dir = Path.Combine(procRoot, pid.ToString(CultureInfo.InvariantCulture));
            if (!Directory.Exists(dir))
            {
                continue;
            }

            var rss = ReadProcessRssBytes(dir, pageSize);
            totalBytes += rss;
            livePids.Add(pid);
        }

        return new ProcessTreeMeasurement(totalBytes, livePids.Count, livePids);
    }

    internal static bool IsProcessLiveNonZombie(int pid, string procRoot = "/proc")
    {
        if (pid <= 0)
        {
            return false;
        }

        var statPath = Path.Combine(procRoot, pid.ToString(CultureInfo.InvariantCulture), "stat");
        try
        {
            var statText = File.ReadAllText(statPath);
            return TryParseProcStat(statText, pid, out var entry) && entry.State != 'Z';
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryParseProcStat(string statText, int expectedPid, out ProcStatEntry entry)
    {
        entry = default;
        if (string.IsNullOrWhiteSpace(statText))
        {
            return false;
        }

        var closeParen = statText.LastIndexOf(')');
        if (closeParen < 0 || closeParen + 2 >= statText.Length)
        {
            return false;
        }

        var openParen = statText.IndexOf('(');
        if (openParen < 0 || openParen >= closeParen)
        {
            return false;
        }

        var pidSlice = statText.AsSpan(0, openParen).Trim();
        if (!int.TryParse(pidSlice, NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
        {
            pid = expectedPid;
        }

        var fields = statText[(closeParen + 1)..]
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 3 || fields[0].Length == 0)
        {
            return false;
        }

        var state = fields[0][0];
        if (!int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ppid))
        {
            return false;
        }

        if (!int.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pgrp))
        {
            return false;
        }

        entry = new ProcStatEntry(pid, ppid, pgrp, state);
        return true;
    }

    internal static bool TryParseSmapsRollupPssBytes(string smapsRollupText, out long bytes) =>
        TryParseProcKilobytesField(smapsRollupText, "Pss:", out bytes);

    internal static bool TryParseRssAnonBytes(string statusText, out long bytes) =>
        TryParseProcKilobytesField(statusText, "RssAnon:", out bytes);

    internal static bool TryParseVmRssBytes(string statusText, out long bytes) =>
        TryParseProcKilobytesField(statusText, "VmRSS:", out bytes);

    private static bool TryParseProcKilobytesField(string text, string fieldPrefix, out long bytes)
    {
        bytes = 0;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (!line.StartsWith(fieldPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var parts = line[fieldPrefix.Length..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 1 &&
                long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb) &&
                kb >= 0)
            {
                bytes = kb * 1024L;
                return true;
            }

            return false;
        }

        return false;
    }

    internal static bool TryParseStatmRssBytes(string statmText, long pageSize, out long bytes)
    {
        bytes = 0;
        if (string.IsNullOrWhiteSpace(statmText) || pageSize <= 0)
        {
            return false;
        }

        var parts = statmText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 &&
            long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pages) &&
            pages >= 0)
        {
            bytes = pages * pageSize;
            return true;
        }

        return false;
    }

    private static long ReadProcessRssBytes(string procPidDir, long pageSize)
    {
        // 1. Prefer PSS from smaps_rollup (avoids 3-4x double-counting of shared Chromium pages).
        try
        {
            var smapsRollupPath = Path.Combine(procPidDir, "smaps_rollup");
            if (File.Exists(smapsRollupPath))
            {
                var smapsText = File.ReadAllText(smapsRollupPath);
                if (TryParseSmapsRollupPssBytes(smapsText, out var pssBytes))
                {
                    return pssBytes;
                }
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
        {
        }

        // 2. Fallback to RssAnon (private anonymous memory) then VmRSS from /proc/<pid>/status.
        try
        {
            var statusPath = Path.Combine(procPidDir, "status");
            if (File.Exists(statusPath))
            {
                var statusText = File.ReadAllText(statusPath);
                if (TryParseRssAnonBytes(statusText, out var anonBytes))
                {
                    return anonBytes;
                }

                if (TryParseVmRssBytes(statusText, out var rssBytes))
                {
                    return rssBytes;
                }
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
        {
        }

        // 3. Final fallback to resident pages in /proc/<pid>/statm.
        try
        {
            var statmPath = Path.Combine(procPidDir, "statm");
            if (File.Exists(statmPath))
            {
                var statmText = File.ReadAllText(statmPath);
                if (TryParseStatmRssBytes(statmText, pageSize, out var bytes))
                {
                    return bytes;
                }
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
        {
        }

        return 0L;
    }
}
