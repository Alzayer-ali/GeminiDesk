using System.IO;
using System.Text;

namespace GeminiDesk.Services;

public static class AppLogger
{
    private static readonly object Sync = new();
    private static bool _pruned;

    public static string LogDirectory => AppPaths.LogsDirectory;

    public static string CurrentLogFile =>
        Path.Combine(LogDirectory, $"geminidesk-{DateTime.Now:yyyy-MM-dd}.log");

    public static void Info(string message) => Write("INFO", message, null);

    public static void Warn(string message) => Write("WARN", message, null);

    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(LogDirectory);

                if (!_pruned)
                {
                    _pruned = true;
                    PruneOldLogs();
                }

                var sb = new StringBuilder();
                sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ");
                sb.Append('[').Append(level).Append("] ");
                sb.AppendLine(message);

                if (ex is not null)
                {
                    sb.AppendLine(ex.ToString());
                }

                File.AppendAllText(CurrentLogFile, sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never crash the application.
        }
    }

    private static void PruneOldLogs()
    {
        try
        {
            var cutoff = DateTime.Now.AddDays(-14);
            foreach (var file in Directory.EnumerateFiles(LogDirectory, "geminidesk-*.log"))
            {
                if (File.GetLastWriteTime(file) < cutoff)
                {
                    File.Delete(file);
                }
            }
        }
        catch
        {
            // Ignore cleanup failures.
        }
    }
}
