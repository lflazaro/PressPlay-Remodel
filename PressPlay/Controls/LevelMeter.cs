using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PressPlay.Playback;
using PressPlay.Themes;

namespace PressPlay.Controls;

/// <summary>
/// Level of what is being heard, on two columns of lamps, and below them the loudness that broadcasters measure
/// (EBU R128, short term).
/// </summary>
public sealed class LevelMeter : FrameworkElement
{
    private const double Floor = -54, Pitch = 4, ColumnWidth = 11, Left = 27;
    private readonly DrawingVisual _lamps = new(), _lines = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly double[] _shown = { Floor, Floor }, _held = { Floor, Floor }, _heldAt = new double[2];
    private double _last;
    private bool _isAwake, _isIdle, _hasClipped;

    /// <summary>The engine being heard.</summary>
    public Func<PlaybackEngine?>? Engine { get; set; }

    /// <summary>Loudness to aim for.</summary>
    public double Target { get; set; } = -23;

    public LevelMeter()
    {
        AddVisualChild(_lamps);
        AddVisualChild(_lines);
        Loaded += (_, _) => Wake();
        Unloaded += (_, _) => Sleep();
        IsVisibleChanged += (_, _) => Wake();
        ToolTip = "Level and loudness (TV: −23 LUFS)\nClick to clear the clip light";
        MouseLeftButtonDown += (_, _) =>
        {
            _hasClipped = false;
            Wake();
        };
    }

