using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Timeline;

/// <summary>Time above the clips, with the markers, the chosen stretch and the parts of the rundown.</summary>
public sealed class TimelineRuler : FrameworkElement
{
    private const double TimeHeight = 25, StripHeight = 17;

    private enum Grab { None, Needle, Marker, MarkIn, MarkOut, SegmentStart, SegmentEnd }

    private readonly EditorSession _session;
    private readonly TimelineViewport _view;
    private readonly DrawingVisual _back = new(), _needle = new();
    private Grab _grab;
    private Marker? _marker;
    private RundownSegment? _segment;
    private bool _hasMoved, _isStale;
    private double _pressed;

    /// <summary>The user wants to see a marker in the list.</summary>
    public event Action<Marker>? MarkerRequested;
    public event Action<RundownSegment>? SegmentRequested;

    /// <summary>Right click, at a frame.</summary>
    public event Action<int, Marker?>? ContextRequested;

    public TimelineRuler(EditorSession session, TimelineViewport view)
    {
        (_session, _view) = (session, view);
        AddVisualChild(_back);
        AddVisualChild(_needle);
        ClipToBounds = true;
        Height = TimeHeight + StripHeight;
        Cursor = Cursors.Arrow;
        SizeChanged += (_, _) => Redraw();
        view.Changed += Redraw;
        session.Changed += Redraw;
        session.Programme.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(session.Programme.Position))
                DrawNeedle();
        };
        System.Windows.Automation.AutomationProperties.SetName(this, "Timeline ruler");
    }

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int index) => index == 0 ? _back : _needle;
    protected override HitTestResult HitTestCore(PointHitTestParameters parameters) => new PointHitTestResult(this, parameters.HitPoint);

    private Project Project => _session.Project;

    private void Redraw()
    {
        if (_isStale)
            return;
        _isStale = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
        {
            _isStale = false;
            Draw();
            DrawNeedle();
        });
    }

    // ── Drawing ─────────────────────────────────────────────────────────────

    private static readonly double[] Steps = { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1200, 1800, 3600 };
    private static readonly Typeface Digits = new(Palette.Body, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), Words = new(Palette.Body, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Pen NeedlePen = Frozen(Brushes.White, 1.4), NeedleShadow = Frozen(Palette.Make("#70000000"), 3.6), ChosenPen = Frozen(Brushes.White, 1.6);
    private static readonly Brush Metal = Bevel.Down(("#7F848E", 0), ("#60646D", 0.5), ("#52565D", 0.5), ("#4A4D54", 1)), ChosenTone = Palette.Make("#669C52FF"), OverTone = Palette.Make("#55E5392C");

    private static Pen Frozen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    /// <summary>Words with a thread of shadow over them, so they can be read on any colour.</summary>
    private static void Engrave(DrawingContext context, Func<Brush, FormattedText> make, Point at, Brush brush)
    {
        context.DrawText(make(Palette.TextShadow), new Point(at.X, at.Y - 1));
        context.DrawText(make(brush), at);
    }

    private FormattedText Text(string text, Typeface face, double size, Brush brush) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush, null, TextFormattingMode.Display, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void Draw()
    {
        using var context = _back.RenderOpen();
        double fps = FrameRates.Exact(Project.Fps), px = Bevel.Pixel(this);
        Bevel.Strip(context, new Rect(0, 0, ActualWidth, TimeHeight), default, Metal, px);

        // The chosen stretch.
        if (Project.MarkIn is not null || Project.MarkOut is not null)
        {
            double from = _view.X(Project.MarkIn ?? 0), to = _view.X(Project.MarkOut ?? Math.Max(Project.DurationFrames, Project.MarkIn ?? 0));
            if (to > from)
                context.DrawRectangle(ChosenTone, null, new Rect(Math.Max(0, from), px, Math.Max(0, Math.Min(ActualWidth, to) - Math.Max(0, from)), TimeHeight - 2 * px));
        }

        // Ticks: a label every 90 pixels at least, and up to ten marks between two of them.
        double framePixels = _view.PixelsPerFrame, wanted = 92 / framePixels;
        double step = new[] { 1, 2, 5, 10 }.Select(f => (double)f).Where(f => f < fps / 2).Concat(Steps.Select(s => s * fps)).FirstOrDefault(s => s >= wanted, 3600 * fps);
        double small = new[] { 10.0, 5, 4, 2, 1 }.Select(n => step / n).FirstOrDefault(s => s * framePixels >= 7 && (s >= 1 || s == step), step);
        for (double i = Math.Floor(_view.First / small); ; i++)
        {
            double frame = i * small, x = Math.Round(_view.X(frame));
            if (x > ActualWidth)
                break;
            bool isLabel = Math.Abs(Math.IEEERemainder(frame, step)) < small * 0.01;
            double length = isLabel ? 12 : 5;
            Bevel.Groove(context, new Point(x, TimeHeight - length), length, true, px);
            if (isLabel)
            {
                string label = step < fps ? TimeCode.Format((int)Math.Round(frame), Project.Fps)[3..] : TimeCode.FormatShort(frame / fps);
                Engrave(context, b => Text(label, Digits, 11, b), new Point(x + 4, 4), Palette.Text);
            }
        }

        DrawStrip(context);
        DrawTarget(context, fps);
        DrawMarks(context);
        foreach (var marker in Project.Markers.OrderBy(m => m.Frame))
            DrawMarker(context, marker);
    }

    private void DrawStrip(DrawingContext context)
    {
        double px = Bevel.Pixel(this);
        context.DrawRectangle(Bevel.Well, null, new Rect(0, TimeHeight, ActualWidth, StripHeight));
        context.DrawRectangle(Palette.LineStrong, null, new Rect(0, ActualHeight - px, ActualWidth, px));
        bool isAny = false;
        foreach (var segment in Project.Rundown.Where(IsShown))
        {
            isAny = true;
            double from = _view.X(segment.StartFrame!.Value), to = _view.X(segment.EndFrame!.Value);
            if (to < 0 || from > ActualWidth)
                continue;
            var rect = new Rect(Math.Round(from), TimeHeight + 1, Math.Max(2, Math.Round(to) - Math.Round(from)), StripHeight - 2);
            Bevel.Raised(context, rect, new CornerRadius(3), Bevel.Of(Palette.Of(segment.Kind).Color), px, isEtched: false);
            if (segment == _segment) context.DrawRoundedRectangle(null, ChosenPen, Rect.Inflate(rect, -1, -1), 3, 3);
            double x = Math.Max(rect.X, 0) + 5, width = Math.Min(rect.Right, ActualWidth) - x - 3;
            if (width > 16)
            {
                string title = segment.Title.Length > 0 ? segment.Title : RundownNames.NameOf(segment.Kind);
                Engrave(context, b =>
                {
                    var text = Text(title, Words, 10.5, b);
                    (text.MaxTextWidth, text.MaxLineCount, text.Trimming) = (width, 1, TextTrimming.CharacterEllipsis);
                    return text;
                }, new Point(x, TimeHeight + 1), Brushes.White);
            }
        }
        if (!isAny && Project.Rundown.Count > 0)
            context.DrawText(Text("Outline items show here once they are placed", new Typeface("Segoe UI"), 10.5, Palette.TextFaint), new Point(8, TimeHeight + 1));
    }

    private void DrawTarget(DrawingContext context, double fps)
    {
        if (Project.Story.TargetSeconds <= 0)
            return;
        double x = Math.Round(_view.X(Project.Story.TargetSeconds * fps)) + 0.5;
        bool isOver = Project.DurationSeconds > Project.Story.TargetSeconds + 0.5;
        if (isOver && _view.X(Project.DurationFrames) is var end && end > 0 && x < ActualWidth)
            context.DrawRectangle(OverTone, null, new Rect(Math.Max(0, x), 0, Math.Max(0, Math.Min(end, ActualWidth) - Math.Max(0, x)), TimeHeight));
        if (x < -90 || x > ActualWidth)
            return;
        var brush = isOver ? Palette.Bad : Palette.Good;
        context.DrawLine(Frozen(brush, 1.5), new Point(x, 0), new Point(x, ActualHeight));
        string goal = $"Target {TimeCode.FormatShort(Project.Story.TargetSeconds)}";
        Bevel.Raised(context, new Rect(x - 0.5, 0, Text(goal, Words, 10, brush).Width + 11, 15), new CornerRadius(0, 3, 3, 0), Bevel.Of(isOver ? Palette.Tally.Color : TargetColor), Bevel.Pixel(this), isEtched: false);
        Engrave(context, b => Text(goal, Words, 10, b), new Point(x + 5, 1), Brushes.White);
    }

    private static readonly Color TargetColor = Palette.Make("#2F9A5F").Color;

    private void DrawMarks(DrawingContext context)
    {
        void Bracket(int frame, bool isIn)
        {
            double x = Math.Round(_view.X(frame));
            int side = isIn ? 1 : -1;
            var shape = new StreamGeometry();
            using (var g = shape.Open())
            {
                g.BeginFigure(new Point(x, 1), true, true);
                g.PolyLineTo(new Point[] { new(x + side * 8, 1), new(x + side * 8, 4), new(x + side * 3, 4), new(x + side * 3, TimeHeight - 4), new(x + side * 8, TimeHeight - 4), new(x + side * 8, TimeHeight - 1), new(x, TimeHeight - 1) }, true, false);
            }
            shape.Freeze();
            context.DrawGeometry(Palette.AccentLight, Frozen(Palette.LineStrong, 1), shape);
        }
        if (Project.MarkIn is { } markIn) Bracket(markIn, true);
        if (Project.MarkOut is { } markOut) Bracket(markOut, false);
    }

    private void DrawMarker(DrawingContext context, Marker marker)
    {
        double x = Math.Round(_view.X(marker.Frame));
        if (x < -10 || x > ActualWidth + 10)
            return;
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(x - 5.5, 10), true, true);
            g.PolyLineTo(new Point[] { new(x + 5.5, 10), new(x + 5.5, 18), new(x, TimeHeight - 1), new(x - 5.5, 18) }, true, true);
        }
        shape.Freeze();
        bool isDone = marker.Kind == MarkerKind.FactCheck && marker.IsResolved;
        context.DrawGeometry(Bevel.Of((isDone ? Palette.Good : Palette.Of(marker.Kind)).Color).Body, marker == _marker ? ChosenPen : Frozen(Palette.LineStrong, 1), shape);
        if (marker.Kind == MarkerKind.FactCheck)
        {
            context.PushTransform(new TranslateTransform(x - 5, 9.5));
            IconLibrary.Draw(context, isDone ? IconKind.Check : IconKind.Search, 10, Palette.LineStrong, null, 2.6, hasRelief: false);
            context.Pop();
        }
    }

    private void DrawNeedle()
    {
        using var context = _needle.RenderOpen();
        double x = Math.Round(_view.X(_session.Programme.Position)) + 0.5;
        if (x < -8 || x > ActualWidth + 8)
            return;
        context.DrawLine(NeedleShadow, new Point(x, TimeHeight - 4), new Point(x, ActualHeight));
        context.DrawLine(NeedlePen, new Point(x, TimeHeight - 4), new Point(x, ActualHeight));
        Geometry Head(double inset)
        {
            var shape = new StreamGeometry();
            using (var g = shape.Open())
            {
                g.BeginFigure(new Point(x - 7 + inset, 3 + inset), true, true);
                g.PolyLineTo(new Point[] { new(x + 7 - inset, 3 + inset), new(x + 7 - inset, TimeHeight - 9 - inset / 2), new(x, TimeHeight - 1.5 - inset * 1.4), new(x - 7 + inset, TimeHeight - 9 - inset / 2) }, true, true);
            }
            shape.Freeze();
            return shape;
        }
        context.DrawGeometry(Bevel.AccentHot.Body, Frozen(Palette.LineStrong, 1), Head(0));
        context.DrawGeometry(null, Bevel.AccentHot.Edge, Head(1));
        Bevel.Ridges(context, new Point(x - 0.5, 10), 2, 7, true, Bevel.Pixel(this));
    }

    // ── Mouse ───────────────────────────────────────────────────────────────

    private static bool IsShown(RundownSegment segment) => segment is { IsPlaced: true, IsFloated: false, IsBlock: false };

    private (Grab Grab, Marker? Marker, RundownSegment? Segment) At(Point p)
    {
        if (p.Y >= TimeHeight)
        {
            foreach (var segment in Project.Rundown.Where(IsShown))
            {
                double from = _view.X(segment.StartFrame!.Value), to = _view.X(segment.EndFrame!.Value), reach = Math.Min(6, (to - from) / 4);
                if (Math.Abs(p.X - from) <= reach) return (Grab.SegmentStart, null, segment);
                if (Math.Abs(p.X - to) <= reach) return (Grab.SegmentEnd, null, segment);
                if (p.X > from && p.X < to) return (Grab.Needle, null, segment);
            }
            return (Grab.Needle, null, null);
        }
        var marker = Project.Markers.Where(m => Math.Abs(_view.X(m.Frame) - p.X) < 7).MinBy(m => Math.Abs(_view.X(m.Frame) - p.X));
        if (marker is not null && p.Y > 8) return (Grab.Marker, marker, null);
        if (Project.MarkIn is { } a && p.X - _view.X(a) is > -3 and < 9) return (Grab.MarkIn, null, null);
        if (Project.MarkOut is { } b && _view.X(b) - p.X is > -3 and < 9) return (Grab.MarkOut, null, null);
        return (Grab.Needle, null, null);
    }

    private int FrameAt(double x) => Math.Max(0, (int)Math.Round(_view.FrameAt(x)));

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        (_grab, _marker, _segment) = At(p);
        _pressed = p.X;
        _hasMoved = false;
        if (e.ClickCount == 2 && _marker is not null)
        {
            MarkerRequested?.Invoke(_marker);
            _grab = Grab.None;
            return;
        }
        if (e.ClickCount == 2 && _segment is not null)
        {
            SegmentRequested?.Invoke(_segment);
            _grab = Grab.None;
            return;
        }
        CaptureMouse();
        if (_grab == Grab.Needle && p.Y < TimeHeight)
            Scrub(p.X);
        Redraw();
    }

    private void Scrub(double x)
    {
        _session.Programme.Pause();
        _session.Programme.Seek(Math.Min(FrameAt(x), Math.Max(Project.DurationFrames, 0)), scrub: true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (!IsMouseCaptured)
        {
            var (grab, marker, segment) = At(p);
            Cursor = grab is Grab.MarkIn or Grab.MarkOut or Grab.SegmentStart or Grab.SegmentEnd ? Cursors.SizeWE : grab is Grab.Marker ? Cursors.Hand : Cursors.Arrow;
            ShowTip(marker is not null ? marker.Text.Length > 0 ? marker.Text : RundownNames.NameOf(marker.Kind) : segment is not null ? $"{RundownNames.NameOf(segment.Kind)}{(segment.Title.Length > 0 ? ": " + segment.Title : "")}\n{TimeCode.FormatShort(FrameRates.ToSeconds(segment.PlacedLength, Project.Fps))}" : null);
            return;
        }
        if (!_hasMoved && Math.Abs(p.X - _pressed) < 3)
            return;
        _hasMoved = true;
        // Near the edges the story moves along.
        if (p.X < 0 || p.X > ActualWidth)
            _view.Scroll(_view.ScrollX + (p.X < 0 ? p.X : p.X - ActualWidth) * 0.3, _view.ScrollY);

        int frame = FrameAt(Math.Clamp(p.X, 0, ActualWidth));
        switch (_grab)
        {
            case Grab.Needle: Scrub(Math.Clamp(p.X, 0, ActualWidth)); return;
            case Grab.Marker: _marker!.Frame = SnapTo(frame); break;
            case Grab.MarkIn: Project.MarkIn = Math.Min(SnapTo(frame), (Project.MarkOut ?? int.MaxValue) - 1); break;
            case Grab.MarkOut: Project.MarkOut = Math.Max(SnapTo(frame), (Project.MarkIn ?? 0) + 1); break;
            case Grab.SegmentStart: _segment!.StartFrame = Math.Min(SnapTo(frame), _segment.EndFrame!.Value - 1); break;
            case Grab.SegmentEnd: _segment!.EndFrame = Math.Max(SnapTo(frame), _segment.StartFrame!.Value + 1); break;
        }
        _session.Touch();
    }

    private int SnapTo(int frame)
    {
        if (!Project.IsSnappingEnabled)
            return frame;
        double reach = 8 / _view.PixelsPerFrame;
        int nearest = _session.Editor.Edges().Append(_session.Programme.Position).Append(0).MinBy(f => Math.Abs(f - frame));
        return Math.Abs(nearest - frame) <= reach ? nearest : frame;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured)
            return;
        var grab = _grab;
        _grab = Grab.None;
        ReleaseMouseCapture();
        if (_hasMoved)
        {
            if (grab is Grab.Marker) _session.Commit("Move marker");
            if (grab is Grab.SegmentStart or Grab.SegmentEnd) _session.Commit("Move part");
        }
        else if (grab == Grab.Marker)
            _session.Programme.Seek(_marker!.Frame);
        else if (grab is Grab.SegmentStart or Grab.SegmentEnd || (grab == Grab.Needle && _segment is not null))
            _session.Programme.Seek(_segment!.StartFrame!.Value);
        else if (grab == Grab.Needle && e.GetPosition(this).Y >= TimeHeight)
            Scrub(e.GetPosition(this).X);
        (_marker, _segment) = (null, null);
        Redraw();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        ContextRequested?.Invoke(FrameAt(p.X), At(p).Marker);
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            _view.Scroll(_view.ScrollX - e.Delta, _view.ScrollY);
        else
            _view.Zoom(_view.PixelsPerFrame * Math.Pow(1.0018, e.Delta), e.GetPosition(this).X);
        e.Handled = true;
    }

    private void ShowTip(string? text)
    {
        if (Equals(ToolTip, text))
            return;
        ToolTip = text;
        ToolTipService.SetInitialShowDelay(this, 250);
    }
}
