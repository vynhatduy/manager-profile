using System.Text;

namespace ManagerProfile.Desktop.Services;

/// <summary>
/// Best-effort append-only crash logger writing to LocalApplicationData/ManagerProfile/crash.log.
/// Never throws so logging cannot mask or worsen the original fault.
/// </summary>
public static class CrashLogger
{
    private static readonly object FileLock = new();

    public static string GetLogFilePath()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = AppContext.BaseDirectory;
        }

        return Path.Combine(baseDir, "ManagerProfile", "crash.log");
    }

    public static void Log(Exception? exception, string source, string? logFilePath = null)
    {
        try
        {
            var path = string.IsNullOrWhiteSpace(logFilePath) ? GetLogFilePath() : logFilePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var sb = new StringBuilder();
            sb.Append('[').Append(DateTimeOffset.UtcNow.ToString("O")).Append("] [").Append(source).AppendLine("]");
            if (exception is not null)
            {
                sb.AppendLine(exception.ToString());
            }
            else
            {
                sb.AppendLine("(null exception object)");
            }

            sb.AppendLine(new string('-', 60));

            lock (FileLock)
            {
                File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Never throw from global crash logger.
        }
    }
}
