using System.IO;

namespace TatchiPenRingu.Core;

public static class AppLogger
{
    private static readonly object Sync = new();
    private const long MaxLogBytes = 1024 * 1024; // 1 MB rolling cap

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null)
    {
        var full = ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}";
        Write("ERR ", full);
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(AppPaths.LogsDir);
                var path = AppPaths.LogFile;
                if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
                {
                    var prev = path + ".old";
                    if (File.Exists(prev)) File.Delete(prev);
                    File.Move(path, prev);
                }

                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(path, line);
            }
        }
        catch
        {
            // Logging must never crash the app.
        }
    }
}
