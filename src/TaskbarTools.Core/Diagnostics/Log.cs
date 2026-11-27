using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace TaskbarTools.Core.Diagnostics;

/// <summary>
/// Minimaler, thread-sicherer Datei-Logger. Eine Datei pro Tag, alte Dateien (> 14 Tage) werden beim Start gelöscht.
/// </summary>
public static class Log
{
    private static readonly Lock s_lock = new();
    private static readonly TimeSpan s_retention = TimeSpan.FromDays(14);

    static Log() => CleanupOldFiles();

    public static string CurrentFile => Path.Combine(AppPaths.LogDirectory, $"{DateTime.Now:yyyy-MM-dd}.log");

    public static void Info(string message, [CallerFilePath] string file = "") => Write("INFO", message, null, file);

    public static void Warn(string message, Exception? ex = null, [CallerFilePath] string file = "") => Write("WARN", message, ex, file);

    public static void Error(string message, Exception? ex = null, [CallerFilePath] string file = "") => Write("ERROR", message, ex, file);

    private static void Write(string level, string message, Exception? ex, string file)
    {
        var source = Path.GetFileNameWithoutExtension(file);
        var line = new StringBuilder()
            .Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ')
            .Append(level.PadRight(5)).Append(' ')
            .Append('[').Append(source).Append("] ")
            .Append(message);
        if (ex is not null) line.AppendLine().Append(ex);

        var text = line.ToString();
        Debug.WriteLine(text);
        try
        {
            lock (s_lock) File.AppendAllText(CurrentFile, text + Environment.NewLine);
        }
        catch
        {
            // Logging darf die App nie zum Absturz bringen.
        }
    }

    private static void CleanupOldFiles()
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(AppPaths.LogDirectory, "*.log"))
            {
                if (DateTime.Now - File.GetLastWriteTime(path) > s_retention) File.Delete(path);
            }
        }
        catch
        {
            // ignorieren
        }
    }
}
