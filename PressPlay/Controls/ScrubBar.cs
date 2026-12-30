using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PressPlay.Playback;
using PressPlay.Themes;

namespace PressPlay.Controls;

/// <summary>Thin bar under a viewer with the position and the chosen stretch.</summary>
public sealed class ScrubBar : FrameworkElement
{
    private PlaybackEngine? _engine;
    private int _drag;

    public PlaybackEngine? Engine
    {
        get => _engine;
        set
        {
            _engine = value;
            if (value is null)
                return;
            value.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PlaybackEngine.Position))
                    InvalidateVisual();
            };
        }
    }

    /// <summary>Length in frames.</summary>
    public Func<int> Length { get; set; } = () => 0;

    /// <summary>Limits of the chosen stretch, in frames.</summary>
    public Func<(int? In, int? Out)> Marks { get; set; } = () => (null, null);

    /// <summary>The user is dragging one of the limits. The last call has <c>true</c>.</summary>
    public event Action<int?, int?, bool>? MarksChanged;

    public ScrubBar()
    {
        Height = 20;
        Cursor = Cursors.Hand;
        System.Windows.Automation.AutomationProperties.SetName(this, "Position");
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters parameters) => new PointHitTestResult(this, parameters.HitPoint);

    private const double Side = 9;
    private double X(double frame) => Side + (ActualWidth - 2 * Side) * Math.Clamp(frame / Math.Max(1, Length()), 0, 1);
    private int FrameAt(double x) => (int)Math.Round(Math.Clamp((x - Side) / Math.Max(1, ActualWidth - 2 * Side), 0, 1) * Length());

    private static readonly Brush Played = Bevel.Down("#A9AEB8", "#6E737D");

    protected override void OnRender(DrawingContext context)
    {
        double y = ActualHeight / 2, right = ActualWidth - Side;
        if (right <= Side)
            return;
        double px = Bevel.Pixel(this);
        var round = new CornerRadius(3.5);
        Bevel.Hollow(context, new Rect(Side - 3, y - 3.5, right - Side + 6, 8), round, Bevel.Well, px, 4);
        int length = Length(), position = _engine?.Position ?? 0;
        if (length <= 0)
            return;
        var (markIn, markOut) = Marks();
        if (markIn is not null || markOut is not null)
        {
            double from = X(markIn ?? 0), to = X(markOut ?? length);
            Bevel.Shape(context, Bevel.Accent.Body, null, new Rect(from, y - 2.5, Math.Max(2, to - from), 5), new CornerRadius(2));
            foreach (double x in new[] { from, to })
                Bevel.Raised(context, new Rect(Math.Round(x) - 3, y - 8, 6, 17), new CornerRadius(2), Bevel.AccentHot, px, isEtched: false);
        }
        else
            Bevel.Shape(context, Played, null, new Rect(Side - 2, y - 2.5, Math.Max(0, X(position) - Side + 2), 5), new CornerRadius(2.5));
        Bevel.Knob(context, new Point(X(position), y), 7, IsMouseOver || IsMouseCaptured, px);
    }

    protected override void OnMouseEnter(MouseEventArgs e) => InvalidateVisual();
    protected override void OnMouseLeave(MouseEventArgs e) => InvalidateVisual();

    private int HandleAt(double x)
    {
        var (markIn, markOut) = Marks();
        if (MarksChanged is null || (markIn is null && markOut is null) || _engine is null || Math.Abs(X(_engine.Position) - x) < 4)
            return 0;
        double toIn = Math.Abs(X(markIn ?? 0) - x), toOut = Math.Abs(X(markOut ?? Length()) - x);
        return Math.Min(toIn, toOut) > 6 ? 0 : toIn <= toOut ? 1 : 2;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_engine is null || Length() <= 0)
            return;
        double x = e.GetPosition(this).X;
        _drag = HandleAt(x);
        CaptureMouse();
        if (_drag == 0)
        {
            _engine.Pause();
            _engine.Seek(FrameAt(x), true);
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        double x = e.GetPosition(this).X;
        if (!IsMouseCaptured)
        {
            Cursor = HandleAt(x) > 0 ? Cursors.SizeWE : Cursors.Hand;
            return;
        }
        int frame = FrameAt(x);
        if (_drag > 0)
            DragMark(frame, false);
        _engine?.Seek(frame, true);
        InvalidateVisual();
    }

    private void DragMark(int frame, bool isFinal)
    {
        var (markIn, markOut) = Marks();
        if (_drag == 1) MarksChanged?.Invoke(Math.Clamp(frame, 0, (markOut ?? Length()) - 1), markOut, isFinal);
        else MarksChanged?.Invoke(markIn, Math.Clamp(frame, (markIn ?? 0) + 1, Length()), isFinal);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured)
            return;
        ReleaseMouseCapture();
        if (_drag > 0)
            DragMark(FrameAt(e.GetPosition(this).X), true);
        _drag = 0;
        InvalidateVisual();
    }
}
