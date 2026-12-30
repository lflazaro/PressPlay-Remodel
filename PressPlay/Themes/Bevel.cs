using System.Windows;
using System.Windows.Media;

namespace PressPlay.Themes;

/// <summary>How a piece is painted: its body, the dark line around it and the light on its inner edge.</summary>
public sealed record Face(Brush Body, Brush Outline, Pen Edge);

/// <summary>
/// The relief of the program. The light comes from above: what is raised has it on its upper edge, what is sunken has a
/// shadow there and the light on the plate below it.
/// </summary>
public static class Bevel
{
    // ── Faces ───────────────────────────────────────────────────────────────

    public static readonly Face Button = Gloss("#838892", "#6A6F78", "#5B5F67", "#4E5259", "#15161A", 0.42);
    public static readonly Face ButtonHot = Gloss("#A0A5B0", "#868B96", "#747984", "#666B75", "#15161A", 0.55);
    public static readonly Face Accent = Gloss("#C39BFA", "#A062F3", "#8439E0", "#A05EF5", "#260B52", 0.6);
    public static readonly Face AccentHot = Gloss("#D6B8FF", "#B27BFA", "#9549EE", "#B47CFF", "#260B52", 0.75);
    public static readonly Face Record = Gloss("#FFA597", "#EF5A4B", "#CE2A1C", "#EC5443", "#450803", 0.55);
    public static readonly Face RecordHot = Gloss("#FFC0B5", "#F87668", "#DF3A2B", "#FA6E5E", "#450803", 0.7);

    /// <summary>Of a chosen row or menu entry.</summary>
    public static readonly Face Chosen = Gloss("#A47BE6", "#8353D2", "#7240C2", "#8250D4", "#2A1452", 0.4);
    public static readonly Face Hovered = Plain("#686D76", "#565A62", "#2B2D31", 0.28);

    public static readonly Face Card = Plain("#55585F", "#474A50", "#202125", 0.24);
    /// <summary>Of a card that has been chosen.</summary>
    public static readonly Face CardOn = Plain("#7B57BE", "#5B3C97", "#1D0E38", 0.34);
    public static readonly Face Chip = Plain("#6C717A", "#575B63", "#1B1C1F", 0.34);

    public static readonly Brush Panel = Down("#4A4D53", "#3A3C41");
    public static readonly Brush Header = Down(("#6B6F78", 0), ("#575B62", 0.5), ("#4B4E55", 0.5), ("#43464C", 1));
    public static readonly Brush Bar = Down(("#5C6068", 0), ("#4C5057", 0.5), ("#42454B", 0.5), ("#393B41", 1));
    public static readonly Brush Title = Down(("#767B85", 0), ("#555960", 0.5), ("#43464C", 0.5), ("#33353A", 1));
    public static readonly Brush TitleAsleep = Down("#4C4F55", "#36383D");
    public static readonly Brush Rail = Across("#3A3C41", "#4B4E55");
    public static readonly Brush Status = Down("#46494F", "#2C2E32");
    public static readonly Brush Section = Down("#5D6169", "#494C52");
    public static readonly Brush Well = Down("#1A1B1E", "#232528");
    public static readonly Brush Sunken = Down("#17181A", "#27292D");
    public static readonly Brush Popup = Down("#404349", "#303237");
    public static readonly Brush SplashBody = Down(("#5F636C", 0), ("#3B3D42", 0.55), ("#26272B", 1));
    public static readonly Brush Tip = Down("#FFFFFF", "#D5D8E2");
    public static readonly Brush Glass = Down("#081110", "#15211F");

    /// <summary>The two edges of a frame: light above and shadow below, or the other way round.</summary>
    public static readonly Brush RaisedFrame = Down("#40FFFFFF", "#90000000");
    public static readonly Brush SunkenFrame = Down("#D0000000", "#30FFFFFF");

    /// <summary>What shines on glass and on lacquer.</summary>
    public static readonly Brush Shine = Down(("#34FFFFFF", 0), ("#12FFFFFF", 0.48), ("#00FFFFFF", 0.5), ("#00FFFFFF", 1));
    private static readonly Brush DownFill = Down("#313338", "#474A51");
    private static readonly Brush LitFill = Down("#2B1650", "#6431AE");
    private static readonly Brush LitGlow = Glow("#C8C08CFF");
    private static readonly Brush ShadowFill = Down("#8C000000", "#00000000");
    private static readonly Brush StripLight = Palette.Make("#48FFFFFF");
    private static readonly Pen LitEdge = Line("#66CFA6FF", "#30FFFFFF");
    private static readonly Pen PanelEdge = Line("#3CFFFFFF", "#08FFFFFF");
    private static readonly Pen FocusEdge = Line("#FFB785FF", "#FF9A5CF5");
    private static readonly Pen HotEdge = Line("#FF6F747E", "#FF83888F");

