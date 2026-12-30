using System.Diagnostics;
using System.IO;

namespace PressPlay.Common;

/// <summary>Small daily text log in %APPDATA%\PressPlay\Logs. Never throws.</summary>
public static class Log
{
    private static readonly object Gate = new();

    public static string CurrentFile => Path.Combine(AppPaths.Logs, $"PressPlay_{DateTime.Now:yyyy-MM-dd}.log");

    public static void Info(string message) => Write("INFO ", message);
    public static void Warn(string message, Exception? ex = null) => Write("WARN ", ex is null ? message : $"{message}: {ex.GetType().Name}, {ex.Message}");
    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex is null ? message : $"{message}{Environment.NewLine}{ex}");

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {level} {message}";
        Debug.WriteLine(line);
        try
        {
            lock (Gate)
                File.AppendAllText(CurrentFile, line + Environment.NewLine);
        }
        catch
        {
            // Logging must never take the editor down.
        }
    }
}
