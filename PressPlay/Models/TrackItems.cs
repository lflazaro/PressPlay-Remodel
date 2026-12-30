using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using PressPlay.Effects;
using PressPlay.Serialization;

namespace PressPlay.Models;

/// <summary>
/// Anything that sits on a track. All positions are whole project frames.
/// <para>
/// These classes are the project file: every public read/write property is saved, restored by undo and
/// copied by the clipboard. Runtime-only state has to say so with <see cref="JsonIgnoreAttribute"/>.
/// </para>
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(TrackItem), "clip")]
[JsonDerivedType(typeof(AudioTrackItem), "audio")]
[JsonDerivedType(typeof(GraphicTrackItem), "graphic")]
[JsonDerivedType(typeof(CaptionTrackItem), "caption")]
public abstract partial class TrackItemBase : ObservableObject
{
    public Guid InstanceId { get; set; } = Guid.NewGuid();

    /// <summary>Items sharing a link id are selected and moved together (a picture and its detached sound).</summary>
    public Guid? LinkId { get; set; }

    /// <summary>First timeline frame.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EndPosition))]
    private int _position;

    /// <summary>Frames occupied on the timeline.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EndPosition))]
    private int _length = 1;

    /// <summary>First source frame used, in project frames. Fractional only when the speed isn't 100 %.</summary>
    [ObservableProperty]
    private double _start;

    [ObservableProperty]
    private int _fadeInFrame;

    [ObservableProperty]
    private int _fadeOutFrame;

    /// <summary>A disabled item stays in place but is neither seen nor heard.</summary>
    [ObservableProperty]
    private bool _isEnabled = true;

    [ObservableProperty]
    private string _name = "";

    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isSelected;

    /// <summary>First timeline frame after the item.</summary>
    [JsonIgnore]
    public int EndPosition => Position + Length;

    [JsonIgnore]
    public abstract TrackItemType Type { get; }

    [JsonIgnore]
    public abstract string DisplayName { get; }

    public bool Contains(int frame) => frame >= Position && frame < EndPosition;
    public bool Overlaps(int start, int end) => Position < end && EndPosition > start;

    /// <summary>Read-only copy with the same identity, safe to hand to the rendering threads.</summary>
    public TrackItemBase Snapshot()
    {
        var copy = (TrackItemBase)MemberwiseClone();
        copy.DetachCollections();
        return copy;
    }

    /// <summary>Editable copy with a new identity, for split and paste. Carries over everything that is saved.</summary>
    public TrackItemBase Duplicate()
    {
        var copy = ProjectJson.Clone(this);
        copy.InstanceId = Guid.NewGuid();
        return copy;
    }

    /// <summary>Replaces shared mutable members after a shallow copy.</summary>
    protected virtual void DetachCollections() { }
}

/// <summary>Items that play a file at some speed, with sound.</summary>
public abstract partial class MediaTrackItem : TrackItemBase
{
    /// <summary>Id of the <see cref="ProjectClip"/> being used.</summary>
    [ObservableProperty]
    private string _clipId = "";

    /// <summary>1 = normal, 0 = freeze frame.</summary>
    [ObservableProperty]
    private double _speed = 1;

    /// <summary>Linear gain. 1 = as recorded.</summary>
    [ObservableProperty]
    private double _volume = 1;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private ChannelMode _channels;

    /// <summary>Volume automation, in linear gain.</summary>
    public KeyframeCurve VolumeKeyframes { get; set; } = new();

    /// <summary>Alters the voice beyond recognition, for sources who must not be identified.</summary>
    [ObservableProperty]
    private bool _disguiseVoice;

    /// <summary>Removes rumble and steady background noise.</summary>
    [ObservableProperty]
    private bool _cleanVoice;

    [JsonIgnore]
    public bool IsFreezeFrame => Speed == 0;

    /// <summary>Source position (project frames) shown at a timeline frame.</summary>
    public double SourceFrameAt(double timelineFrame) => Start + (timelineFrame - Position) * Speed;

    /// <summary>First source frame no longer used.</summary>
    [JsonIgnore]
    public double SourceEnd => Start + Length * Speed;

    protected override void DetachCollections()
    {
        base.DetachCollections();
        VolumeKeyframes = VolumeKeyframes.Clone();
    }
}

/// <summary>A video or still picture with its place in the frame, animation and effects.</summary>
public sealed partial class TrackItem : MediaTrackItem, IVisualItem
{
    [ObservableProperty]
    private bool _isImage;

    [ObservableProperty]
    private string _fileName = "";

    [ObservableProperty]
    private FitMode _fitMode = FitMode.Fit;

    [ObservableProperty]
    private double _translateX;

    [ObservableProperty]
    private double _translateY;

    [ObservableProperty]
    private double _scaleX = 1;

    [ObservableProperty]
    private double _scaleY = 1;

    [ObservableProperty]
    private double _rotation;

    [ObservableProperty]
    private double _opacity = 1;

    [ObservableProperty]
    private bool _flipHorizontal;

    /// <summary>Fractions of the picture hidden on each side.</summary>
    [ObservableProperty]
    private double _cropLeft;

