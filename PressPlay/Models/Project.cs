using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PressPlay.Models;

/// <summary>
/// Marks state that belongs to the way the project is being looked at. It is saved with the project but
/// it neither makes it "modified" nor is it affected by undo.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ViewStateAttribute : Attribute;

/// <summary>A news package: media, timeline, rundown and everything needed to deliver it.</summary>
public sealed partial class Project : ObservableObject
{
    public const int CurrentFormatVersion = 2;

    public int FormatVersion { get; set; } = CurrentFormatVersion;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [ObservableProperty]
    private string _name = "Untitled";

    [ObservableProperty]
    private double _fps = 25;

    [ObservableProperty]
    private int _width = 1920;

    [ObservableProperty]
    private int _height = 1080;

    public ObservableCollection<ProjectClip> Clips { get; set; } = new();
    public ObservableCollection<Track> Tracks { get; set; } = new();
    public ObservableCollection<Marker> Markers { get; set; } = new();
    public ObservableCollection<RundownSegment> Rundown { get; set; } = new();

    public StoryInfo Story { get; set; } = new();
    public BrandKit Brand { get; set; } = new();
    public CaptionStyle CaptionStyle { get; set; } = new();
    public AudioMix Mix { get; set; } = new();

    // ── View state ──────────────────────────────────────────────────────────

    [ObservableProperty]
    [property: ViewState]
    private int _playhead;

    /// <summary>Timeline scale in pixels per second.</summary>
    [ObservableProperty]
    [property: ViewState]
    private double _pixelsPerSecond = 40;

    [ObservableProperty]
    [property: ViewState]
    private bool _isSnappingEnabled = true;

    [ObservableProperty]
    [property: ViewState]
    private int? _markIn;

    [ObservableProperty]
    [property: ViewState]
    private int? _markOut;

    // ── Queries ─────────────────────────────────────────────────────────────

    [JsonIgnore]
    public IEnumerable<TrackItemBase> AllItems => Tracks.SelectMany(t => t.Items);

    [JsonIgnore]
    public IEnumerable<TrackItemBase> SelectedItems => AllItems.Where(i => i.IsSelected);

    /// <summary>First frame after the last item.</summary>
    [JsonIgnore]
    public int DurationFrames => Tracks.Count == 0 ? 0 : Tracks.Max(t => t.EndPosition);

    [JsonIgnore]
    public double DurationSeconds => FrameRates.ToSeconds(DurationFrames, Fps);

    [JsonIgnore]
    public double AspectRatio => Height > 0 ? (double)Width / Height : 16.0 / 9;

    public Track? TrackOf(TrackItemBase item) => Tracks.FirstOrDefault(t => t.Items.Contains(item));

    public TrackItemBase? FindItem(Guid id) => AllItems.FirstOrDefault(i => i.InstanceId == id);

    public ProjectClip? FindClip(string? id) => string.IsNullOrEmpty(id) ? null : Clips.FirstOrDefault(c => c.Id == id);

    public ProjectClip? ClipOf(TrackItemBase? item) => item is MediaTrackItem media ? FindClip(media.ClipId) : null;

    public IEnumerable<TrackItemBase> UsesOf(ProjectClip clip) => AllItems.Where(i => i is MediaTrackItem m && m.ClipId == clip.Id);

    /// <summary>The item plus whatever is linked to it.</summary>
    public IEnumerable<TrackItemBase> WithLinked(TrackItemBase item) =>
        item.LinkId is { } link ? AllItems.Where(i => i.LinkId == link) : new[] { item };

    public Track AddTrack(TimelineTrackType type, TrackRole role, string? name = null)
    {
        var track = Track.Create(type, role, name ?? NextTrackName(type, role));
        Tracks.Insert(IndexForNewTrack(type, role), track);
        return track;
    }

    /// <summary>
    /// Order from top to bottom: captions, graphics, pictures, voice, other sound, music. A new graphics
    /// or picture track goes above its siblings so it can cover them; sound goes below.
    /// </summary>
    private int IndexForNewTrack(TimelineTrackType type, TrackRole role)
    {
        int Rank(Track t) => Order(t.Type, t.Role);
        static int Order(TimelineTrackType t, TrackRole r) => t switch
        {
            TimelineTrackType.Caption => 0,
            TimelineTrackType.Video => r == TrackRole.Graphics ? 1 : 2,
            _ => r switch { TrackRole.Voice => 3, TrackRole.Sync => 4, TrackRole.Ambience => 5, _ => 6 }
        };

        int rank = Order(type, role);
        if (type == TimelineTrackType.Audio)
        {
            for (int i = Tracks.Count - 1; i >= 0; i--)
                if (Rank(Tracks[i]) <= rank)
                    return i + 1;
            return 0;
        }

        for (int i = 0; i < Tracks.Count; i++)
            if (Rank(Tracks[i]) >= rank)
                return i;
        return Tracks.Count;
    }

    private string NextTrackName(TimelineTrackType type, TrackRole role)
    {
        var baseName = role switch
        {
            TrackRole.Graphics => "Graphics",
            TrackRole.Voice => "Voice-over",
            TrackRole.Sync => "Interviews",
            TrackRole.Ambience => "Ambience",
            TrackRole.Music => "Music",
            TrackRole.Captions => "Captions",
            _ => "Pictures"
        };
        if (Tracks.All(t => t.Name != baseName))
            return baseName;
        for (int n = 2; ; n++)
            if (Tracks.All(t => t.Name != $"{baseName} {n}"))
                return $"{baseName} {n}";
    }

    /// <summary>The tracks of a normal news package.</summary>
    public static Project CreateDefault(double fps = 25, int width = 1920, int height = 1080)
    {
        var project = new Project { Fps = fps, Width = width, Height = height };
        project.AddTrack(TimelineTrackType.Video, TrackRole.Graphics);
        project.AddTrack(TimelineTrackType.Video, TrackRole.Picture);
        project.AddTrack(TimelineTrackType.Audio, TrackRole.Voice);
        project.AddTrack(TimelineTrackType.Audio, TrackRole.Music);
        return project;
    }
}
