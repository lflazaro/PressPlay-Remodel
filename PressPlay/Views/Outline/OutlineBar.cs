using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views.Outline;

/// <summary>The whole outline in one line: each part as long as it lasts, against the agreed length.</summary>
public sealed class OutlineBar : FrameworkElement
{
    private RundownTimes? _times;

    public event Action<RundownSegment>? PartClicked;

    public void Show(RundownTimes times)
    {
        _times = times;
        InvalidateVisual();
    }

    private double Span => _times is null ? 0 : Math.Max(_times.Expected, _times.Target);

    protected override void OnRender(DrawingContext c)
    {
        double px = Bevel.Pixel(this);
        var area = new Rect(0, 0, ActualWidth, ActualHeight);
        Bevel.Hollow(c, area, new CornerRadius(3), Bevel.Well, px, 4);
        if (_times is null || Span <= 0 || ActualWidth <= 6)
            return;
        double scale = (ActualWidth - 4) / Span;
        foreach (var line in _times.Lines.Where(l => l.IsCounted && l.Seconds > 0))
        {
            double from = Math.Round(2 + line.Start * scale), to = Math.Round(2 + (line.Start + line.Seconds) * scale);
            c.PushOpacity(line.Part.IsPlaced ? 1 : 0.45);
            Bevel.Raised(c, new Rect(from, 2, Math.Max(2, to - from), Math.Max(0, ActualHeight - 5)), new CornerRadius(2), Bevel.Of(Palette.Of(line.Part.Kind).Color), px, isEtched: false);
            c.Pop();
        }
        if (_times.Target <= 0)
            return;
        double x = Math.Round(Math.Min(ActualWidth - 3, 2 + _times.Target * scale));
        c.DrawRectangle(Palette.LineStrong, null, new Rect(x - 1, 0, 4, ActualHeight));
        c.DrawRectangle(_times.IsOver ? Palette.Warn : Palette.Text, null, new Rect(x, 0, 2, ActualHeight));
    }

    private RundownLine? At(Point point) => ActualWidth <= 6 || Span <= 0 ? null : _times?.Lines.FirstOrDefault(l => l.IsCounted && (point.X - 2) / (ActualWidth - 4) * Span is var s && s >= l.Start && s < l.Start + l.Seconds);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var line = At(e.GetPosition(this));
        Cursor = line is null ? null : Cursors.Hand;
        ToolTip = line is null ? null : $"{RundownNames.TitleOf(line.Part)}, {TimeCode.FormatShort(line.Seconds)}";
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (At(e.GetPosition(this)) is { } line)
            PartClicked?.Invoke(line.Part);
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters hit) => new PointHitTestResult(this, hit.HitPoint);
}
