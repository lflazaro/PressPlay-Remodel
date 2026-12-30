using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using PressPlay.Themes;

namespace PressPlay.Controls;

/// <summary>Figures made of seven bars, like those of a tape deck.</summary>
public static class Lcd
{
    private const double Width = 0.56, Thick = 0.125, Slant = 7, Gap = 0.16, Dot = 0.15, DotCell = 0.32;

    /// <summary>Bars of each figure: top, upper left, upper right, middle, lower left, lower right, bottom.</summary>
    private static readonly int[] Bars = { 0b1110111, 0b0100100, 0b1011101, 0b1101101, 0b0101110, 0b1101011, 0b1111011, 0b0100101, 0b1111111, 0b1101111 };

    private static readonly Geometry[] Digits = Bars.Select(b => Figure(b)).ToArray();
    private static readonly Geometry All = Figure(0b1111111), Middle = Figure(0b0001000), Colon = Dots(0.28, 0.72), Point = Dots(0.93);

    private static Geometry Figure(int bars)
    {
        const double w = Width, t = Thick, h = t / 2, s = 0.018;
        var shape = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var g = shape.Open())
        {
            // Every bar is a hexagon that ends in a point, with a hair of glass between two of them.
            void Across(double y)
            {
                g.BeginFigure(new Point(h + s, y), true, true);
                g.PolyLineTo(new Point[] { new(t + s, y - h), new(w - t - s, y - h), new(w - h - s, y), new(w - t - s, y + h), new(t + s, y + h) }, false, false);
            }
            void Along(double x, double top, double bottom)
            {
                g.BeginFigure(new Point(x, top + s), true, true);
                g.PolyLineTo(new Point[] { new(x + h, top + h + s), new(x + h, bottom - h - s), new(x, bottom - s), new(x - h, bottom - h - s), new(x - h, top + h + s) }, false, false);
            }
            if ((bars & 1) != 0) Across(h);
            if ((bars & 2) != 0) Along(h, h, 0.5);
            if ((bars & 4) != 0) Along(w - h, h, 0.5);
            if ((bars & 8) != 0) Across(0.5);
            if ((bars & 16) != 0) Along(h, 0.5, 1 - h);
            if ((bars & 32) != 0) Along(w - h, 0.5, 1 - h);
            if ((bars & 64) != 0) Across(1 - h);
        }
        shape.Freeze();
        return shape;
    }

    private static Geometry Dots(params double[] heights)
    {
        var group = new GeometryGroup();
        foreach (double y in heights) group.Children.Add(new RectangleGeometry(new Rect(0, y - Dot / 2, Dot, Dot)));
        group.Freeze();
        return group;
    }

    private static bool IsDot(char c) => c is ':' or ';' or '.' or ',';

    /// <summary>How wide a text is with figures of this height.</summary>
    public static double WidthOf(string text, double height) => text.Sum(c => IsDot(c) ? DotCell : Width + Gap) * height + (text.Length > 0 ? (0.12 - Gap) * height : 0);

    public static void Draw(DrawingContext c, string text, Point at, double height, Brush on, Brush off)
    {
        c.PushTransform(new MatrixTransform(height, 0, -Math.Tan(Slant * Math.PI / 180) * height, height, at.X + 0.12 * height, at.Y));
        double x = 0;
        foreach (char sign in text)
        {
            c.PushTransform(new TranslateTransform(IsDot(sign) ? x + (DotCell - Gap - Dot) / 2 : x, 0));
            if (IsDot(sign))
                c.DrawGeometry(on, null, sign is '.' or ',' ? Point : Colon);
            else
            {
                c.DrawGeometry(off, null, All);
                if (char.IsAsciiDigit(sign)) c.DrawGeometry(on, null, Digits[sign - '0']);
                else if (sign is '-' or '−' or '–') c.DrawGeometry(on, null, Middle);
            }
            c.Pop();
            x += IsDot(sign) ? DotCell : Width + Gap;
        }
        c.Pop();
    }
}

/// <summary>A time on the display of a tape deck.</summary>
public sealed class LcdClock : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(LcdClock),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender, (o, e) =>
        {
            // The size only depends on how many figures there are.
            if (((string)e.OldValue)?.Length != ((string)e.NewValue)?.Length) ((LcdClock)o).InvalidateMeasure();
        }));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double Size { get; set; } = 18;

    /// <summary>Colour of the figures that are lit.</summary>
    public Brush Ink
    {
        get => _ink;
        set
        {
            _ink = value;
            InvalidateVisual();
        }
    }
    private Brush _ink = Palette.Display;

    protected override Size MeasureOverride(Size available) => new(Math.Ceiling(Lcd.WidthOf(Text ?? "", Size)), Size);

    protected override void OnRender(DrawingContext c)
    {
        c.DrawRectangle(Palette.Clear, null, new Rect(RenderSize));
        Lcd.Draw(c, Text ?? "", new Point(0, (ActualHeight - Size) / 2), Size, _ink, Palette.DisplayOff);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(LcdClock owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        protected override string GetNameCore() => owner.Text;
        protected override bool IsControlElementCore() => true;
    }
}
