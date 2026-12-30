using System.IO;

namespace PressPlay.Common;

/// <summary>Every folder the application reads from or writes to, in one place.</summary>
public static class AppPaths
{
    /// <summary>
    /// One folder for everything instead of the user's profile. A folder called "PressPlay Data" next to the
    /// program makes it portable, for classrooms and shared computers; the variable is for tests.
    /// </summary>
    private static readonly string? Portable = FindPortable();

    private static string? FindPortable()
    {
        if (Environment.GetEnvironmentVariable("PRESSPLAY_DATA") is { Length: > 0 } chosen)
            return chosen;
        var folder = Path.Combine(AppContext.BaseDirectory, "PressPlay Data");
        return Directory.Exists(folder) ? folder : null;
    }

    /// <summary>Settings, logs and autosaves. Small files that are worth keeping.</summary>
    public static string Roaming => Ensure(Portable ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PressPlay"));

    /// <summary>Everything that can be rebuilt from the original media.</summary>
    public static string Cache => Ensure(Path.Combine(Portable ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PressPlay"), "Cache"));

    public static string Logs => Ensure(Path.Combine(Roaming, "Logs"));
    public static string Autosave => Ensure(Path.Combine(Roaming, "Autosave"));
    public static string SettingsFile => Path.Combine(Roaming, "settings.json");
    public static string RecentProjectsFile => Path.Combine(Roaming, "RecentProjects.json");

    public static string AudioCache => Ensure(Path.Combine(Cache, "Audio"));
    public static string ThumbnailCache => Ensure(Path.Combine(Cache, "Thumbnails"));
    public static string ProxyCache => Ensure(Path.Combine(Cache, "Proxies"));

    /// <summary>Designs kept from the title editor.</summary>
    public static string Titles => Ensure(Path.Combine(Roaming, "Titles"));

    /// <summary>
    /// Camera and voice recordings are original material, so they never go to a temporary folder.
    /// They live next to the project once it has been saved, and in Documents before that.
    /// </summary>
    public static string RecordingsFor(string? projectFile) => RecordingsFor(projectFile, create: true);

    /// <summary>Where they would go, without making the folder until there is something to put in it.</summary>
    public static string RecordingsFor(string? projectFile, bool create)
    {
        if (!string.IsNullOrEmpty(projectFile))
        {
            var folder = Path.GetDirectoryName(projectFile);
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                try
                {
                    var own = Path.Combine(folder, Path.GetFileNameWithoutExtension(projectFile) + " - Recordings");
                    return create ? Ensure(own) : own;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warn($"Cannot write next to the project, using Documents instead: {ex.Message}");
                }
            }
        }

        var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PressPlay", "Recordings");
        return create ? Ensure(common) : common;
    }

    private static string Ensure(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}