    /// <summary>
    /// There is something to show. It is drawn at every refresh of the screen until nothing sounds and the
    /// lamps have fallen: listening to the refreshes keeps the whole program drawing, also when nobody touches it.
    /// </summary>
    public void Wake()
    {
        _isIdle = false;
        if (_isAwake || !IsLoaded || !IsVisible)
            return;
        _isAwake = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void Sleep()
    {
        _isAwake = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int index) => index == 0 ? _lamps : _lines;
    protected override Size MeasureOverride(Size available) => new(66, double.IsInfinity(available.Height) ? 160 : available.Height);

    private int Count => Math.Max(5, (int)((ActualHeight - 78) / Pitch));
    private double Bottom => ActualHeight - 52;
    private double Top => Bottom - Count * Pitch;
    private double Y(double db) => Bottom - Math.Clamp((db - Floor) / -Floor, 0, 1) * Count * Pitch;

    /// <summary>The upper edge of the lamp of a level.</summary>
    private double Lamp(double db) => Bottom - Math.Round(Math.Clamp((db - Floor) / -Floor, 0, 1) * Count) * Pitch;

    internal static readonly Brush Green = Palette.Make("#52E888"), Yellow = Palette.Make("#FFD24D"), Red = Palette.Make("#FF5A45"), GreenOff = Palette.Make("#16352A"), YellowOff = Palette.Make("#3A3216"), RedOff = Palette.Make("#42201B"), Glass = Palette.Make("#0B1413");
    private static readonly Typeface Face = new(Palette.Body, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private Rect Well => new(Left - 4, Top - 4, 2 * ColumnWidth + 11, Bottom - Top + 9);
    private Rect Figure => new(7, Bottom + 11, ActualWidth - 12, 24);

    protected override void OnRender(DrawingContext context)
    {
        double px = Bevel.Pixel(this), dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        context.DrawRectangle(Bevel.Header, null, new Rect(0, 0, ActualWidth, 40));
        context.DrawRectangle(Bevel.Panel, null, new Rect(0, 40, ActualWidth, Math.Max(0, ActualHeight - 40)));
        Bevel.Groove(context, new Point(0, 0), ActualHeight, true, px);
        Bevel.Hollow(context, Well, new CornerRadius(3), Bevel.Glass, px, 4);
        Bevel.Hollow(context, Figure, new CornerRadius(3), Bevel.Glass, px, 4);
        for (int i = 0; i < 2; i++)
        {
            Column(context, i, Floor, -18, GreenOff);
            Column(context, i, -18, -6, YellowOff);
            Column(context, i, -6, 0, RedOff);
        }
        foreach (int db in new[] { 0, -6, -12, -18, -24, -36, -48 })
        {
            if (Bottom - Top < 90 && db is -6 or -18 or -36)
                continue;
            double y = Math.Round(Y(db));
            foreach (var (brush, down) in new[] { (Palette.TextShadow, -px), (Palette.TextSoft, 0) })
            {
                var text = new FormattedText((-db).ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 10, brush, null, TextFormattingMode.Display, dpi);
                context.DrawText(text, new Point(18 - text.Width, y - text.Height / 2 + down));
            }
            Bevel.Groove(context, new Point(19, y), 3, false, px);
        }
        var unit = new FormattedText("LUFS", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 9.5, Palette.TextFaint, null, TextFormattingMode.Display, dpi);
        context.DrawText(unit, new Point((ActualWidth - unit.Width) / 2 + 1, Figure.Bottom + 1));

        // The gaps between lamps never move, so they are only drawn here.
        using (var lines = _lines.RenderOpen())
            for (int i = 0; i <= Count; i++)
                lines.DrawRectangle(Glass, null, new Rect(Left, Bottom - i * Pitch, 2 * ColumnWidth + 3, px));
        Wake();
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            Sleep();
            return;
        }
        var engine = Engine?.Invoke();
        var levels = engine?.Levels ?? AudioLevels.Silence;
        double now = _clock.Elapsed.TotalSeconds, passed = Math.Min(0.2, now - _last);
        _last = now;

        bool isMoving = false;
        for (int i = 0; i < 2; i++)
        {
            double level = i == 0 ? levels.Left : levels.Right, db = level > 0.001 ? 20 * Math.Log10(level) : Floor;
            // Rises at once and falls 20 dB per second, like a hardware meter.
            _shown[i] = Math.Max(db, Math.Max(Floor, _shown[i] - 20 * passed));
            if (db >= _held[i]) (_held[i], _heldAt[i]) = (db, now);
            else if (now - _heldAt[i] > 1.4) _held[i] = Math.Max(Floor, _held[i] - 30 * passed);
            _hasClipped |= level >= 0.999;
            isMoving |= _shown[i] > Floor || _held[i] > Floor;
        }
        if (!isMoving && _isIdle)
        {
            if (engine is not { IsPlaying: true }) Sleep();
            return;
        }
        _isIdle = !isMoving;

        using var context = _lamps.RenderOpen();
        for (int i = 0; i < 2; i++)
        {
            Column(context, i, Floor, Math.Min(_shown[i], -18), Green);
            Column(context, i, -18, Math.Min(_shown[i], -6), Yellow);
            Column(context, i, -6, _shown[i], Red);
            if (_held[i] > Floor + 1)
                context.DrawRectangle(_held[i] > -6 ? Red : _held[i] > -18 ? Yellow : Green, null, new Rect(X(i), Math.Min(Bottom - Pitch, Lamp(_held[i])), ColumnWidth, Pitch));
        }
        Bevel.Raised(context, new Rect(Left - 2, 14, 2 * ColumnWidth + 7, 10), new CornerRadius(3), _hasClipped ? Bevel.RecordHot : ClipOff, Bevel.Pixel(this));

        bool hasLoudness = double.IsFinite(levels.Loudness) && levels.Loudness > -60;
        var brush = !hasLoudness ? Palette.Display : Math.Abs(levels.Loudness - Target) <= 3 ? Green : levels.Loudness > Target ? Red : Yellow;
        string figure = hasLoudness ? levels.Loudness.ToString("0", CultureInfo.InvariantCulture).PadLeft(3) : "---";
        const double height = 12;
        Lcd.Draw(context, figure, new Point(Figure.X + (Figure.Width - Lcd.WidthOf(figure, height)) / 2, Figure.Y + (Figure.Height - height) / 2), height, brush, Palette.DisplayOff);
    }

    private static readonly Face ClipOff = Bevel.Of(Palette.Make("#6B2B24").Color);

    private static double X(int channel) => Left + channel * (ColumnWidth + 3);

    private void Column(DrawingContext context, int channel, double from, double to, Brush brush)
    {
        double top = Lamp(to), bottom = Lamp(from);
        if (to > from && bottom > top)
            context.DrawRectangle(brush, null, new Rect(X(channel), top, ColumnWidth, bottom - top));
    }
}
