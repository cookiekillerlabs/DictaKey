using System.Text;

namespace DictaKey.Diagnostics;

/// <summary>
/// Optional debug log of DictaKey's own decisions (trigger detected, state changes,
/// window activation). It never records any other keystrokes or typed text.
/// </summary>
internal static class Log
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly Lock s_lock = new();
    private static string? s_path;

    public static bool Enabled { get; set; }

    public static string FilePath => s_path ?? Path.Combine(AppPaths.DataDirectory, "debug.log");

    public static void Initialize(bool enabled)
    {
        Enabled = enabled;
        s_path = Path.Combine(AppPaths.DataDirectory, "debug.log");
    }

    public static void Info(string message) => Write("INFO ", message);

    public static void Warn(string message) => Write("WARN ", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        if (!Enabled)
        {
            return;
        }

        try
        {
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [T{Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}";
            lock (s_lock)
            {
                string path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes)
                {
                    File.Move(path, path + ".old", overwrite: true);
                }

                File.AppendAllText(path, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never break the tool.
        }
    }
}
