using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Controls;

/// <summary>Drawing of a transition. It moves while the pointer is over it.</summary>
public sealed class TransitionPicture : FrameworkElement
{
    private const double Seconds = 1.5;
    private readonly TransitionKind _kind;
    private readonly Stopwatch _clock = new();

    public TransitionPicture(TransitionKind kind)
    {
        _kind = kind;
        Loaded += (_, _) =>
        {
            if (Ui.ParentOf<Tile>(this) is not { } tile)
                return;
            tile.MouseEnter += (_, _) => Play(true);
            tile.MouseLeave += (_, _) => Play(false);
        };
        Unloaded += (_, _) => Play(false);
    }

    private void Play(bool isPlaying)
    {
        if (_clock.IsRunning == isPlaying)
            return;
        CompositionTarget.Rendering -= Next;
        if (isPlaying)
        {
            _clock.Restart();
            CompositionTarget.Rendering += Next;
        }
        else
            _clock.Reset();
        InvalidateVisual();
    }

    private void Next(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext c)
    {
        var area = new Rect(0, 0, ActualWidth, ActualHeight);
        if (area.Width <= 0 || area.Height <= 0)
            return;
        // Still, it shows the moment that explains it best.
        double t = _clock.IsRunning ? Math.Clamp(_clock.Elapsed.TotalSeconds % (Seconds + 0.8) / Seconds, 0, 1) : _kind is TransitionKind.WhiteFlash or TransitionKind.DipToBlack ? 0.36 : 0.5;
        switch (_kind)
        {
            case TransitionKind.Dissolve:
                First(c, area);
                c.PushOpacity(t);
                Second(c, area);
                c.Pop();
                break;
            case TransitionKind.WhiteFlash or TransitionKind.DipToBlack:
                if (t < 0.5) First(c, area);
                else Second(c, area);
                c.PushOpacity(1 - Math.Abs(t - 0.5) * 2);
                c.DrawRectangle(_kind == TransitionKind.WhiteFlash ? Brushes.White : Brushes.Black, null, area);
                c.Pop();
                break;
            case TransitionKind.Wipe:
                First(c, area);
                c.PushClip(new RectangleGeometry(new Rect(0, 0, area.Width * t, area.Height)));
                Second(c, area);
                c.Pop();
                break;
            default:
                c.PushClip(new RectangleGeometry(area));
                First(c, new Rect(-area.Width * t, 0, area.Width, area.Height));
                Second(c, new Rect(area.Width * (1 - t), 0, area.Width, area.Height));
                c.Pop();
                break;
        }
    }

    private static readonly Brush Sky = Shade("#4F7FB5", "#2B4C78"), Land = Palette.Make("#1C3250"), Wall = Shade("#C98A3C", "#8A5420"), Figure = Palette.Make("#4A2A10");

    private static Brush Shade(string from, string to)
    {
        var brush = new LinearGradientBrush(Palette.Make(from).Color, Palette.Make(to).Color, 90);
        brush.Freeze();
        return brush;
    }

    /// <summary>A landscape.</summary>
    private static void First(DrawingContext c, Rect r)
    {
        c.DrawRectangle(Sky, null, r);
        var hill = new StreamGeometry();
        using (var g = hill.Open())
        {
            g.BeginFigure(new Point(r.X, r.Bottom), true, true);
            g.LineTo(new Point(r.X, r.Y + r.Height * 0.72), false, false);
            g.LineTo(new Point(r.X + r.Width * 0.34, r.Y + r.Height * 0.42), false, false);
            g.LineTo(new Point(r.X + r.Width * 0.56, r.Y + r.Height * 0.68), false, false);
            g.LineTo(new Point(r.X + r.Width * 0.74, r.Y + r.Height * 0.52), false, false);
            g.LineTo(new Point(r.Right, r.Y + r.Height * 0.76), false, false);
            g.LineTo(r.BottomRight, false, false);
        }
        c.DrawGeometry(Land, null, hill);
    }

    /// <summary>Somebody speaking.</summary>
    private static void Second(DrawingContext c, Rect r)
    {
        c.DrawRectangle(Wall, null, r);
        c.PushClip(new RectangleGeometry(r));
        c.DrawEllipse(Figure, null, new Point(r.X + r.Width / 2, r.Y + r.Height * 0.4), r.Height * 0.17, r.Height * 0.2);
        c.DrawEllipse(Figure, null, new Point(r.X + r.Width / 2, r.Y + r.Height * 1.04), r.Height * 0.38, r.Height * 0.38);
        c.Pop();
    }
}
