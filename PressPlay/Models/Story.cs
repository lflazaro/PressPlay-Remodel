using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PressPlay.Models;

/// <summary>A note pinned to a moment of the programme.</summary>
public sealed partial class Marker : ObservableObject
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [ObservableProperty]
    private int _frame;

    [ObservableProperty]
    private string _text = "";

    [ObservableProperty]
    private MarkerKind _kind;

    /// <summary>For fact checks: somebody has verified the claim.</summary>
    [ObservableProperty]
    private bool _isResolved;
}

/// <summary>
/// One row of the step outline (escaleta). It plans the story, holds the text to be read and, once placed,
/// covers a stretch of the timeline.
/// </summary>
public sealed partial class RundownSegment : ObservableObject
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [ObservableProperty]
    private SegmentKind _kind = SegmentKind.VoiceOver;

    [ObservableProperty]
    private string _title = "";

    /// <summary>Text to be read. Its length estimates the duration and feeds the teleprompter.</summary>
    [ObservableProperty]
    private string _script = "";

    [ObservableProperty]
    private string _speaker = "";

    /// <summary>Planned seconds. 0 = work it out from the script.</summary>
    [ObservableProperty]
    private double _plannedSeconds;

    [ObservableProperty]
    private SegmentStatus _status;

    [ObservableProperty]
    private string _notes = "";

    /// <summary>What is seen: shots, or the name of the recording. While it is empty the timeline says it, see <see cref="RundownFacts"/>.</summary>
    [ObservableProperty]
    private string _pictures = "";

    /// <summary>Names, headlines and credits it carries. While it is empty the timeline says it.</summary>
    [ObservableProperty]
    private string _graphics = "";

    /// <summary>The last words heard, which tell the control room that it is over. While it is empty, those of the text.</summary>
    [ObservableProperty]
    private string _outWords = "";

    /// <summary>It stays in the outline but isn't broadcast, so its time doesn't count.</summary>
    [ObservableProperty]
    private bool _isFloated;

    /// <summary>Stretch of the timeline it covers, or null while it is only a plan.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlaced)), NotifyPropertyChangedFor(nameof(PlacedLength))]
    private int? _startFrame;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlaced)), NotifyPropertyChangedFor(nameof(PlacedLength))]
    private int? _endFrame;

    [JsonIgnore]
    public bool IsPlaced => StartFrame is not null && EndFrame > StartFrame;

    [JsonIgnore]
    public int PlacedLength => IsPlaced ? EndFrame!.Value - StartFrame!.Value : 0;

    public int WordCount => CountWords(Script);

    public static int CountWords(string? text) =>
        string.IsNullOrWhiteSpace(text) ? 0 : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetterOrDigit));

    /// <summary>Seconds needed to read the script aloud.</summary>
    public double ReadingSeconds(double wordsPerMinute) => wordsPerMinute <= 0 ? 0 : WordCount * 60.0 / wordsPerMinute;

    public double EstimatedSeconds(double wordsPerMinute) => PlannedSeconds > 0 ? PlannedSeconds : ReadingSeconds(wordsPerMinute);

    [JsonIgnore]
    public bool IsBlock => Kind == SegmentKind.Block;

    /// <summary>It has a text that somebody of the team has to read, instead of being heard on its own.</summary>
    [JsonIgnore]
    public bool IsRead => !IsFloated && Kind is not (SegmentKind.Soundbite or SegmentKind.NaturalSound or SegmentKind.Tape or SegmentKind.Block);

    /// <summary>The same row again, off the timeline and still to be done.</summary>
    public RundownSegment Copy() => new()
    {
        Kind = Kind, Title = Title, Script = Script, Speaker = Speaker, PlannedSeconds = PlannedSeconds, Notes = Notes, Pictures = Pictures, Graphics = Graphics, OutWords = OutWords, IsFloated = IsFloated
    };
}

/// <summary>Who, what and for when. Printed on the outline and used to name exports.</summary>
public sealed partial class StoryInfo : ObservableObject
{
    /// <summary>Short working name used in the newsroom, e.g. FLOODS-VALENCIA.</summary>
    [ObservableProperty]
    private string _slug = "";

    [ObservableProperty]
    private string _headline = "";

    [ObservableProperty]
    private string _reporter = "";

    [ObservableProperty]
    private string _camera = "";

    [ObservableProperty]
    private string _editor = "";

    [ObservableProperty]
    private string _programme = "";

    [ObservableProperty]
    private DateTime? _airDate;

    /// <summary>Duration agreed with the producer, in seconds. 0 = none.</summary>
    [ObservableProperty]
    private double _targetSeconds;

    /// <summary>Speed used to estimate how long a script takes.</summary>
    [ObservableProperty]
    private double _wordsPerMinute = 160;
}

/// <summary>Programme-wide sound settings.</summary>
public sealed partial class AudioMix : ObservableObject
{
    [ObservableProperty]
    private double _masterVolume = 1;

    /// <summary>Lowers clip sound under the voice-over, and music under everything.</summary>
    [ObservableProperty]
    private bool _isDuckingEnabled = true;

    /// <summary>How much clip sound drops under the voice-over, in dB.</summary>
    [ObservableProperty]
    private double _duckClipsDb = -14;

    /// <summary>How much music and ambience drop under any voice, in dB.</summary>
    [ObservableProperty]
    private double _duckMusicDb = -18;

    public AudioMix Clone() => (AudioMix)MemberwiseClone();
}
