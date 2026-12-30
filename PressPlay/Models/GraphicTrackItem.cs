using System.Text.Json.Serialization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PressPlay.Models;

/// <summary>On-screen graphics a news desk uses every day. They stay editable on the timeline.</summary>
public enum GraphicKind
{
    /// <summary>Name and role of whoever is speaking.</summary>
    LowerThird,
    /// <summary>Place and date.</summary>
    Location,
    /// <summary>Kicker and headline across the screen.</summary>
    Headline,
    /// <summary>Text crawling along the bottom.</summary>
    Ticker,
    /// <summary>A quotation with its author.</summary>
    Quote,
    /// <summary>One figure and what it means.</summary>
    KeyFigure,
    /// <summary>Points that appear one after another.</summary>
    BulletList,
    /// <summary>Who the pictures belong to.</summary>
    SourceCredit,
    /// <summary>LIVE, ARCHIVE, EXCLUSIVE…</summary>
    Tag,
    /// <summary>Full-frame title.</summary>
    Title,
    /// <summary>Reporter, camera and editing.</summary>
    Credits,
    /// <summary>Station logo.</summary>
    Logo,
    /// <summary>Drawn piece by piece in the title editor.</summary>
    Design
}

public enum GraphicStyle
{
    /// <summary>Solid blocks with an accent edge.</summary>
    Block,
    /// <summary>Text over a thin line, no box.</summary>
    Line,
    /// <summary>Dark translucent panel.</summary>
    Glass,
    /// <summary>Two contrasting boxes, one per line.</summary>
    Split
}

public enum GraphicAnimation
{
    None,
    Fade,
    Wipe,
    Slide
}

public enum GraphicAnchor
{
    Auto,
    BottomLeft,
    BottomCenter,
    BottomRight,
    TopLeft,
    TopCenter,
    TopRight,
    Center
}

/// <summary>A template graphic with live text. Colours left empty follow the project's station look.</summary>
public sealed partial class GraphicTrackItem : TrackItemBase, IVisualItem
{
    [ObservableProperty]
    private GraphicKind _kind;

    [ObservableProperty]
    private GraphicStyle _style;

    [ObservableProperty]
    private GraphicAnimation _animation = GraphicAnimation.Wipe;

    [ObservableProperty]
    private GraphicAnchor _anchor;

    /// <summary>Main line: a name, a headline, a figure…</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayName))]
    private string _title = "";

    /// <summary>Second line: a role, a date, an author…</summary>
    [ObservableProperty]
    private string _subtitle = "";

    /// <summary>Small line above the title.</summary>
    [ObservableProperty]
    private string _kicker = "";

    [ObservableProperty]
    private string _imagePath = "";

    /// <summary>What was drawn in the title editor, only for <see cref="GraphicKind.Design"/>.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayName))]
    private TitleDesign? _design;

    [ObservableProperty]
    private double _textScale = 1;

    [ObservableProperty]
    private Color? _primaryColor;

    [ObservableProperty]
    private Color? _accentColor;

    [ObservableProperty]
    private Color? _textColor;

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

    public Dictionary<string, KeyframeCurve> Keyframes { get; set; } = new();

    [JsonIgnore]
    public override TrackItemType Type => TrackItemType.Graphic;

    [JsonIgnore]
    public override string DisplayName
    {
        get
        {
            if (Name.Length > 0)
                return Name;
            var text = Kind == GraphicKind.Design ? Words.Split('\n')[0] : Title.Length > 0 ? Title : Kicker.Length > 0 ? Kicker : Subtitle;
            return text.Length > 0 ? text.ReplaceLineEndings(" ") : GraphicNames.NameOf(Kind);
        }
    }

    /// <summary>Everything that can be read in it.</summary>
    [JsonIgnore]
    public string Words => Kind == GraphicKind.Design ? Design?.Words ?? "" : $"{Kicker}\n{Title}\n{Subtitle}";

    /// <summary>The pictures it needs, apart from the logo of the station.</summary>
    [JsonIgnore]
    public IEnumerable<string> ImagePaths => new[] { ImagePath }.Concat(Design?.Layers.Select(l => l.ImagePath) ?? Array.Empty<string>()).Where(p => p.Length > 0);

    /// <summary>The same pictures, somewhere else.</summary>
    public void MoveImages(Func<string, string> newPath)
    {
        ImagePath = ImagePath.Length > 0 ? newPath(ImagePath) : "";
        if (Design is { } design && design.Layers.Any(l => l.ImagePath.Length > 0 && newPath(l.ImagePath) != l.ImagePath))
            Design = design.With(d => d.Layers.ForEach(l => l.ImagePath = l.ImagePath.Length > 0 ? newPath(l.ImagePath) : ""));
    }

    protected override void DetachCollections()
    {
        base.DetachCollections();
        Keyframes = Keyframes.ToDictionary(p => p.Key, p => p.Value.Clone());
    }
}

/// <summary>The station's look, applied to every graphic that doesn't override it.</summary>
public sealed partial class BrandKit : ObservableObject
{
    [ObservableProperty]
    private string _stationName = "";

    [ObservableProperty]
    private Color _primaryColor = Color.FromRgb(0x16, 0x1A, 0x22);

    [ObservableProperty]
    private Color _accentColor = Color.FromRgb(0xE5, 0x3A, 0x2B);

    [ObservableProperty]
    private Color _textColor = Colors.White;

    [ObservableProperty]
    private string _headingFont = "Bahnschrift";

    [ObservableProperty]
    private string _bodyFont = "Segoe UI";

    [ObservableProperty]
    private string _logoPath = "";

    [ObservableProperty]
    private GraphicStyle _style = GraphicStyle.Block;

    public BrandKit Clone() => (BrandKit)MemberwiseClone();
}

public enum CaptionBackground
{
    Box,
    Outline,
    Shadow
}

/// <summary>How burnt-in captions look. One setting for the whole programme.</summary>
public sealed partial class CaptionStyle : ObservableObject
{
    /// <summary>Text height as a percentage of the frame height.</summary>
    [ObservableProperty]
    private double _size = 5;

    /// <summary>Distance from the bottom edge as a percentage of the frame height.</summary>
    [ObservableProperty]
    private double _bottomMargin = 9;

    [ObservableProperty]
    private CaptionBackground _background = CaptionBackground.Box;

    [ObservableProperty]
    private Color _textColor = Colors.White;

    [ObservableProperty]
    private Color _boxColor = Color.FromArgb(0xC0, 0, 0, 0);

    [ObservableProperty]
    private bool _isBold = true;

    [ObservableProperty]
    private bool _isVisible = true;

    public CaptionStyle Clone() => (CaptionStyle)MemberwiseClone();
}
