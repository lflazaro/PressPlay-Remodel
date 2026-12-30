using System.Collections.Concurrent;
using System.Windows.Media;
using PressPlay.Themes;

namespace PressPlay.Icons;

/// <summary>
/// The drawings, made for PressPlay on a 24×24 grid. Each one has up to three parts: an outline 1.6 units
/// thick, areas filled with a faint tone of the same colour, and solid areas.
/// </summary>
public static class IconLibrary
{
    public const double Grid = 24;
    public const double LineThickness = 1.6;
    public const double ToneOpacity = 0.24;

    public sealed record Drawing(Geometry? Line, Geometry? Tone, Geometry? Solid);

    private static readonly ConcurrentDictionary<IconKind, Drawing> Parsed = new();

    public static Drawing Of(IconKind kind) => Parsed.GetOrAdd(kind, k =>
    {
        if (!Paths.TryGetValue(k, out var p))
            return new Drawing(null, null, null);
        return new Drawing(Parse(p.Line), Parse(p.Tone), Parse(p.Solid));
    });

    /// <summary>Icons nobody has drawn yet. The tests make sure there are none.</summary>
    internal static IEnumerable<IconKind> Missing => Enum.GetValues<IconKind>().Where(k => k != IconKind.None && !Paths.ContainsKey(k));

