using System.Diagnostics;
using System.Globalization;

namespace ManagerProfile.Platform.Processes;

internal static class MacOsProcessMemoryReader
{
    private static readonly TimeSpan PsTimeout = TimeSpan.FromSeconds(2);

    public static ProcessTreeMeasurement MeasureProcessTree(int rootPid, int? targetPgid, int parentPgid)
    {
        var output = RunPs();
        if (string.IsNullOrWhiteSpace(output))
        {
            return new ProcessTreeMeasurement(0L, 0, []);
        }

        return ParsePsOutput(output, rootPid, targetPgid, parentPgid);
    }

    internal static ProcessTreeMeasurement ParsePsOutput(string psOutput, int rootPid, int? targetPgid, int parentPgid)
    {
        var entries = new List<(int Pid, int ParentPid, int ProcessGroupId, char State, long RssBytes)>();
        var childrenByParent = new Dictionary<int, List<int>>();
        var entryByPid = new Dictionary<int, (int Pid, int ParentPid, int ProcessGroupId, char State, long RssBytes)>();

        using var reader = new StringReader(psOutput);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5)
            {
                continue;
            }

            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ppid) ||
                !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pgid) ||
                !long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rssKb))
            {
                continue;
            }

            var state = parts[3].Length > 0 ? parts[3][0] : '?';
            var item = (pid, ppid, pgid, state, Math.Max(0L, rssKb) * 1024L);
            entries.Add(item);
            entryByPid[pid] = item;

            if (!childrenByParent.TryGetValue(ppid, out var children))
            {
                children = [];
                childrenByParent[ppid] = children;
            }

            children.Add(pid);
        }

        var matched = new HashSet<int>();
        if (targetPgid is int group && PosixProcessNative.ShouldSignalProcessGroup(group, parentPgid))
        {
            foreach (var item in entries)
            {
                if (item.ProcessGroupId == group && item.State != 'Z')
                {
                    matched.Add(item.Pid);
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
                if (entryByPid.TryGetValue(current, out var currentItem) && currentItem.State != 'Z')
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
        var pids = new List<int>(matched.Count);
        foreach (var pid in matched)
        {
            if (entryByPid.TryGetValue(pid, out var item))
            {
                totalBytes += item.RssBytes;
                pids.Add(pid);
            }
        }

        return new ProcessTreeMeasurement(totalBytes, pids.Count, pids);
    }

    private static string? RunPs()
    {
        try
        {
            using var cts = new CancellationTokenSource(PsTimeout);
            var startInfo = new ProcessStartInfo
            {
                FileName = "/bin/ps",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("-axo");
            startInfo.ArgumentList.Add("pid=,ppid=,pgid=,stat=,rss=");

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            var outputTask = process.StandardOutput.ReadToEndAsync(cts.Token);
            var errorTask = process.StandardError.ReadToEndAsync(cts.Token);
            process.WaitForExitAsync(cts.Token).GetAwaiter().GetResult();
            _ = errorTask.GetAwaiter().GetResult();
            return outputTask.GetAwaiter().GetResult();
        }
        catch
        {
            return null;
        }
    }
}
