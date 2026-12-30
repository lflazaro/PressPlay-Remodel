using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using PressPlay.Models;
using PressPlay.Playback;
using PressPlay.Serialization;

namespace PressPlay.Common;

/// <summary>Choices of the person sitting at this computer. Nothing here changes how a project looks or sounds.</summary>
public sealed partial class AppSettings : ObservableObject
{
    // ── Programs and folders ────────────────────────────────────────────────

    [ObservableProperty] private string _ffmpegFolder = "";
    [ObservableProperty] private string _lastMediaFolder = "";
    [ObservableProperty] private string _lastProjectFolder = "";

    // ── Editing ─────────────────────────────────────────────────────────────

    [ObservableProperty] private double _stillSeconds = 4;
    [ObservableProperty] private double _graphicSeconds = 5;

    /// <summary>Length of a new transition in seconds.</summary>
    [ObservableProperty] private double _transitionSeconds = 0.4;

    [ObservableProperty] private bool _followPlayhead = true;
    [ObservableProperty] private bool _scrubWithSound = true;

    // ── Preview ─────────────────────────────────────────────────────────────

    [ObservableProperty] private PreviewQuality _previewQuality = PreviewQuality.Automatic;

    /// <summary>Make lighter copies of 4K and HEVC media in the background and edit with them.</summary>
    [ObservableProperty] private bool _useProxies = true;

    [ObservableProperty] private double _monitorVolume = 1;
    [ObservableProperty] private bool _showSafeAreas;

    /// <summary>Shape of the frame drawn over the viewer to check another platform: "", "9:16", "1:1", "4:5".</summary>
    [ObservableProperty] private string _guideShape = "";

    // ── New projects ────────────────────────────────────────────────────────

    [ObservableProperty] private double _defaultFps = 25;
    [ObservableProperty] private int _defaultWidth = 1920;
    [ObservableProperty] private int _defaultHeight = 1080;
    [ObservableProperty] private string _reporter = "";
    [ObservableProperty] private double _wordsPerMinute = 160;

    /// <summary>The station's look. Copied into every new project.</summary>
    public BrandKit Brand { get; set; } = new();

    // ── Recording ───────────────────────────────────────────────────────────

    [ObservableProperty] private string _microphone = "";
    [ObservableProperty] private string _camera = "";
    [ObservableProperty] private int _countdownSeconds = 3;
    [ObservableProperty] private double _teleprompterSize = 54;
    [ObservableProperty] private bool _teleprompterMirrored;

    // ── Saving ──────────────────────────────────────────────────────────────

    [ObservableProperty] private bool _autosave = true;
    [ObservableProperty] private double _autosaveSeconds = 30;

    /// <summary>Earlier versions of each project kept for "Restore an earlier version".</summary>
    [ObservableProperty] private int _keptVersions = 25;

    [ObservableProperty] private double _cacheLimitGigabytes = 12;

    // ── Export ──────────────────────────────────────────────────────────────

    /// <summary>"auto", or the ffmpeg name of a video encoder.</summary>
    [ObservableProperty] private string _videoEncoder = "auto";

    [ObservableProperty] private string _lastExportFolder = "";

    /// <summary>Ids of the deliveries ticked last time.</summary>
    public List<string> LastDeliveries { get; set; } = new();

    /// <summary>Destinations that the user has defined.</summary>
    public List<Export.Delivery> OwnDeliveries { get; set; } = new();

    // ── Window ──────────────────────────────────────────────────────────────

    [ObservableProperty] private double _windowLeft = double.NaN;
    [ObservableProperty] private double _windowTop = double.NaN;
    [ObservableProperty] private double _windowWidth = 1500;
    [ObservableProperty] private double _windowHeight = 900;
    [ObservableProperty] private bool _isWindowMaximized = true;
    [ObservableProperty] private double _leftPanelWidth = 336;
    [ObservableProperty] private double _rightPanelWidth = 312;
    [ObservableProperty] private double _timelineHeight = 350;
    [ObservableProperty] private double _outlineWidth = 1240;
    [ObservableProperty] private double _outlineHeight = 720;

    /// <summary>Starts of the outline as the time of the day instead of from zero.</summary>
    [ObservableProperty] private bool _outlineClock;

    /// <summary>Widths of the columns of the outline that aren't the usual ones; zero for those that are hidden.</summary>
    public Dictionary<string, double> OutlineColumns { get; set; } = new();
    [ObservableProperty] private bool _hasSeenWelcome;

