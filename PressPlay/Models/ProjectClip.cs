using System.IO;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PressPlay.Models;

public enum MediaStatus
{
    Ready,
    Analysing,
    Offline,
    Failed
}

/// <summary>A file in the media bin, together with what the desk needs to know before airing it.</summary>
public sealed partial class ProjectClip : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [ObservableProperty, NotifyPropertyChangedFor(nameof(FileName)), NotifyPropertyChangedFor(nameof(DisplayName))]
    private string _filePath = "";

    /// <summary>Path relative to the project file, so a project folder can be moved or handed over.</summary>
    [ObservableProperty]
    private string _relativePath = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayName))]
    private string _name = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ItemType)), NotifyPropertyChangedFor(nameof(TechnicalSummary)), NotifyPropertyChangedFor(nameof(DurationLabel))]
    private MediaInfo _info = new();

    // ── What the desk needs to know ─────────────────────────────────────────

    /// <summary>Who is speaking. Offered as text for the lower third.</summary>
    [ObservableProperty]
    private string _speaker = "";

    [ObservableProperty]
    private string _speakerRole = "";

    /// <summary>Agency, colleague or user who supplied the footage.</summary>
    [ObservableProperty]
    private string _source = "";

    /// <summary>Text the licence requires on screen. Empty = no credit needed.</summary>
    [ObservableProperty]
    private string _creditText = "";

    [ObservableProperty]
    private RightsStatus _rights = RightsStatus.Unknown;

    [ObservableProperty]
    private DateTime? _embargoUntil;

    /// <summary>The people shown must not be recognisable.</summary>
    [ObservableProperty]
    private bool _isSensitive;

    [ObservableProperty]
    private string _location = "";

    [ObservableProperty]
    private string _notes = "";

    /// <summary>Marks set in the source viewer, in seconds.</summary>
    [ObservableProperty]
    private double? _markIn;

    [ObservableProperty]
    private double? _markOut;

    /// <summary>How far the sound must be shifted against the picture, in seconds. Fixes cameras with late audio.</summary>
    [ObservableProperty]
    private double _audioDelay;

    // ── Runtime state ───────────────────────────────────────────────────────

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(IsOffline)), NotifyPropertyChangedFor(nameof(IsAnalysing))]
    private MediaStatus _status = MediaStatus.Ready;

    [ObservableProperty]
    [property: JsonIgnore]
    private string _statusText = "";

    [ObservableProperty]
    [property: JsonIgnore]
    private BitmapSource? _thumbnail;

    /// <summary>Lighter copy used while editing, or null.</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(HasProxy))]
    private string? _proxyPath;

    /// <summary>How many timeline items use this file.</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private int _useCount;

    [JsonIgnore]
    public bool HasProxy => ProxyPath is not null;

    [JsonIgnore]
    public bool IsOffline => Status == MediaStatus.Offline;

    [JsonIgnore]
    public bool IsAnalysing => Status == MediaStatus.Analysing;

    [JsonIgnore]
    public string FileName => Path.GetFileName(FilePath);

    [JsonIgnore]
    public string DisplayName => Name.Length > 0 ? Name : FileName;

    [JsonIgnore]
    public TrackItemType ItemType => Info.IsImage ? TrackItemType.Image : Info.HasVideo ? TrackItemType.Video : TrackItemType.Audio;

    [JsonIgnore]
    public string DurationLabel => Info.IsImage ? "Still" : Info.Duration > 0 ? TimeCode.FormatShort(Info.Duration) : "";

    [JsonIgnore]
    public string TechnicalSummary
    {
        get
        {
            var parts = new List<string>();
            if (Info.HasVideo && Info.Width > 0)
                parts.Add($"{Info.Width}×{Info.Height}");
            if (Info.HasVideo && !Info.IsImage && Info.Fps > 0)
                parts.Add(FrameRates.ToLabel(Info.Fps));
            if (!Info.HasVideo && Info.AudioSampleRate > 0)
                parts.Add($"{Info.AudioSampleRate / 1000.0:0.#} kHz");
            var codec = Info.HasVideo ? Info.VideoCodec : Info.AudioCodec;
            if (codec.Length > 0)
                parts.Add(codec.ToUpperInvariant());
            return string.Join(" · ", parts);
        }
    }

    public ProjectClip() { }

    public ProjectClip(string filePath) => FilePath = filePath;

    /// <summary>Length in project frames. Stills have no length of their own.</summary>
    public int LengthInFrames(double projectFps) => Info.IsImage ? 0 : Math.Max(1, FrameRates.ToFrames(Info.Duration, projectFps));

    /// <summary>May the footage be aired at <paramref name="when"/>?</summary>
    public bool IsClearedFor(DateTime when) => Rights switch
    {
        RightsStatus.Own or RightsStatus.Cleared => true,
        RightsStatus.Embargoed => EmbargoUntil is { } until && until <= when,
        _ => false
    };
}