    private static Geometry? Parse(string? data)
    {
        if (string.IsNullOrEmpty(data))
            return null;
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    /// <summary>Draws an icon into a square of the given size with its corner at the origin.</summary>
    /// <param name="hasRelief">Metal, lacquer and shadow, or everything in one flat colour.</param>
    public static void Draw(DrawingContext context, IconKind kind, double size, Brush brush, Brush? tone = null, double thickness = LineThickness, bool hasRelief = true)
    {
        var drawing = Of(kind);
        double scale = size / Grid;
        context.PushTransform(new ScaleTransform(scale, scale));
        if (hasRelief && brush is SolidColorBrush { Color: var color })
        {
            var paint = IconPaint.Of(kind, color, (tone as SolidColorBrush)?.Color);
            // One pixel lower, whatever the size.
            context.PushTransform(new TranslateTransform(0, 1 / scale));
            Fill(context, drawing, Palette.TextShadow, drawing.Tone is null ? null : Palette.TextShadow, thickness);
            context.Pop();
            Fill(context, drawing, paint.Metal, paint.Tone, thickness);
        }
        else
        {
            if (drawing.Tone is not null)
            {
                if (tone is null) context.PushOpacity(ToneOpacity);
                context.DrawGeometry(tone ?? brush, null, drawing.Tone);
                if (tone is null) context.Pop();
            }
            Fill(context, drawing, brush, null, thickness);
        }
        context.Pop();
    }

    private static void Fill(DrawingContext context, Drawing drawing, Brush metal, Brush? tone, double thickness)
    {
        if (drawing.Tone is not null && tone is not null) context.DrawGeometry(tone, null, drawing.Tone);
        if (drawing.Solid is not null) context.DrawGeometry(metal, null, drawing.Solid);
        if (drawing.Line is not null) context.DrawGeometry(null, PenOf(metal, thickness), drawing.Line);
    }

    [ThreadStatic] private static Dictionary<(Brush, double), Pen>? _pens;

    private static Pen PenOf(Brush brush, double thickness)
    {
        _pens ??= new();
        if (_pens.TryGetValue((brush, thickness), out var pen))
            return pen;
        pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        if (brush.IsFrozen)
        {
            pen.Freeze();
            if (_pens.Count > 200)
                _pens.Clear();
            _pens[(brush, thickness)] = pen;
        }
        return pen;
    }

    // ── Shapes that repeat ──────────────────────────────────────────────────

    private static string Circle(double x, double y, double r) => FormattableString.Invariant($"M{x - r} {y} A{r} {r} 0 1 1 {x + r} {y} A{r} {r} 0 1 1 {x - r} {y} Z ");

    private static string Box(double x, double y, double w, double h, double r = 1.5) => FormattableString.Invariant(
        $"M{x + r} {y} H{x + w - r} A{r} {r} 0 0 1 {x + w} {y + r} V{y + h - r} A{r} {r} 0 0 1 {x + w - r} {y + h} H{x + r} A{r} {r} 0 0 1 {x} {y + h - r} V{y + r} A{r} {r} 0 0 1 {x + r} {y} Z ");

    private static readonly string Screen = Box(3, 5, 18, 14);
    private static readonly string Lens = Circle(10.5, 10.5, 6.5) + "M15.3 15.3 L20.3 20.3 ";
    private static readonly string Ring = Circle(12, 12, 8.7);
    private const string Cone = "M4 9.4 H7.4 L12 5.4 V18.6 L7.4 14.6 H4 Z ";
    private const string Sheet = "M7 3.5 H14 L18.5 8 V19 A1.5 1.5 0 0 1 17 20.5 H7 A1.5 1.5 0 0 1 5.5 19 V5 A1.5 1.5 0 0 1 7 3.5 Z ";
    private const string Diamond = "M12 5.2 L18.8 12 L12 18.8 L5.2 12 Z";

    private readonly record struct Data(string? Line, string? Tone = null, string? Solid = null);

    private static readonly Dictionary<IconKind, Data> Paths = new()
    {
        // ── Playing ─────────────────────────────────────────────────────────
        [IconKind.Play] = new(null, null, "M7.5 5.4 C7.5 4.3 8.7 3.7 9.6 4.2 L19.4 10.7 C20.3 11.3 20.3 12.7 19.4 13.3 L9.6 19.8 C8.7 20.3 7.5 19.7 7.5 18.6 Z"),
        [IconKind.Pause] = new(null, null, Box(6.2, 4.4, 4.2, 15.2, 1.1) + Box(13.6, 4.4, 4.2, 15.2, 1.1)),
        [IconKind.Stop] = new(null, null, Box(5.8, 5.8, 12.4, 12.4, 1.6)),
        [IconKind.Record] = new(Ring, null, Circle(12, 12, 5)),
        [IconKind.StepBack] = new("M17.4 6 V18", null, "M13.8 6.9 V17.1 A0.8 0.8 0 0 1 12.5 17.7 L6 12.6 A0.8 0.8 0 0 1 6 11.4 L12.5 6.3 A0.8 0.8 0 0 1 13.8 6.9 Z"),
        [IconKind.StepForward] = new("M6.6 6 V18", null, "M10.2 6.9 V17.1 A0.8 0.8 0 0 0 11.5 17.7 L18 12.6 A0.8 0.8 0 0 0 18 11.4 L11.5 6.3 A0.8 0.8 0 0 0 10.2 6.9 Z"),
        [IconKind.PreviousCut] = new("M9.6 5 V19 M5.6 5 V19", null, "M19.2 7.9 V16.1 A0.8 0.8 0 0 1 17.9 16.7 L12.7 12.6 A0.8 0.8 0 0 1 12.7 11.4 L17.9 7.3 A0.8 0.8 0 0 1 19.2 7.9 Z"),
        [IconKind.NextCut] = new("M14.4 5 V19 M18.4 5 V19", null, "M4.8 7.9 V16.1 A0.8 0.8 0 0 0 6.1 16.7 L11.3 12.6 A0.8 0.8 0 0 0 11.3 11.4 L6.1 7.3 A0.8 0.8 0 0 0 4.8 7.9 Z"),
        [IconKind.GoToStart] = new("M4.8 6 V18", null, "M12.8 7.6 V16.4 L7.2 12 Z M20 7.6 V16.4 L14.4 12 Z"),
        [IconKind.GoToEnd] = new("M19.2 6 V18", null, "M11.2 7.6 V16.4 L16.8 12 Z M4 7.6 V16.4 L9.6 12 Z"),
        [IconKind.Loop] = new("M16.8 3.4 L19.8 6.4 L16.8 9.4 M19.4 6.4 H8.4 A4.2 4.2 0 0 0 4.2 10.6 V12 M7.2 20.6 L4.2 17.6 L7.2 14.6 M4.6 17.6 H15.6 A4.2 4.2 0 0 0 19.8 13.4 V12"),
        [IconKind.MarkIn] = new("M13.4 4.6 H8.4 V19.4 H13.4", "M8.4 4.6 H19.6 V19.4 H8.4 Z"),
        [IconKind.MarkOut] = new("M10.6 4.6 H15.6 V19.4 H10.6", "M4.4 4.6 H15.6 V19.4 H4.4 Z"),
        [IconKind.ClearMarks] = new("M7.8 4.8 H4.2 V19.2 H7.8 M16.2 4.8 H19.8 V19.2 H16.2 M9.5 9.5 L14.5 14.5 M14.5 9.5 L9.5 14.5"),
        [IconKind.Fullscreen] = new("M4 9 V5.5 A1.5 1.5 0 0 1 5.5 4 H9 M15 4 H18.5 A1.5 1.5 0 0 1 20 5.5 V9 M20 15 V18.5 A1.5 1.5 0 0 1 18.5 20 H15 M9 20 H5.5 A1.5 1.5 0 0 1 4 18.5 V15"),
        [IconKind.ExitFullscreen] = new("M9 4 V7.5 A1.5 1.5 0 0 1 7.5 9 H4 M15 4 V7.5 A1.5 1.5 0 0 0 16.5 9 H20 M20 15 H16.5 A1.5 1.5 0 0 0 15 16.5 V20 M4 15 H7.5 A1.5 1.5 0 0 1 9 16.5 V20"),
        [IconKind.Speaker] = new(Cone + "M15 9 A4.4 4.4 0 0 1 15 15 M17.4 6.4 A8 8 0 0 1 17.4 17.6", Cone),
        [IconKind.SpeakerMuted] = new(Cone + "M15.6 9.6 L20.4 14.4 M20.4 9.6 L15.6 14.4", Cone),
        [IconKind.SafeAreas] = new(Screen + "M7 10.4 V8.6 H9.4 M14.6 8.6 H17 V10.4 M17 13.6 V15.4 H14.6 M9.4 15.4 H7 V13.6"),
        [IconKind.FrameGrab] = new("M4.5 7.5 H7.4 L8.9 5 H15.1 L16.6 7.5 H19.5 A1.5 1.5 0 0 1 21 9 V17.5 A1.5 1.5 0 0 1 19.5 19 H4.5 A1.5 1.5 0 0 1 3 17.5 V9 A1.5 1.5 0 0 1 4.5 7.5 Z " + Circle(12, 13, 3.4), Circle(12, 13, 3.4)),

        // ── Panels ──────────────────────────────────────────────────────────
        [IconKind.Media] = new(Box(3.5, 9, 17, 11.5) + "M5.8 6.2 H18.2 M8 3.4 H16", Box(3.5, 9, 17, 11.5), "M10.2 11.9 L15.2 14.75 L10.2 17.6 Z"),
        [IconKind.Rundown] = new(Box(4, 3.5, 16, 17) + "M11.4 8 H16.8 M11.4 12 H16.8 M11.4 16 H14.6", null, Box(6.9, 6.9, 2.2, 2.2, 0.5) + Box(6.9, 10.9, 2.2, 2.2, 0.5) + Box(6.9, 14.9, 2.2, 2.2, 0.5)),
        [IconKind.Graphics] = new(Screen + "M6.4 10.4 H10.4", null, Box(6, 12.8, 9.4, 3.4, 0.6)),
        [IconKind.Captions] = new("M5 4.8 H19 A1.8 1.8 0 0 1 20.8 6.6 V15 A1.8 1.8 0 0 1 19 16.8 H13.4 L10 20.2 V16.8 H5 A1.8 1.8 0 0 1 3.2 15 V6.6 A1.8 1.8 0 0 1 5 4.8 Z M7 9.2 H11.6 M14.4 9.2 H17 M7 12.6 H9.4 M12.2 12.6 H17", "M5 4.8 H19 A1.8 1.8 0 0 1 20.8 6.6 V15 A1.8 1.8 0 0 1 19 16.8 H13.4 L10 20.2 V16.8 H5 A1.8 1.8 0 0 1 3.2 15 V6.6 A1.8 1.8 0 0 1 5 4.8 Z"),
        [IconKind.Voice] = new("M12 3.2 A3.1 3.1 0 0 1 15.1 6.3 V11 A3.1 3.1 0 0 1 8.9 11 V6.3 A3.1 3.1 0 0 1 12 3.2 Z M5.8 11 A6.2 6.2 0 0 0 18.2 11 M12 17.3 V20.6 M8.4 20.6 H15.6", "M12 3.2 A3.1 3.1 0 0 1 15.1 6.3 V11 A3.1 3.1 0 0 1 8.9 11 V6.3 A3.1 3.1 0 0 1 12 3.2 Z"),
        [IconKind.Looks] = new(Circle(9, 12, 6) + Circle(15, 12, 6), "M12 6.8 A6 6 0 0 1 12 17.2 A6 6 0 0 1 12 6.8 Z"),
        [IconKind.Marker] = new("M6 20.8 V3.6 M6 4.4 H18.4 L15.6 8.6 L18.4 12.8 H6", "M6 4.4 H18.4 L15.6 8.6 L18.4 12.8 H6 Z"),
        [IconKind.Preflight] = new("M8.4 5.2 H6.4 A1.5 1.5 0 0 0 4.9 6.7 V19 A1.5 1.5 0 0 0 6.4 20.5 H17.6 A1.5 1.5 0 0 0 19.1 19 V6.7 A1.5 1.5 0 0 0 17.6 5.2 H15.6 " + Box(8.4, 3.4, 7.2, 3.6, 1) + "M8.4 13.4 L11 16 L15.8 10.8", Box(8.4, 3.4, 7.2, 3.6, 1)),

        // ── Editing ─────────────────────────────────────────────────────────
        [IconKind.Select] = new("M6 3.8 L18.6 11.2 L12.8 12.9 L10 18.6 Z", "M6 3.8 L18.6 11.2 L12.8 12.9 L10 18.6 Z"),
        [IconKind.Razor] = new("M3.6 9.2 H5.8 V7.2 H18.2 V9.2 H20.4 V14.8 H18.2 V16.8 H5.8 V14.8 H3.6 Z M8.2 12 H9.4 M11.4 12 H12.6 M14.6 12 H15.8", "M3.6 9.2 H5.8 V7.2 H18.2 V9.2 H20.4 V14.8 H18.2 V16.8 H5.8 V14.8 H3.6 Z"),
        [IconKind.Split] = new("M12 3.6 V20.4 M9 7.4 H4.4 V16.6 H9 M15 7.4 H19.6 V16.6 H15", "M4.4 7.4 H9.4 V16.6 H4.4 Z M14.6 7.4 H19.6 V16.6 H14.6 Z"),
        [IconKind.Magnet] = new("M4.8 4.6 H9 V12.2 A3 3 0 0 0 15 12.2 V4.6 H19.2 V12.2 A7.2 7.2 0 0 1 4.8 12.2 Z M4.8 8.4 H9 M15 8.4 H19.2", null, "M4.8 4.6 H9 V8.4 H4.8 Z M15 4.6 H19.2 V8.4 H15 Z"),
        [IconKind.Link] = new("M10 13.9 A3.9 3.9 0 0 0 15.6 14 L18.6 11 A3.9 3.9 0 0 0 13.1 5.4 L11.4 7 M14 10.1 A3.9 3.9 0 0 0 8.4 10 L5.4 13 A3.9 3.9 0 0 0 10.9 18.6 L12.6 17"),
        [IconKind.Unlink] = new("M13 7.2 L14.6 5.6 A3.5 3.5 0 0 1 19 10.8 L17.2 12.6 M11 16.8 L9.4 18.4 A3.5 3.5 0 0 1 5 13.2 L6.8 11.4 M4.2 7.6 L6.8 8.2 M7.6 4.2 L8.2 6.8 M19.8 16.4 L17.2 15.8 M16.4 19.8 L15.8 17.2"),
        [IconKind.RippleDelete] = new(Box(10, 6.6, 10.6, 10.8) + "M13.2 9.9 L17.4 14.1 M17.4 9.9 L13.2 14.1 M6.2 8.8 L3.2 12 L6.2 15.2 M3.4 12 H7.6", Box(10, 6.6, 10.6, 10.8)),
        [IconKind.CloseGaps] = new("M3.6 5.6 V18.4 M20.4 5.6 V18.4 M6.4 12 H10.6 M8.4 9.6 L10.8 12 L8.4 14.4 M17.6 12 H13.4 M15.6 9.6 L13.2 12 L15.6 14.4"),
        [IconKind.ZoomIn] = new(Lens + "M10.5 8 V13 M8 10.5 H13", Circle(10.5, 10.5, 6.5)),
        [IconKind.ZoomOut] = new(Lens + "M8 10.5 H13", Circle(10.5, 10.5, 6.5)),
        [IconKind.ZoomFit] = new("M3.6 5.6 V18.4 M20.4 5.6 V18.4 M7 12 H17 M9.4 9.4 L6.8 12 L9.4 14.6 M14.6 9.4 L17.2 12 L14.6 14.6"),
        [IconKind.Insert] = new("M3.4 13.8 H8 V19.6 H3.4 Z M16 13.8 H20.6 V19.6 H16 Z M12 4 V18.6 M9 15.6 L12 18.6 L15 15.6", "M3.4 13.8 H8 V19.6 H3.4 Z M16 13.8 H20.6 V19.6 H16 Z"),
        [IconKind.Overwrite] = new("M3.4 13.8 H20.6 V19.6 H3.4 Z M12 3.6 V10.8 M9 7.9 L12 10.9 L15 7.9", null, "M8.2 13.8 H15.8 V19.6 H8.2 Z"),
        [IconKind.Lift] = new("M3.4 13.8 H8 V19.6 H3.4 Z M16 13.8 H20.6 V19.6 H16 Z M12 18.6 V4.2 M9 7.2 L12 4.2 L15 7.2", "M3.4 13.8 H8 V19.6 H3.4 Z M16 13.8 H20.6 V19.6 H16 Z"),
        [IconKind.Extract] = new("M4 13.8 H12 V19.6 H4 Z M12 13.8 H20 V19.6 H12 Z M12 10.8 V3.8 M9 6.8 L12 3.8 L15 6.8", "M4 13.8 H20 V19.6 H4 Z"),
        [IconKind.TrimStart] = new("M12 3.4 V20.6 M9 9.6 L4.4 14.4 M4.4 9.6 L9 14.4", null, "M13.8 7.4 H20.6 V16.6 H13.8 Z"),
        [IconKind.TrimEnd] = new("M12 3.4 V20.6 M19.6 9.6 L15 14.4 M15 9.6 L19.6 14.4", null, "M3.4 7.4 H10.2 V16.6 H3.4 Z"),
        [IconKind.Freeze] = new("M12 3.4 V20.6 M4.6 7.7 L19.4 16.3 M4.6 16.3 L19.4 7.7 M9.6 4.8 L12 6.9 L14.4 4.8 M9.6 19.2 L12 17.1 L14.4 19.2 M4.6 11 L7.6 9.6 L7.2 6.4 M19.4 13 L16.4 14.4 L16.8 17.6 M7.2 17.6 L7.6 14.4 L4.6 13 M16.8 6.4 L16.4 9.6 L19.4 11"),
        [IconKind.Speed] = new("M5.2 17.6 A8.7 8.7 0 1 1 18.8 17.6 M12 13 L16 8.6 M6.4 12.4 H7 M12 6.8 V7.4 M17 12.4 H17.6", null, Circle(12, 13, 1.7)),
        [IconKind.DetachAudio] = new(Box(4, 3.8, 16, 6.4, 1.2) + "M4.6 17 V18.2 M7.6 15.2 V20 M10.6 13.8 V21.2 M13.6 15.6 V19.6 M16.6 14.6 V20.6 M19.6 17 V18.2", Box(4, 3.8, 16, 6.4, 1.2)),
        [IconKind.Transition] = new(Box(3.6, 6, 16.8, 12) + "M4 17.6 L20 6.4", null, "M20.4 6.4 V16.5 A1.5 1.5 0 0 1 18.9 18 H4.2 Z"),
        [IconKind.Duplicate] = new(Box(4, 4, 11.4, 11.4) + "M18.6 8.6 A1.5 1.5 0 0 1 20 10.1 V18.5 A1.5 1.5 0 0 1 18.5 20 H10.1 A1.5 1.5 0 0 1 8.6 18.6 M9.7 7.3 V12.1 M7.3 9.7 H12.1", Box(4, 4, 11.4, 11.4)),
        [IconKind.Follow] = new("M14 4 V20 M3.6 12 H10 M7.6 9.6 L10 12 L7.6 14.4 M17.6 8 H20.4 M17.6 12 H20.4 M17.6 16 H20.4", null, "M11.4 3.4 H16.6 V5.6 L14 8 L11.4 5.6 Z"),

        // ── Tracks ──────────────────────────────────────────────────────────
        [IconKind.Eye] = new("M2.8 12 C5.4 7.5 8.4 5.6 12 5.6 C15.6 5.6 18.6 7.5 21.2 12 C18.6 16.5 15.6 18.4 12 18.4 C8.4 18.4 5.4 16.5 2.8 12 Z", "M2.8 12 C5.4 7.5 8.4 5.6 12 5.6 C15.6 5.6 18.6 7.5 21.2 12 C18.6 16.5 15.6 18.4 12 18.4 C8.4 18.4 5.4 16.5 2.8 12 Z", Circle(12, 12, 2.8)),
        [IconKind.EyeOff] = new("M4.6 4.6 L19.4 19.4 M9.6 5.9 A9.6 9.6 0 0 1 12 5.6 C15.6 5.6 18.6 7.5 21.2 12 A17 17 0 0 1 18.6 15.4 M14.6 18 A9.6 9.6 0 0 1 12 18.4 C8.4 18.4 5.4 16.5 2.8 12 A17 17 0 0 1 5.8 8.2"),
        [IconKind.Lock] = new(Box(5.4, 10.6, 13.2, 9.6) + "M8.4 10.4 V7.4 A3.6 3.6 0 0 1 15.6 7.4 V10.4 M12 14.3 V16.5", Box(5.4, 10.6, 13.2, 9.6)),
        [IconKind.LockOpen] = new(Box(5.4, 10.6, 13.2, 9.6) + "M8.4 10.4 V6.8 A3.6 3.6 0 0 1 15.2 5.2 M12 14.3 V16.5"),
        [IconKind.Solo] = new("M4.6 14.2 V12 A7.4 7.4 0 0 1 19.4 12 V14.2 M4.6 14 H7.8 V19.6 H6.1 A1.5 1.5 0 0 1 4.6 18.1 Z M19.4 14 H16.2 V19.6 H17.9 A1.5 1.5 0 0 0 19.4 18.1 Z", "M4.6 14 H7.8 V19.6 H6.1 A1.5 1.5 0 0 1 4.6 18.1 Z M19.4 14 H16.2 V19.6 H17.9 A1.5 1.5 0 0 0 19.4 18.1 Z"),
        [IconKind.Music] = new("M9.2 17.4 V6 L19 3.8 V15.2 M9.2 9.6 L19 7.4", null, Circle(6.8, 17.4, 2.7) + Circle(16.6, 15.2, 2.7)),
        [IconKind.Ambience] = new("M4.6 20 C6.6 15 9.4 12 13.6 9.8 M6.4 16.4 C3.8 9.6 10 4.2 19.8 4.2 C20 13.6 14.4 19.6 7.2 17.4", "M6.4 16.4 C3.8 9.6 10 4.2 19.8 4.2 C20 13.6 14.4 19.6 7.2 17.4 Z"),
        [IconKind.Soundbite] = new(Circle(9, 8.4, 3.3) + "M3.2 19.6 C3.2 15.8 5.6 14 9 14 C12.4 14 14.8 15.8 14.8 19.6 M15.6 6.2 A4 4 0 0 1 15.6 10.6 M18.2 4.2 A7.4 7.4 0 0 1 18.2 12.6", Circle(9, 8.4, 3.3)),
        [IconKind.Picture] = new(Screen + "M8 5 V19 M16 5 V19 M3.4 9.6 H8 M3.4 14.4 H8 M16 9.6 H20.6 M16 14.4 H20.6", "M8 5 H16 V19 H8 Z"),

        // ── The outline ─────────────────────────────────────────────────────
        [IconKind.RowAdd] = new("M4 5.4 H20 M4 9.6 H20 " + Box(3.6, 13, 10.4, 6.2, 1) + "M18.4 13 V19.2 M15.3 16.1 H21.5", Box(3.6, 13, 10.4, 6.2, 1)),
        [IconKind.RowBlock] = new(Box(3.6, 4, 16.8, 5.6, 1) + "M7.4 13.4 H20 M7.4 17 H20 M7.4 20.6 H15.4 M4 9.6 V20.6", Box(3.6, 4, 16.8, 5.6, 1)),
        [IconKind.RowUp] = new(Box(3.6, 13.4, 16.8, 6.2, 1) + "M12 10.4 V3.6 M8.8 6.8 L12 3.6 L15.2 6.8", Box(3.6, 13.4, 16.8, 6.2, 1)),
        [IconKind.RowDown] = new(Box(3.6, 4.4, 16.8, 6.2, 1) + "M12 13.6 V20.4 M8.8 17.2 L12 20.4 L15.2 17.2", Box(3.6, 4.4, 16.8, 6.2, 1)),
        [IconKind.Columns] = new(Box(3.4, 4.6, 17.2, 14.8, 1.2) + "M9.2 4.8 V19.2 M14.9 4.8 V19.2 M3.6 8.8 H20.4", "M9.2 8.8 H14.9 V19.2 H9.2 Z"),
        [IconKind.Float] = new(Box(3.6, 9, 16.8, 6, 1) + "M4.6 19.4 L19.4 4.6"),
        [IconKind.Outline] = new(Box(3.4, 3.8, 17.2, 16.4, 1.2) + "M8.6 8 V20 M3.6 12 H20.4 M3.6 16 H20.4 M15.8 8 V20", "M3.4 5 A1.2 1.2 0 0 1 4.6 3.8 H19.4 A1.2 1.2 0 0 1 20.6 5 V8 H3.4 Z"),

        // ── Files and general actions ───────────────────────────────────────
        [IconKind.New] = new(Sheet + "M12 11 V17 M9 14 H15", Sheet),
        [IconKind.Open] = new("M3.4 18 V6.4 A1.5 1.5 0 0 1 4.9 4.9 H9.4 L11.4 7.3 H17.4 A1.5 1.5 0 0 1 18.9 8.8 V10.6 M3.6 18.6 L6.4 11.6 A1.5 1.5 0 0 1 7.8 10.6 H20 A1 1 0 0 1 20.9 12 L18.5 18.4 A1.5 1.5 0 0 1 17.1 19.4 H4.4 A0.9 0.9 0 0 1 3.6 18.6 Z", "M3.6 18.6 L6.4 11.6 A1.5 1.5 0 0 1 7.8 10.6 H20 A1 1 0 0 1 20.9 12 L18.5 18.4 A1.5 1.5 0 0 1 17.1 19.4 H4.4 A0.9 0.9 0 0 1 3.6 18.6 Z"),
        [IconKind.Save] = new("M5.5 4 H15.8 L20 8.2 V18.5 A1.5 1.5 0 0 1 18.5 20 H5.5 A1.5 1.5 0 0 1 4 18.5 V5.5 A1.5 1.5 0 0 1 5.5 4 Z M7.6 20 V13.4 H16.4 V20 M8 4.2 V8.4 H14.4 V4.2", "M7.6 13.4 H16.4 V20 H7.6 Z"),
        [IconKind.SaveAs] = new("M11 20 H5.5 A1.5 1.5 0 0 1 4 18.5 V5.5 A1.5 1.5 0 0 1 5.5 4 H15.8 L20 8.2 V10 M7.6 20 V13.4 H11.6 M8 4.2 V8.4 H14.4 V4.2 M13.4 20.4 L14 17.8 L19 12.8 A1.35 1.35 0 0 1 20.9 14.7 L15.9 19.7 Z", "M13.4 20.4 L14 17.8 L19 12.8 A1.35 1.35 0 0 1 20.9 14.7 L15.9 19.7 Z"),
        [IconKind.Export] = new("M12 14.8 V4 M7.8 8.2 L12 4 L16.2 8.2 M4.2 13.6 V18.5 A1.5 1.5 0 0 0 5.7 20 H18.3 A1.5 1.5 0 0 0 19.8 18.5 V13.6"),
        [IconKind.Import] = new("M12 4 V14.8 M7.8 10.6 L12 14.8 L16.2 10.6 M4.2 13.6 V18.5 A1.5 1.5 0 0 0 5.7 20 H18.3 A1.5 1.5 0 0 0 19.8 18.5 V13.6"),
        [IconKind.Folder] = new("M3.4 18 V6.4 A1.5 1.5 0 0 1 4.9 4.9 H9.4 L11.4 7.3 H19.1 A1.5 1.5 0 0 1 20.6 8.8 V18 A1.5 1.5 0 0 1 19.1 19.5 H4.9 A1.5 1.5 0 0 1 3.4 18 Z", "M3.4 18 V10 H20.6 V18 A1.5 1.5 0 0 1 19.1 19.5 H4.9 A1.5 1.5 0 0 1 3.4 18 Z"),
        [IconKind.Package] = new("M12 3.4 L20 7.4 V16.6 L12 20.6 L4 16.6 V7.4 Z M4.2 7.6 L12 11.6 L19.8 7.6 M12 11.6 V20.4 M8 5.5 L16 9.5", "M4 7.4 L12 11.6 V20.6 L4 16.6 Z"),
        [IconKind.Settings] = new("M6 3.6 V8.6 M6 13 V20.4 M12 3.6 V12.6 M12 17 V20.4 M18 3.6 V6.6 M18 11 V20.4 " + Circle(6, 10.8, 2.2) + Circle(12, 14.8, 2.2) + Circle(18, 8.8, 2.2), Circle(6, 10.8, 2.2) + Circle(12, 14.8, 2.2) + Circle(18, 8.8, 2.2)),
        [IconKind.Help] = new(Ring + "M9.4 9.6 A2.6 2.6 0 1 1 13 12 C12.2 12.4 12 12.9 12 13.6", Ring, Circle(12, 16.6, 1.1)),
        [IconKind.Info] = new(Ring + "M10.6 11.4 H12 V16.4 M10.4 16.4 H13.6", Ring, Circle(12, 8, 1.1)),
        [IconKind.Warning] = new("M12 4 L21 19.4 H3 Z M12 10 V13.8", "M12 4 L21 19.4 H3 Z", Circle(12, 16.6, 1.05)),
        [IconKind.Error] = new("M8.4 3.4 H15.6 L20.6 8.4 V15.6 L15.6 20.6 H8.4 L3.4 15.6 V8.4 Z M9.2 9.2 L14.8 14.8 M14.8 9.2 L9.2 14.8", "M8.4 3.4 H15.6 L20.6 8.4 V15.6 L15.6 20.6 H8.4 L3.4 15.6 V8.4 Z"),
        [IconKind.Done] = new(Ring + "M8 12.4 L10.8 15.2 L16 9.4", Ring),
        [IconKind.Check] = new("M4.8 12.6 L9.8 17.6 L19.4 6.8"),
        [IconKind.Close] = new("M6.4 6.4 L17.6 17.6 M17.6 6.4 L6.4 17.6"),
        [IconKind.Minimize] = new("M6 12.6 H18"),
        [IconKind.Maximize] = new(Box(6, 6, 12, 12, 1)),
        [IconKind.Restore] = new(Box(5.4, 8.6, 10, 10, 1) + "M8.8 8.4 V6.4 A1 1 0 0 1 9.8 5.4 H17.6 A1 1 0 0 1 18.6 6.4 V14.2 A1 1 0 0 1 17.6 15.2 H15.6"),
        [IconKind.Menu] = new("M4 7 H20 M4 12 H20 M4 17 H14"),
        [IconKind.ChevronDown] = new("M6.4 9.4 L12 15 L17.6 9.4"),
        [IconKind.ChevronUp] = new("M6.4 14.6 L12 9 L17.6 14.6"),
        [IconKind.ChevronLeft] = new("M14.6 6.4 L9 12 L14.6 17.6"),
        [IconKind.ChevronRight] = new("M9.4 6.4 L15 12 L9.4 17.6"),
        [IconKind.Plus] = new("M12 5 V19 M5 12 H19"),
        [IconKind.Minus] = new("M5 12 H19"),
        [IconKind.More] = new(null, null, Circle(5.6, 12, 1.7) + Circle(12, 12, 1.7) + Circle(18.4, 12, 1.7)),
        [IconKind.Search] = new(Lens),
        [IconKind.Filter] = new("M4 6.6 H20 M7 12 H17 M10 17.4 H14"),
        [IconKind.Trash] = new("M4.4 6.6 H19.6 M9 6.4 V4 H15 V6.4 M6.4 6.8 L7.3 19 A1.4 1.4 0 0 0 8.7 20.4 H15.3 A1.4 1.4 0 0 0 16.7 19 L17.6 6.8 M10.2 10.6 V16.4 M13.8 10.6 V16.4", "M6.4 6.8 L7.3 19 A1.4 1.4 0 0 0 8.7 20.4 H15.3 A1.4 1.4 0 0 0 16.7 19 L17.6 6.8 Z"),
        [IconKind.Copy] = new(Box(8.4, 8.4, 11.6, 11.6) + "M5.4 15.4 A1.5 1.5 0 0 1 4 13.9 V5.5 A1.5 1.5 0 0 1 5.5 4 H13.9 A1.5 1.5 0 0 1 15.4 5.4", Box(8.4, 8.4, 11.6, 11.6)),
        [IconKind.Paste] = new("M8.4 5.2 H6.4 A1.5 1.5 0 0 0 4.9 6.7 V19 A1.5 1.5 0 0 0 6.4 20.5 H17.6 A1.5 1.5 0 0 0 19.1 19 V6.7 A1.5 1.5 0 0 0 17.6 5.2 H15.6 " + Box(8.4, 3.4, 7.2, 3.6, 1) + "M8.4 11.4 H15.6 M8.4 15 H13.4", Box(8.4, 3.4, 7.2, 3.6, 1)),
        [IconKind.Cut] = new(Circle(6.6, 6.8, 2.8) + Circle(6.6, 17.2, 2.8) + "M9 8.3 L20 16.4 M9 15.7 L20 7.6", Circle(6.6, 6.8, 2.8) + Circle(6.6, 17.2, 2.8)),
        [IconKind.Edit] = new("M4.2 19.8 L5.4 15.2 L15.4 5.2 A2.4 2.4 0 0 1 18.8 8.6 L8.8 18.6 Z M13.2 7.4 L16.6 10.8", "M4.2 19.8 L5.4 15.2 L15.4 5.2 A2.4 2.4 0 0 1 18.8 8.6 L8.8 18.6 Z"),
        [IconKind.Undo] = new("M8.4 4.8 L3.8 9.4 L8.4 14 M4.2 9.4 H14.8 A5.1 5.1 0 0 1 14.8 19.6 H9"),
        [IconKind.Redo] = new("M15.6 4.8 L20.2 9.4 L15.6 14 M19.8 9.4 H9.2 A5.1 5.1 0 0 0 9.2 19.6 H15"),
        [IconKind.Refresh] = new("M19.6 5 V9.6 H15 M19.2 9.4 A8 8 0 0 0 4.4 10.4 M4.4 19 V14.4 H9 M4.8 14.6 A8 8 0 0 0 19.6 13.6"),
        [IconKind.Reset] = new("M4.4 4.8 V9.4 H9 M4.8 9.2 A8.2 8.2 0 1 1 3.9 13.4", null, Circle(12, 12, 1.7)),
        [IconKind.Grip] = new(null, null, Circle(9, 6, 1.4) + Circle(15, 6, 1.4) + Circle(9, 12, 1.4) + Circle(15, 12, 1.4) + Circle(9, 18, 1.4) + Circle(15, 18, 1.4)),
        [IconKind.Keyboard] = new(Box(2.8, 6, 18.4, 12) + "M7.6 15 H16.4", null, Box(5.6, 8.6, 1.8, 1.8, 0.4) + Box(9.2, 8.6, 1.8, 1.8, 0.4) + Box(12.8, 8.6, 1.8, 1.8, 0.4) + Box(16.4, 8.6, 1.8, 1.8, 0.4) + Box(7.4, 11.6, 1.8, 1.8, 0.4) + Box(11, 11.6, 1.8, 1.8, 0.4) + Box(14.6, 11.6, 1.8, 1.8, 0.4)),
        [IconKind.Report] = new("M8 9.4 A4 4 0 0 1 16 9.4 V14.6 A4 4 0 0 1 8 14.6 Z M12 10 V18.4 M9.4 6.4 L7.4 4 M14.6 6.4 L16.6 4 M8 10 L4.4 8.2 M8 13 H3.8 M8.4 16 L5 18.4 M16 10 L19.6 8.2 M16 13 H20.2 M15.6 16 L19 18.4", "M8 9.4 A4 4 0 0 1 16 9.4 V14.6 A4 4 0 0 1 8 14.6 Z"),
        [IconKind.History] = new("M4.2 5 V9.4 H8.6 M4.6 9.2 A8.3 8.3 0 1 1 3.8 13 M12 7.8 V12.4 L15.2 14.4"),
        [IconKind.Print] = new("M7 8.6 V3.8 H17 V8.6 M7 16.6 H5.2 A1.5 1.5 0 0 1 3.7 15.1 V10.1 A1.5 1.5 0 0 1 5.2 8.6 H18.8 A1.5 1.5 0 0 1 20.3 10.1 V15.1 A1.5 1.5 0 0 1 18.8 16.6 H17 M7 13.8 H17 V20.2 H7 Z", "M7 13.8 H17 V20.2 H7 Z", Circle(17.2, 11.2, 0.9)),
        [IconKind.Table] = new(Box(3.6, 4.6, 16.8, 14.8) + "M3.8 9.4 H20.2 M3.8 14.4 H20.2 M9.4 9.4 V19.2", "M3.6 9.4 V6.1 A1.5 1.5 0 0 1 5.1 4.6 H18.9 A1.5 1.5 0 0 1 20.4 6.1 V9.4 Z"),

        // ── Picture ─────────────────────────────────────────────────────────
        [IconKind.Eyedropper] = new("M12.4 8 L16 11.6 M13.8 9.4 L6 17.2 L4.2 19.8 L6.8 18 L14.6 10.2 M13 6.4 L14.4 7.8 L16.8 5 A1.9 1.9 0 0 1 19.4 7.6 L16.6 10 L17.8 11.2", null, "M14.4 7.4 L16.8 5 A1.9 1.9 0 0 1 19.4 7.6 L17 10 Z"),
        [IconKind.Palette] = new("M12 3.4 A8.6 8.6 0 1 0 12 20.6 C13.6 20.6 14 19.4 13.4 18.2 C12.6 16.6 13.6 15 15.4 15 H17.6 A3 3 0 0 0 20.6 12 A8.6 8.6 0 0 0 12 3.4 Z", null, Circle(8, 10, 1.35) + Circle(12, 7.4, 1.35) + Circle(16.2, 9.8, 1.35) + Circle(7.8, 14.4, 1.35)),
        [IconKind.Crop] = new("M7 3 V15.5 A1.5 1.5 0 0 0 8.5 17 H21 M3 7 H15.5 A1.5 1.5 0 0 1 17 8.5 V21", "M7 7 H17 V17 H7 Z"),
        [IconKind.Move] = new("M12 3.4 V20.6 M3.4 12 H20.6 M9.6 5.8 L12 3.4 L14.4 5.8 M9.6 18.2 L12 20.6 L14.4 18.2 M5.8 9.6 L3.4 12 L5.8 14.4 M18.2 9.6 L20.6 12 L18.2 14.4"),
        [IconKind.Rotate] = new("M18.8 4.6 V9 H14.4 M18.4 8.8 A7.6 7.6 0 1 0 19.4 14.4"),
        [IconKind.Flip] = new("M12 3.4 V6 M12 8.8 V11 M12 13.4 V15.6 M12 18.2 V20.6 M9 6.6 V17.4 H3.4 Z M15 6.6 V17.4 H20.6 Z", "M15 6.6 V17.4 H20.6 Z"),
        [IconKind.Text] = new("M5 7.4 V5 H19 V7.4 M12 5 V19 M9 19 H15"),
        [IconKind.Image] = new(Screen + "M3.4 16.4 L8.4 11.6 L12 15 L15.2 12.2 L20.6 16.8", "M3.4 16.4 L8.4 11.6 L12 15 L15.2 12.2 L20.8 16.8 V17.5 A1.5 1.5 0 0 1 19.5 19 H4.5 A1.5 1.5 0 0 1 3 17.5 Z", Circle(15.8, 8.8, 1.4)),
        [IconKind.Video] = new(Screen + "M7 5 V19 M17 5 V19 M3.2 9.7 H7 M3.2 14.3 H7 M17 9.7 H20.8 M17 14.3 H20.8", null, "M10.4 9.4 L14.6 12 L10.4 14.6 Z"),
        [IconKind.Audio] = new("M3.6 10.6 V13.4 M6.8 7.6 V16.4 M10 4.6 V19.4 M13.2 8.4 V15.6 M16.4 6 V18 M19.6 10.2 V13.8"),
        [IconKind.Wand] = new("M4.4 19.6 L13.6 10.4 M15.4 3.8 V7.4 M13.6 5.6 H17.2 M19.4 9.6 V12.4 M18 11 H20.8 M8.4 4.8 V7.2 M7.2 6 H9.6", null, "M12.4 9.2 L14.8 11.6 L13 13.4 L10.6 11 Z"),
        [IconKind.Target] = new(Circle(12, 12, 6.6) + "M12 3 V7.6 M12 16.4 V21 M3 12 H7.6 M16.4 12 H21", Circle(12, 12, 6.6), Circle(12, 12, 1.5)),
        [IconKind.Pixelate] = new("M5.4 20.6 C5.4 17.6 8 16.4 12 16.4 C16 16.4 18.6 17.6 18.6 20.6", "M7 3.4 H10.4 V6.8 H7 Z M13.6 3.4 H17 V6.8 H13.6 Z M10.4 6.8 H13.6 V10.2 H10.4 Z M7 10.2 H10.4 V13.6 H7 Z M13.6 10.2 H17 V13.6 H13.6 Z", "M10.4 3.4 H13.6 V6.8 H10.4 Z M7 6.8 H10.4 V10.2 H7 Z M13.6 6.8 H17 V10.2 H13.6 Z M10.4 10.2 H13.6 V13.6 H10.4 Z"),
        [IconKind.ChromaKey] = new("M3.4 8.4 V5.4 A1.5 1.5 0 0 1 4.9 3.9 H7.4 M10.6 3.9 H13.4 M16.6 3.9 H19.1 A1.5 1.5 0 0 1 20.6 5.4 V8.4 M20.6 11.6 V14.4 M3.4 11.6 V14.4 M3.4 17.6 V20.2 M20.6 17.6 V20.2", null, Circle(12, 10, 3.2) + "M5.8 20.6 C5.8 16.6 8.4 14.8 12 14.8 C15.6 14.8 18.2 16.6 18.2 20.6 Z"),
        [IconKind.Compare] = new(Screen + "M12 3 V21", "M12 5 H19.5 A1.5 1.5 0 0 1 21 6.5 V17.5 A1.5 1.5 0 0 1 19.5 19 H12 Z"),
        [IconKind.Keyframe] = new(null, null, Diamond),
        [IconKind.KeyframeAdd] = new("M10 5.6 L16.4 12 L10 18.4 L3.6 12 Z M18.6 4 V9 M16.1 6.5 H21.1", "M10 5.6 L16.4 12 L10 18.4 L3.6 12 Z"),
        [IconKind.KeyframePrevious] = new("M8.6 7 L3.6 12 L8.6 17", null, "M15 6.6 L20.4 12 L15 17.4 L9.6 12 Z"),
        [IconKind.KeyframeNext] = new("M15.4 7 L20.4 12 L15.4 17", null, "M9 6.6 L14.4 12 L9 17.4 L3.6 12 Z"),
        [IconKind.Sun] = new(Circle(12, 12, 3.8) + "M12 3 V5 M12 19 V21 M3 12 H5 M19 12 H21 M5.6 5.6 L7 7 M17 17 L18.4 18.4 M18.4 5.6 L17 7 M7 17 L5.6 18.4", Circle(12, 12, 3.8)),
        [IconKind.Droplet] = new("M12 3.4 C15.4 7.4 18 10.4 18 14 A6 6 0 0 1 6 14 C6 10.4 8.6 7.4 12 3.4 Z", "M12 3.4 C15.4 7.4 18 10.4 18 14 A6 6 0 0 1 12 20 Z"),

        // ── Drawing titles ──────────────────────────────────────────────────
        [IconKind.AlignLeft] = new("M4 3.4 V20.6 " + Box(7, 6.2, 12.6, 4.2, 1) + Box(7, 13.6, 7.6, 4.2, 1), Box(7, 6.2, 12.6, 4.2, 1) + Box(7, 13.6, 7.6, 4.2, 1)),
        [IconKind.AlignCenter] = new("M12 3.4 V6.2 M12 10.4 V13.6 M12 17.8 V20.6 " + Box(4.6, 6.2, 14.8, 4.2, 1) + Box(7.6, 13.6, 8.8, 4.2, 1), Box(4.6, 6.2, 14.8, 4.2, 1) + Box(7.6, 13.6, 8.8, 4.2, 1)),
        [IconKind.AlignRight] = new("M20 3.4 V20.6 " + Box(4.4, 6.2, 12.6, 4.2, 1) + Box(9.4, 13.6, 7.6, 4.2, 1), Box(4.4, 6.2, 12.6, 4.2, 1) + Box(9.4, 13.6, 7.6, 4.2, 1)),
        [IconKind.AlignTop] = new("M3.4 4 H20.6 " + Box(6.2, 7, 4.2, 12.6, 1) + Box(13.6, 7, 4.2, 7.6, 1), Box(6.2, 7, 4.2, 12.6, 1) + Box(13.6, 7, 4.2, 7.6, 1)),
        [IconKind.AlignMiddle] = new("M3.4 12 H6.2 M10.4 12 H13.6 M17.8 12 H20.6 " + Box(6.2, 4.6, 4.2, 14.8, 1) + Box(13.6, 7.6, 4.2, 8.8, 1), Box(6.2, 4.6, 4.2, 14.8, 1) + Box(13.6, 7.6, 4.2, 8.8, 1)),
        [IconKind.AlignBottom] = new("M3.4 20 H20.6 " + Box(6.2, 4.4, 4.2, 12.6, 1) + Box(13.6, 9.4, 4.2, 7.6, 1), Box(6.2, 4.4, 4.2, 12.6, 1) + Box(13.6, 9.4, 4.2, 7.6, 1)),
        [IconKind.SpreadAcross] = new("M4 3.4 V20.6 M20 3.4 V20.6 " + Box(9.2, 6.4, 5.6, 11.2, 1), Box(9.2, 6.4, 5.6, 11.2, 1)),
        [IconKind.SpreadDown] = new("M3.4 4 H20.6 M3.4 20 H20.6 " + Box(6.4, 9.2, 11.2, 5.6, 1), Box(6.4, 9.2, 11.2, 5.6, 1)),
        [IconKind.BringForward] = new("M6.6 15.4 H5.5 A1.5 1.5 0 0 1 4 13.9 V5.5 A1.5 1.5 0 0 1 5.5 4 H13.9 A1.5 1.5 0 0 1 15.4 5.5 V6.6", null, Box(8.6, 8.6, 11.4, 11.4)),
        [IconKind.SendBackward] = new(Box(9.4, 9.4, 10.6, 10.6), null, "M4 5.5 A1.5 1.5 0 0 1 5.5 4 H13.9 A1.5 1.5 0 0 1 15.4 5.5 V7 H8.5 A1.5 1.5 0 0 0 7 8.5 V15.4 H5.5 A1.5 1.5 0 0 1 4 13.9 Z"),
        [IconKind.Bold] = new("M7.4 4.8 H12.9 A3.5 3.5 0 0 1 12.9 11.8 H7.4 Z M7.4 11.8 H13.6 A3.7 3.7 0 0 1 13.6 19.2 H7.4 Z", "M7.4 4.8 H12.9 A3.5 3.5 0 0 1 12.9 11.8 H7.4 Z M7.4 11.8 H13.6 A3.7 3.7 0 0 1 13.6 19.2 H7.4 Z"),
        [IconKind.Italic] = new("M10 4.8 H17 M7 19.2 H14 M13.8 4.8 L10.2 19.2"),
        [IconKind.TextLeft] = new("M4 6 H20 M4 10 H14 M4 14 H18 M4 18 H11"),
        [IconKind.TextCenter] = new("M4 6 H20 M7 10 H17 M5 14 H19 M8.4 18 H15.6"),
        [IconKind.TextRight] = new("M4 6 H20 M10 10 H20 M6 14 H20 M13 18 H20"),
        [IconKind.Rectangle] = new(Box(3.6, 6, 16.8, 12), Box(3.6, 6, 16.8, 12)),
        [IconKind.Ellipse] = new("M3.6 12 A8.4 6.4 0 1 1 20.4 12 A8.4 6.4 0 1 1 3.6 12 Z", "M3.6 12 A8.4 6.4 0 1 1 20.4 12 A8.4 6.4 0 1 1 3.6 12 Z"),
        [IconKind.Line] = new("M6.6 17.4 L17.4 6.6", null, Circle(5.2, 18.8, 1.9) + Circle(18.8, 5.2, 1.9)),

        // ── Journalism ──────────────────────────────────────────────────────
        [IconKind.Clock] = new(Ring + "M12 7 V12.2 L15.6 14.4", Ring),
        [IconKind.Calendar] = new(Box(3.8, 5.4, 16.4, 15) + "M4 10 H20 M8 3.4 V7 M16 3.4 V7", "M3.8 10 V6.9 A1.5 1.5 0 0 1 5.3 5.4 H18.7 A1.5 1.5 0 0 1 20.2 6.9 V10 Z", Box(12.8, 13.2, 3.8, 3.8, 0.6)),
        [IconKind.Person] = new(Circle(12, 8, 3.9) + "M4.6 20.4 C4.6 16.2 7.6 14.4 12 14.4 C16.4 14.4 19.4 16.2 19.4 20.4", Circle(12, 8, 3.9)),
        [IconKind.Shield] = new("M12 3.4 L19.4 6 V11.6 C19.4 16 16.4 19 12 20.8 C7.6 19 4.6 16 4.6 11.6 V6 Z M8.6 11.8 L11.2 14.4 L15.6 9.6", "M12 3.4 L19.4 6 V11.6 C19.4 16 16.4 19 12 20.8 C7.6 19 4.6 16 4.6 11.6 V6 Z"),
        [IconKind.Rights] = new(Ring + "M15 9.8 A3.8 3.8 0 1 0 15 14.2"),
        [IconKind.Embargo] = new("M6 3.6 H18 M6 20.4 H18 M7.4 3.8 V7 C7.4 9.6 10.8 10.6 10.8 12 C10.8 13.4 7.4 14.4 7.4 17 V20.2 M16.6 3.8 V7 C16.6 9.6 13.2 10.6 13.2 12 C13.2 13.4 16.6 14.4 16.6 17 V20.2", null, "M9 19 C9 16.6 10.6 16 12 15 C13.4 16 15 16.6 15 19 Z M9.4 7.4 H14.6 C14 8.8 12.8 9.4 12 10.2 C11.2 9.4 10 8.8 9.4 7.4 Z"),
        [IconKind.Location] = new("M12 20.8 C8 16.6 5.4 13.4 5.4 9.8 A6.6 6.6 0 0 1 18.6 9.8 C18.6 13.4 16 16.6 12 20.8 Z", "M12 20.8 C8 16.6 5.4 13.4 5.4 9.8 A6.6 6.6 0 0 1 18.6 9.8 C18.6 13.4 16 16.6 12 20.8 Z", Circle(12, 9.8, 2.3)),
        [IconKind.Quote] = new(null, null, "M4 13 C4 9 5.8 6.6 9.4 5.6 L10 7.4 C8.2 8.2 7.4 9.2 7.4 10.6 H10.4 V17.4 H4 Z M13.4 13 C13.4 9 15.2 6.6 18.8 5.6 L19.4 7.4 C17.6 8.2 16.8 9.2 16.8 10.6 H19.8 V17.4 H13.4 Z"),
        [IconKind.Figure] = new("M18.4 5.4 L5.6 18.6 " + Circle(7.4, 7.6, 2.9) + Circle(16.6, 16.4, 2.9), Circle(7.4, 7.6, 2.9) + Circle(16.6, 16.4, 2.9)),
        [IconKind.BulletList] = new("M9.6 6.6 H20 M9.6 12 H20 M9.6 17.4 H16.4", null, Circle(5.2, 6.6, 1.5) + Circle(5.2, 12, 1.5) + Circle(5.2, 17.4, 1.5)),
        [IconKind.Ticker] = new(Screen + "M15.4 16.6 L17.4 15 L15.4 13.4", "M3 11.6 H21 V17.5 A1.5 1.5 0 0 1 19.5 19 H4.5 A1.5 1.5 0 0 1 3 17.5 Z", "M5.6 14.2 H8.4 V15.8 H5.6 Z M9.8 14.2 H13.4 V15.8 H9.8 Z"),
        [IconKind.Headline] = new(Screen, null, "M5.6 7.8 H18.4 V10.2 H5.6 Z M5.6 11.8 H14.6 V14.2 H5.6 Z"),
        [IconKind.LowerThird] = new(Screen + "M8.4 16 H14", null, "M5.4 10.8 H6.8 V16.8 H5.4 Z M8 11.2 H16.6 V13.8 H8 Z"),
        [IconKind.Tag] = new("M4 4.8 H11.6 L20.2 13.4 A1.4 1.4 0 0 1 20.2 15.4 L15 20.6 A1.4 1.4 0 0 1 13 20.6 L4 11.8 Z", "M4 4.8 H11.6 L20.2 13.4 A1.4 1.4 0 0 1 20.2 15.4 L15 20.6 A1.4 1.4 0 0 1 13 20.6 L4 11.8 Z", Circle(8.2, 8.8, 1.4)),
        [IconKind.Title] = new(Screen + "M8 9.6 V8.4 H16 V9.6 M12 8.4 V15.6 M10.4 15.6 H13.6"),
        [IconKind.Credits] = new(Screen + "M9 8.6 H15 M7 12 H17 M9.6 15.4 H14.4"),
        [IconKind.Logo] = new(Screen, null, "M16.4 7.2 L17.2 8.9 L19 9.1 L17.7 10.4 L18 12.2 L16.4 11.3 L14.8 12.2 L15.1 10.4 L13.8 9.1 L15.6 8.9 Z"),
        [IconKind.SourceCredit] = new(Screen + "M13.2 15.6 H18 M9.6 13.4 A2 2 0 1 0 9.6 16.2"),
        [IconKind.Teleprompter] = new(Box(3.6, 3.6, 16.8, 11.2) + "M12 14.8 V20.4 M8.2 20.4 H15.8 M9.6 7 H14.4 M7.6 9.6 H16.4", Box(3.6, 3.6, 16.8, 11.2), "M6 11.6 L7.6 12.4 L6 13.2 Z"),
        [IconKind.Camera] = new(Box(3, 6.8, 12, 10.4) + "M15 10.6 L20.8 7.4 V16.6 L15 13.4", Box(3, 6.8, 12, 10.4), Circle(6.4, 10, 1.15)),
        [IconKind.Verify] = new(Lens + "M7.8 10.6 L9.8 12.6 L13.4 8.6", Circle(10.5, 10.5, 6.5)),
        [IconKind.Fingerprint] = new("M6 17.6 C7 15.6 7.2 14 7.2 12 A4.8 4.8 0 0 1 16.8 12 C16.8 13.4 16.8 14.6 16.4 16.2 M9.4 20 C10.8 17.4 10.8 14.6 10.8 12 A1.2 1.2 0 0 1 13.2 12 C13.2 15 13 17.8 11.8 20.6 M4.2 14 C4.6 9.6 4 6.6 8.2 4.6 M11 3.6 C17 3.2 20.4 7 20.2 13.4 M15.4 19.6 C15.8 18.6 16 18 16.2 17.4"),

        // ── Deliveries ──────────────────────────────────────────────────────
        [IconKind.Television] = new(Box(3, 6.4, 18, 11.8) + "M8.4 21 H15.6 M8.4 3 L12 6.2 L15.6 3", Box(3, 6.4, 18, 11.8)),
        [IconKind.Globe] = new(Ring + "M3.4 12 H20.6 M12 3.4 C8.4 6.4 8.4 17.6 12 20.6 C15.6 17.6 15.6 6.4 12 3.4", "M12 3.4 C8.4 6.4 8.4 17.6 12 20.6 C15.6 17.6 15.6 6.4 12 3.4 Z"),
        [IconKind.Phone] = new(Box(7, 2.8, 10, 18.4, 2) + "M10.8 18.4 H13.2", Box(7, 2.8, 10, 18.4, 2)),
        [IconKind.SquareFrame] = new(Box(4.4, 4.4, 15.2, 15.2, 2) + "M8.4 14.8 L11 11.8 L13 13.8 L14.6 12.2 L16 13.6", Box(4.4, 4.4, 15.2, 15.2, 2)),
        [IconKind.Antenna] = new("M12 11.4 V20.6 M8.6 20.6 H15.4 M8.8 12.8 A4.4 4.4 0 0 1 8.8 6.6 M15.2 12.8 A4.4 4.4 0 0 0 15.2 6.6 M6 15.6 A8.6 8.6 0 0 1 6 3.8 M18 15.6 A8.6 8.6 0 0 0 18 3.8", null, Circle(12, 9.7, 1.8)),
        [IconKind.Archive] = new(Box(3.4, 4.2, 17.2, 4.8, 1) + "M4.8 9 V18.4 A1.5 1.5 0 0 0 6.3 19.9 H17.7 A1.5 1.5 0 0 0 19.2 18.4 V9 M9.6 12.8 H14.4", Box(3.4, 4.2, 17.2, 4.8, 1)),
        [IconKind.Chat] = new("M12 4 C17 4 20.6 7 20.6 11 C20.6 15 17 18 12 18 C11 18 10 17.9 9.2 17.7 L4.8 20 L5.8 16 C4.2 14.8 3.4 13 3.4 11 C3.4 7 7 4 12 4 Z", "M12 4 C17 4 20.6 7 20.6 11 C20.6 15 17 18 12 18 C11 18 10 17.9 9.2 17.7 L4.8 20 L5.8 16 C4.2 14.8 3.4 13 3.4 11 C3.4 7 7 4 12 4 Z", Circle(8.4, 11, 1.1) + Circle(12, 11, 1.1) + Circle(15.6, 11, 1.1)),
        [IconKind.Chip] = new(Box(6.4, 6.4, 11.2, 11.2) + "M9.6 3.4 V6.2 M14.4 3.4 V6.2 M9.6 17.8 V20.6 M14.4 17.8 V20.6 M3.4 9.6 H6.2 M3.4 14.4 H6.2 M17.8 9.6 H20.6 M17.8 14.4 H20.6", null, Box(9.6, 9.6, 4.8, 4.8, 0.8)),
        [IconKind.Film] = new(Box(5, 3.4, 14, 17.2) + "M8.6 3.6 V20.4 M15.4 3.6 V20.4 M8.6 12 H15.4 M5.2 7.6 H8.4 M5.2 12 H8.4 M5.2 16.4 H8.4 M15.6 7.6 H18.8 M15.6 12 H18.8 M15.6 16.4 H18.8", "M8.6 3.4 H15.4 V20.6 H8.6 Z"),
    };
}