    [ObservableProperty]
    private double _cropTop;

    [ObservableProperty]
    private double _cropRight;

    [ObservableProperty]
    private double _cropBottom;

    /// <summary>Horizontal point of interest (0 = left, 1 = right) kept in frame by vertical and square exports.</summary>
    [ObservableProperty]
    private double _focusX = 0.5;

    [ObservableProperty]
    private BlendMode _blendMode = BlendMode.Normal;

    [ObservableProperty]
    private FadeColor _fadeColor = FadeColor.Black;

    /// <summary>Used where this clip starts over the previous one on the same track.</summary>
    [ObservableProperty]
    private TransitionKind _transition = TransitionKind.Dissolve;

    public Dictionary<string, KeyframeCurve> Keyframes { get; set; } = new();

    public ObservableCollection<EffectBase> Effects { get; set; } = new();

    [JsonIgnore]
    public override TrackItemType Type => IsImage ? TrackItemType.Image : TrackItemType.Video;

    [JsonIgnore]
    public override string DisplayName => Name.Length > 0 ? Name : FileName;

    public T? Effect<T>() where T : EffectBase => Effects.OfType<T>().FirstOrDefault();

    protected override void DetachCollections()
    {
        base.DetachCollections();
        Keyframes = Keyframes.ToDictionary(p => p.Key, p => p.Value.Clone());
        Effects = new ObservableCollection<EffectBase>(Effects.Select(e => e.Clone()));
    }
}

/// <summary>Sound on an audio track.</summary>
public sealed partial class AudioTrackItem : MediaTrackItem
{
    [ObservableProperty]
    private string _fileName = "";

    [JsonIgnore]
    public override TrackItemType Type => TrackItemType.Audio;

    [JsonIgnore]
    public override string DisplayName => Name.Length > 0 ? Name : FileName;
}

/// <summary>One subtitle.</summary>
public sealed partial class CaptionTrackItem : TrackItemBase
{
    [ObservableProperty]
    private string _text = "";

    [JsonIgnore]
    public override TrackItemType Type => TrackItemType.Caption;

    [JsonIgnore]
    public override string DisplayName => Text.ReplaceLineEndings(" ");
}

/// <summary>Position, size and opacity shared by pictures and graphics, all of them animatable.</summary>
public interface IVisualItem
{
    double TranslateX { get; set; }
    double TranslateY { get; set; }
    double ScaleX { get; set; }
    double ScaleY { get; set; }
    double Rotation { get; set; }
    double Opacity { get; set; }
    Dictionary<string, KeyframeCurve> Keyframes { get; set; }
}

/// <summary>Names of the animatable properties and how to read and write them.</summary>
public static class Animatable
{
    public static readonly string[] Properties =
    {
        nameof(IVisualItem.TranslateX), nameof(IVisualItem.TranslateY), nameof(IVisualItem.ScaleX),
        nameof(IVisualItem.ScaleY), nameof(IVisualItem.Rotation), nameof(IVisualItem.Opacity)
    };

    public static double Get(this IVisualItem item, string property) => property switch
    {
        nameof(IVisualItem.TranslateX) => item.TranslateX,
        nameof(IVisualItem.TranslateY) => item.TranslateY,
        nameof(IVisualItem.ScaleX) => item.ScaleX,
        nameof(IVisualItem.ScaleY) => item.ScaleY,
        nameof(IVisualItem.Rotation) => item.Rotation,
        nameof(IVisualItem.Opacity) => item.Opacity,
        _ => throw new ArgumentOutOfRangeException(nameof(property), property, "Not an animatable property")
    };

    public static void Set(this IVisualItem item, string property, double value)
    {
        switch (property)
        {
            case nameof(IVisualItem.TranslateX): item.TranslateX = value; break;
            case nameof(IVisualItem.TranslateY): item.TranslateY = value; break;
            case nameof(IVisualItem.ScaleX): item.ScaleX = value; break;
            case nameof(IVisualItem.ScaleY): item.ScaleY = value; break;
            case nameof(IVisualItem.Rotation): item.Rotation = value; break;
            case nameof(IVisualItem.Opacity): item.Opacity = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(property), property, "Not an animatable property");
        }
    }

    /// <summary>Value at a source frame, without touching the model.</summary>
    public static double Evaluate(this IVisualItem item, string property, double sourceFrame) =>
        item.Keyframes.TryGetValue(property, out var curve) && curve.Count > 0
            ? curve.Evaluate(sourceFrame, item.Get(property))
            : item.Get(property);

    public static bool IsAnimated(this IVisualItem item) => item.Keyframes.Values.Any(c => c.Count > 0);

    public static bool IsAnimated(this IVisualItem item, string property) =>
        item.Keyframes.TryGetValue(property, out var curve) && curve.Count > 0;

    /// <summary>Changes a value, writing a keyframe instead if the property is animated.</summary>
    public static void SetAt(this IVisualItem item, string property, double value, int sourceFrame)
    {
        if (item.Keyframes.TryGetValue(property, out var curve) && curve.Count > 0)
            curve.Set(sourceFrame, value);
        else
            item.Set(property, value);
    }
}
