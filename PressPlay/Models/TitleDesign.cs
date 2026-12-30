using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PressPlay.Serialization;

namespace PressPlay.Models;

public enum TitleLayerKind
{
    Text,
    Rectangle,
    Ellipse,
    Image
}

public enum TextSide
{
    Left,
    Center,
    Right
}

/// <summary>One piece of a design: a text, a shape or a picture. Positions and sizes are in the measures of the design.</summary>
public sealed partial class TitleLayer : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    [ObservableProperty]
    private TitleLayerKind _kind;

    /// <summary>What it is, for the list and for whoever fills in the text later. Texts can do without it.</summary>
    [ObservableProperty]
    private string _name = "";

    [ObservableProperty]
    private double _x;

    [ObservableProperty]
    private double _y;

    [ObservableProperty]
    private double _width = 400;

    /// <summary>In a text it comes from what is written.</summary>
    [ObservableProperty]
    private double _height = 100;

    /// <summary>Degrees clockwise around its centre.</summary>
    [ObservableProperty]
    private double _rotation;

    [ObservableProperty]
    private double _opacity = 1;

    [ObservableProperty]
    private bool _isHidden;

    /// <summary>Can't be picked with the mouse, so what is on top is easier to move.</summary>
    [ObservableProperty]
    private bool _isLocked;

    // ── Text ────────────────────────────────────────────────────────────────

    [ObservableProperty]
    private string _text = "";

    [ObservableProperty]
    private string _font = "Segoe UI";

    [ObservableProperty]
    private double _size = 64;

    [ObservableProperty]
    private bool _isBold;

    [ObservableProperty]
    private bool _isItalic;

    [ObservableProperty]
    private TextSide _side;

    /// <summary>Distance between lines, in heights of the text.</summary>
    [ObservableProperty]
    private double _lineHeight = 1.15;

    /// <summary>Extra room between letters.</summary>
    [ObservableProperty]
    private double _spacing;

    // ── Paint ───────────────────────────────────────────────────────────────

    [ObservableProperty]
    private Color _fill = Colors.White;

    /// <summary>With a second colour the first one turns into it little by little.</summary>
    [ObservableProperty]
    private Color? _fillEnd;

    /// <summary>Direction in which the colour changes: 0 to the right, 90 down.</summary>
    [ObservableProperty]
    private double _fillAngle;

    [ObservableProperty]
    private Color? _outline;

    [ObservableProperty]
    private double _outlineWidth = 4;

    /// <summary>Radius of the corners of rectangles and pictures.</summary>
    [ObservableProperty]
    private double _corner;

    [ObservableProperty]
    private Color? _shadow;

    [ObservableProperty]
    private double _shadowX = 4;

    [ObservableProperty]
    private double _shadowY = 4;

    [ObservableProperty]
    private double _shadowBlur = 8;

    [ObservableProperty]
    private string _imagePath = "";

    [JsonIgnore]
    public (double X, double Y) Center => (X + Width / 2, Y + Height / 2);

    [JsonIgnore]
    public string Label => Name.Length > 0 ? Name : Kind switch
    {
        TitleLayerKind.Text => Text.Trim().Length > 0 ? Text.Trim().ReplaceLineEndings(" ") : "Text",
        TitleLayerKind.Rectangle => "Rectangle",
        TitleLayerKind.Ellipse => "Ellipse",
        _ => ImagePath.Length > 0 ? System.IO.Path.GetFileNameWithoutExtension(ImagePath) : "Picture"
    };

    public TitleLayer Copy() => (TitleLayer)MemberwiseClone();

    /// <summary>The same text layer saying something else.</summary>
    public TitleLayer With(string text)
    {
        var copy = Copy();
        copy.Text = text;
        return copy;
    }
}

/// <summary>
/// A graphic drawn piece by piece. Once it is on the timeline it isn't changed in place: another one is put instead,
/// so two designs can be compared and their pictures kept.
/// </summary>
public sealed class TitleDesign : IEquatable<TitleDesign>
{
    private string? _content;

    /// <summary>Size of the frame it was drawn on. In another one it is scaled to fit.</summary>
    public double Width { get; set; } = 1920;
    public double Height { get; set; } = 1080;

    /// <summary>From the back to the front.</summary>
    public List<TitleLayer> Layers { get; set; } = new();

    [JsonIgnore]
    public IEnumerable<TitleLayer> Texts => Layers.Where(l => l is { Kind: TitleLayerKind.Text, IsHidden: false });

    /// <summary>Everything that can be read in it, from top to bottom.</summary>
    [JsonIgnore]
    public string Words => string.Join("\n", Texts.OrderBy(t => t.Y).Select(t => t.Text.Trim()).Where(t => t.Length > 0));

    /// <summary>Nothing of what is behind can be seen.</summary>
    [JsonIgnore]
    public bool IsOpaque => Layers.Any(l => l is { Kind: TitleLayerKind.Rectangle, IsHidden: false, Opacity: > 0.99, Fill.A: 255, Corner: < 1 } && l.FillEnd is not { A: < 255 } && Math.Abs(l.Rotation % 90) < 0.01
        && l.X <= 1 && l.Y <= 1 && l.X + l.Width >= Width - 1 && l.Y + l.Height >= Height - 1);

    public TitleDesign Copy() => new() { Width = Width, Height = Height, Layers = Layers.Select(l => l.Copy()).ToList() };

    /// <summary>The same design with something changed.</summary>
    public TitleDesign With(Action<TitleDesign> change)
    {
        var copy = Copy();
        change(copy);
        return copy;
    }

    public string ToJson() => JsonSerializer.Serialize(this, ProjectJson.Full);

    public static TitleDesign Parse(string json) => JsonSerializer.Deserialize<TitleDesign>(json, ProjectJson.Full) ?? throw new JsonException("There is no design in it.");

    private string Content => _content ??= ToJson();

    public bool Equals(TitleDesign? other) => other is not null && (ReferenceEquals(this, other) || Content == other.Content);
    public override bool Equals(object? other) => Equals(other as TitleDesign);
    public override int GetHashCode() => Content.GetHashCode();
}
