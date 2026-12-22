using System.Diagnostics;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Platform.Processes;

internal static class ProcessPriorityHelper
{
    public static void TryApplyPriority(Process process, ProcessCpuPriority priority)
    {
        if (priority == ProcessCpuPriority.Normal)
        {
            return;
        }

        try
        {
            process.PriorityClass = priority switch
            {
                ProcessCpuPriority.BelowNormal => ProcessPriorityClass.BelowNormal,
                ProcessCpuPriority.Idle => ProcessPriorityClass.Idle,
                _ => ProcessPriorityClass.Normal,
            };
        }
        catch
        {
            // Ignore when OS denies priority changes or the process exits quickly.
        }
    }
}