    // ── Loading and saving ──────────────────────────────────────────────────

    public static AppSettings Load() => Load(AppPaths.SettingsFile);

    internal static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<AppSettings>(File.ReadAllBytes(path), ProjectJson.Full) is { } settings)
                return settings.Sanitise();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Warn($"Settings could not be read, using the defaults: {ex.Message}");
        }
        return new AppSettings();
    }

    public void Save() => Save(AppPaths.SettingsFile);

    internal void Save(string path)
    {
        try
        {
            ProjectSerializer.WriteAtomically(path, JsonSerializer.SerializeToUtf8Bytes(this, new JsonSerializerOptions(ProjectJson.Full) { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Settings could not be saved: {ex.Message}");
        }
    }

    private AppSettings Sanitise()
    {
        static double Within(double value, double min, double max, double fallback) => double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
        Brand ??= new();
        LastDeliveries ??= new();
        OwnDeliveries ??= new();
        OutlineColumns ??= new();
        OutlineWidth = Within(OutlineWidth, 860, 8000, 1280);
        OutlineHeight = Within(OutlineHeight, 460, 8000, 760);
        StillSeconds = Within(StillSeconds, 0.2, 120, 4);
        GraphicSeconds = Within(GraphicSeconds, 0.5, 120, 5);
        TransitionSeconds = Within(TransitionSeconds, 0.04, 5, 0.4);
        MonitorVolume = Within(MonitorVolume, 0, 2, 1);
        DefaultFps = Within(DefaultFps, 1, 120, 25);
        DefaultWidth = Math.Clamp(DefaultWidth, 16, 8192);
        DefaultHeight = Math.Clamp(DefaultHeight, 16, 8192);
        WordsPerMinute = Within(WordsPerMinute, 60, 320, 160);
        CountdownSeconds = Math.Clamp(CountdownSeconds, 0, 10);
        AutosaveSeconds = Within(AutosaveSeconds, 5, 3600, 30);
        KeptVersions = Math.Clamp(KeptVersions, 0, 500);
        CacheLimitGigabytes = Within(CacheLimitGigabytes, 1, 2000, 12);
        TeleprompterSize = Within(TeleprompterSize, 18, 160, 54);
        LeftPanelWidth = Within(LeftPanelWidth, 220, 700, 336);
        RightPanelWidth = Within(RightPanelWidth, 220, 600, 312);
        TimelineHeight = Within(TimelineHeight, 140, 1200, 350);
        WindowWidth = Within(WindowWidth, 900, 10000, 1500);
        WindowHeight = Within(WindowHeight, 560, 10000, 900);
        return this;
    }
}

public sealed class RecentProject
{
    public string Name { get; set; } = "";
    public string FilePath { get; set; } = "";
    public DateTime LastOpened { get; set; }
}

/// <summary>The list on the start screen. Same file and format as in previous versions.</summary>
public static class RecentProjects
{
    private const int Max = 16;

    public static List<RecentProject> Load(string? file = null)
    {
        try
        {
            file ??= AppPaths.RecentProjectsFile;
            if (File.Exists(file))
                return (JsonSerializer.Deserialize<List<RecentProject>>(File.ReadAllBytes(file), ProjectJson.Full) ?? new())
                    .Where(p => p.FilePath.Length > 0).OrderByDescending(p => p.LastOpened).ToList();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Recent projects: {ex.Message}");
        }
        return new();
    }

    public static void Add(string path, string name, string? file = null)
    {
        var list = Load(file);
        list.RemoveAll(p => string.Equals(p.FilePath, path, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, new RecentProject { Name = name, FilePath = path, LastOpened = DateTime.Now });
        Save(list.Take(Max).ToList(), file);
    }

    public static void Remove(string path, string? file = null)
    {
        var list = Load(file);
        if (list.RemoveAll(p => string.Equals(p.FilePath, path, StringComparison.OrdinalIgnoreCase)) > 0)
            Save(list, file);
    }

    private static void Save(List<RecentProject> list, string? file)
    {
        try
        {
            ProjectSerializer.WriteAtomically(file ?? AppPaths.RecentProjectsFile, JsonSerializer.SerializeToUtf8Bytes(list, ProjectJson.Full));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Recent projects: {ex.Message}");
        }
    }
}