    // ── Making them ─────────────────────────────────────────────────────────

    public static Brush Down(string top, string bottom) => Down((top, 0), (bottom, 1));

    public static Brush Down(params (string Color, double At)[] stops) => Gradient(new Point(0, 0), new Point(0, 1), stops.Select(s => ((Color)ColorConverter.ConvertFromString(s.Color), s.At)).ToArray());

    public static Brush Down(Color top, Color bottom) => Gradient(new Point(0, 0), new Point(0, 1), (top, 0), (bottom, 1));

    private static Brush Across(string left, string right) => Gradient(new Point(0, 0), new Point(1, 0), ((Color)ColorConverter.ConvertFromString(left), 0), ((Color)ColorConverter.ConvertFromString(right), 1));

    private static Brush Gradient(Point from, Point to, params (Color Color, double At)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = from, EndPoint = to };
        foreach (var (color, at) in stops) brush.GradientStops.Add(new GradientStop(color, at));
        brush.Freeze();
        return brush;
    }

    private static Brush Glow(string color)
    {
        var light = (Color)ColorConverter.ConvertFromString(color);
        var brush = new RadialGradientBrush(light, Color.FromArgb(0, light.R, light.G, light.B)) { Center = new Point(0.5, 1.1), GradientOrigin = new Point(0.5, 1.1), RadiusX = 0.75, RadiusY = 0.85 };
        brush.Freeze();
        return brush;
    }

    private static Pen Line(string top, string bottom)
    {
        var pen = new Pen(Down(top, bottom), 1);
        pen.Freeze();
        return pen;
    }

    private static Pen Light(double amount) => Line($"#{(int)(amount * 255):X2}FFFFFF", $"#{(int)(amount * 60):X2}FFFFFF");

    private static Face Gloss(string a, string b, string c, string d, string outline, double light) => new(Down((a, 0), (b, 0.5), (c, 0.5), (d, 1)), Palette.Make(outline), Light(light));

    private static Face Plain(string top, string bottom, string outline, double light) => new(Down(top, bottom), Palette.Make(outline), Light(light));

    private static readonly Dictionary<Color, Face> Tinted = new();

    /// <summary>A lacquered piece of any colour, such as a clip on the timeline.</summary>
    public static Face Of(Color color)
    {
        lock (Tinted)
        {
            if (Tinted.TryGetValue(color, out var face))
                return face;
            var body = Gradient(new Point(0, 0), new Point(0, 1), (Palette.Lighter(color, 0.36), 0), (Palette.Lighter(color, 0.08), 0.5), (Palette.Darker(color, 0.1), 0.5), (Palette.Darker(color, 0.02), 1));
            face = new Face(body, Palette.Make(Palette.Darker(color, 0.78)), Light(0.45));
            if (Tinted.Count > 200) Tinted.Clear();
            return Tinted[color] = face;
        }
    }

    // ── Painting ────────────────────────────────────────────────────────────

    /// <summary>One line of the screen, whatever its scale.</summary>
    public static double Pixel(Visual visual)
    {
        double scale = VisualTreeHelper.GetDpi(visual).DpiScaleX;
        return Math.Max(1, Math.Round(scale)) / scale;
    }

    public static Rect Inset(Rect r, double by) => new(r.X + by, r.Y + by, Math.Max(0, r.Width - 2 * by), Math.Max(0, r.Height - 2 * by));

    private static CornerRadius Inset(CornerRadius c, double by) => new(Math.Max(0, c.TopLeft - by), Math.Max(0, c.TopRight - by), Math.Max(0, c.BottomRight - by), Math.Max(0, c.BottomLeft - by));

    public static void Shape(DrawingContext context, Brush? brush, Pen? pen, Rect r, CornerRadius c)
    {
        if (r.Width <= 0 || r.Height <= 0)
            return;
        if (c.TopLeft == c.TopRight && c.TopLeft == c.BottomLeft && c.TopLeft == c.BottomRight)
        {
            context.DrawRoundedRectangle(brush, pen, r, c.TopLeft, c.TopLeft);
            return;
        }
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(r.Left + c.TopLeft, r.Top), true, true);
            g.LineTo(new Point(r.Right - c.TopRight, r.Top), true, false);
            g.ArcTo(new Point(r.Right, r.Top + c.TopRight), new Size(c.TopRight, c.TopRight), 0, false, SweepDirection.Clockwise, true, false);
            g.LineTo(new Point(r.Right, r.Bottom - c.BottomRight), true, false);
            g.ArcTo(new Point(r.Right - c.BottomRight, r.Bottom), new Size(c.BottomRight, c.BottomRight), 0, false, SweepDirection.Clockwise, true, false);
            g.LineTo(new Point(r.Left + c.BottomLeft, r.Bottom), true, false);
            g.ArcTo(new Point(r.Left, r.Bottom - c.BottomLeft), new Size(c.BottomLeft, c.BottomLeft), 0, false, SweepDirection.Clockwise, true, false);
            g.LineTo(new Point(r.Left, r.Top + c.TopLeft), true, false);
            g.ArcTo(new Point(r.Left + c.TopLeft, r.Top), new Size(c.TopLeft, c.TopLeft), 0, false, SweepDirection.Clockwise, true, false);
        }
        shape.Freeze();
        context.DrawGeometry(brush, pen, shape);
    }

    /// <summary>Something that sticks out of the plate. Its last line is the light under it.</summary>
    public static void Raised(DrawingContext context, Rect r, CornerRadius corner, Face face, double px, bool isEtched = true)
    {
        if (isEtched)
        {
            Shape(context, Palette.Etch, null, r, corner);
            r.Height = Math.Max(0, r.Height - px);
        }
        Shape(context, face.Outline, null, r, corner);
        Shape(context, face.Body, null, Inset(r, px), Inset(corner, px));
        if (r.Width > 5 && r.Height > 5)
            Shape(context, null, face.Edge, Inset(r, 1.5 * px), Inset(corner, 1.5 * px));
    }

    /// <summary>A hole in the plate.</summary>
    public static void Hollow(DrawingContext context, Rect r, CornerRadius corner, Brush body, double px, double depth = 5)
    {
        Shape(context, Palette.Etch, null, r, corner);
        r.Height = Math.Max(0, r.Height - px);
        Shape(context, Palette.LineStrong, null, r, corner);
        var inside = Inset(r, px);
        Shape(context, body, null, inside, Inset(corner, px));
        Shape(context, ShadowFill, null, new Rect(inside.X, inside.Y, inside.Width, Math.Min(depth, inside.Height)), new CornerRadius(Math.Max(0, corner.TopLeft - px), Math.Max(0, corner.TopRight - px), 0, 0));
    }

    /// <summary>A button being held down.</summary>
    public static void Down(DrawingContext context, Rect r, CornerRadius corner, double px) => Hollow(context, r, corner, DownFill, px, 6);

    /// <summary>A button that is on, with a lamp inside.</summary>
    public static void Lit(DrawingContext context, Rect r, CornerRadius corner, double px)
    {
        Hollow(context, r, corner, LitFill, px, 6);
        r.Height = Math.Max(0, r.Height - px);
        Shape(context, LitGlow, null, Inset(r, px), Inset(corner, px));
        Shape(context, null, LitEdge, Inset(r, 1.5 * px), Inset(corner, 1.5 * px));
    }

    public static void Field(DrawingContext context, Rect r, CornerRadius corner, double px, bool isHot, bool isFocused)
    {
        Hollow(context, r, corner, Sunken, px, 4);
        r.Height = Math.Max(0, r.Height - px);
        if (isFocused) Shape(context, null, FocusEdge, Inset(r, 0.5 * px), Inset(corner, 0.5 * px));
        else if (isHot) Shape(context, null, HotEdge, Inset(r, 0.5 * px), Inset(corner, 0.5 * px));
    }

    /// <summary>One of the big plates that the window is made of.</summary>
    public static void Plate(DrawingContext context, Rect r, CornerRadius corner, Brush body, double px)
    {
        Shape(context, Palette.LineStrong, null, r, corner);
        Shape(context, body, null, Inset(r, px), Inset(corner, px));
        Shape(context, null, PanelEdge, Inset(r, 1.5 * px), Inset(corner, 1.5 * px));
    }

    /// <summary>A strip across a plate, with the light above and a cut below.</summary>
    public static void Strip(DrawingContext context, Rect r, CornerRadius corner, Brush body, double px)
    {
        Shape(context, body, null, r, corner);
        context.DrawRectangle(StripLight, null, new Rect(r.X + corner.TopLeft, r.Y, Math.Max(0, r.Width - corner.TopLeft - corner.TopRight), px));
        if (corner.BottomLeft == 0)
            context.DrawRectangle(Palette.LineStrong, null, new Rect(r.X, r.Bottom - px, r.Width, px));
    }

    /// <summary>A cut that separates two groups.</summary>
    public static void Groove(DrawingContext context, Point from, double length, bool isVertical, double px)
    {
        context.DrawRectangle(Palette.LineStrong, null, isVertical ? new Rect(from.X, from.Y, px, length) : new Rect(from.X, from.Y, length, px));
        context.DrawRectangle(Palette.Etch, null, isVertical ? new Rect(from.X + px, from.Y, px, length) : new Rect(from.X, from.Y + px, length, px));
    }

    /// <summary>The ridges that say something can be taken and moved.</summary>
    public static void Ridges(DrawingContext context, Point center, int count, double length, bool isVertical, double px)
    {
        for (int i = 0; i < count; i++)
        {
            double at = (i - (count - 1) / 2.0) * 3 * px;
            var from = isVertical ? new Point(Math.Round(center.X + at), Math.Round(center.Y - length / 2)) : new Point(Math.Round(center.X - length / 2), Math.Round(center.Y + at));
            Groove(context, from, length, isVertical, px);
        }
    }

    /// <summary>The metal knob of a slider or a switch.</summary>
    public static void Knob(DrawingContext context, Point center, double radius, bool isHot, double px)
    {
        context.DrawEllipse(Palette.TextShadow, null, new Point(center.X, center.Y + px), radius, radius);
        context.DrawEllipse(Palette.LineStrong, null, center, radius, radius);
        context.DrawEllipse(isHot ? KnobHot : KnobFace, null, center, radius - px, radius - px);
        context.DrawEllipse(null, KnobEdge, center, radius - 1.5 * px, radius - 1.5 * px);
    }

    /// <summary>A small lamp in its ring. Without a colour it is off.</summary>
    public static void Lamp(DrawingContext context, Point center, double radius, Color? color, double px)
    {
        context.DrawEllipse(Palette.Etch, null, new Point(center.X, center.Y + px), radius + px, radius + px);
        context.DrawEllipse(Palette.LineStrong, null, center, radius + px, radius + px);
        if (color is not { } light)
        {
            context.DrawEllipse(LampOff, null, center, radius, radius);
            context.DrawEllipse(ShineOff, null, new Point(center.X, center.Y - radius * 0.4), radius * 0.55, radius * 0.35);
            return;
        }
        Brush brush;
        lock (Lamps)
            if (!Lamps.TryGetValue(light, out brush!))
            {
                var glow = new RadialGradientBrush { Center = new Point(0.5, 0.62), GradientOrigin = new Point(0.5, 0.7), RadiusX = 0.62, RadiusY = 0.62 };
                glow.GradientStops.Add(new GradientStop(Palette.Lighter(light, 0.62), 0));
                glow.GradientStops.Add(new GradientStop(light, 0.5));
                glow.GradientStops.Add(new GradientStop(Palette.Darker(light, 0.42), 1));
                glow.Freeze();
                Lamps[light] = brush = glow;
            }
        context.DrawEllipse(brush, null, center, radius, radius);
        context.DrawEllipse(ShineOn, null, new Point(center.X, center.Y - radius * 0.42), radius * 0.6, radius * 0.36);
    }

    private static readonly Dictionary<Color, Brush> Lamps = new();
    private static readonly Brush LampOff = Down("#2A2C30", "#4A4D54"), ShineOff = Down("#38FFFFFF", "#04FFFFFF"), ShineOn = Down("#D8FFFFFF", "#10FFFFFF");

    private static readonly Brush KnobFace = Down("#E4E7EC", "#858A94"), KnobHot = Down("#FFFFFF", "#A9AFBA");
    private static readonly Pen KnobEdge = Line("#B0FFFFFF", "#18FFFFFF");

    /// <summary>The cap of a fader, with its mark in the middle.</summary>
    public static void Fader(DrawingContext context, Rect r, bool isHot, double px)
    {
        var corner = new CornerRadius(2);
        Shape(context, Palette.TextShadow, null, new Rect(r.X, r.Y + px, r.Width, r.Height), corner);
        Shape(context, Palette.LineStrong, null, r, corner);
        Shape(context, isHot ? KnobHot : KnobFace, null, Inset(r, px), new CornerRadius(1));
        double x = Math.Round(r.X + r.Width / 2 - px);
        context.DrawRectangle(Palette.AccentDown, null, new Rect(x, r.Y + px, 2 * px, r.Height - 2 * px));
    }
}
