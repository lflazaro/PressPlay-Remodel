using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PressPlay.Models;

/// <summary>A row of the timeline. Track 0 is the top row and is drawn over the others.</summary>
public sealed partial class Track : ObservableObject
{
    public const double DefaultHeight = 64;
    public const double MinHeight = 34;
    public const double MaxHeight = 220;

    public Guid Id { get; set; } = Guid.NewGuid();

    [ObservableProperty]
    private string _name = "";

    [ObservableProperty]
    private TimelineTrackType _type;

    [ObservableProperty]
    private TrackRole _role;

    [ObservableProperty]
    private double _height = DefaultHeight;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private bool _isSolo;

    [ObservableProperty]
    private bool _isLocked;

    /// <summary>Hidden tracks are left out of the preview and of the export.</summary>
    [ObservableProperty]
    private bool _isHidden;

    [ObservableProperty]
    private double _volume = 1;

    public ObservableCollection<TrackItemBase> Items { get; set; } = new();

    [JsonIgnore]
    public bool IsVideo => Type == TimelineTrackType.Video;

    [JsonIgnore]
    public bool IsAudio => Type == TimelineTrackType.Audio;

    [JsonIgnore]
    public int EndPosition => Items.Count == 0 ? 0 : Items.Max(i => i.EndPosition);

    public bool Accepts(TrackItemBase item) => item switch
    {
        TrackItem or GraphicTrackItem => Type == TimelineTrackType.Video,
        AudioTrackItem => Type == TimelineTrackType.Audio,
        CaptionTrackItem => Type == TimelineTrackType.Caption,
        _ => false
    };

    /// <summary>Topmost item at a frame. Where two overlap, the one starting later is on top.</summary>
    public TrackItemBase? ItemAt(int frame)
    {
        TrackItemBase? best = null;
        foreach (var item in Items)
            if (item.Contains(frame) && (best is null || item.Position >= best.Position))
                best = item;
        return best;
    }

    public IEnumerable<TrackItemBase> InOrder() => Items.OrderBy(i => i.Position).ThenBy(i => i.EndPosition);

    /// <summary>Is there room for an item without touching anything?</summary>
    public bool IsFree(int start, int end) => !Items.Any(i => i.Overlaps(start, end));

    public static Track Create(TimelineTrackType type, TrackRole role, string name) => new()
    {
        Type = type,
        Role = role,
        Name = name,
        Height = type switch
        {
            TimelineTrackType.Caption => 38,
            TimelineTrackType.Audio => 56,
            _ => role == TrackRole.Graphics ? 42 : 72
        }
    };
}
