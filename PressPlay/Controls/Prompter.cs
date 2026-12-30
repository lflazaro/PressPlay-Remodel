using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Controls;

/// <summary>A stretch of text for the teleprompter.</summary>
/// <param name="Tag">What it belongs to, such as a part of the rundown.</param>
/// <param name="Heading">Shown small above it; it isn't read.</param>
public sealed record PrompterPart(object? Tag, string Heading, string Text, Brush Color);

/// <summary>Text in large that goes up at the pace of whoever reads it. The line to read is always at the same height.</summary>
public sealed class Prompter : Canvas
{
    private sealed record Block(TextBlock Element, PrompterPart Part, double Words, bool IsHeading);

    /// <summary>Height of the line that is being read, as a share of the whole. Near the top, where the lens is.</summary>
    private const double GuideShare = 0.3;

    private readonly StackPanel _text = new();
    private readonly TranslateTransform _move = new();
    private readonly ScaleTransform _mirror = new();
    private readonly System.Windows.Shapes.Polygon _arrow = new() { Fill = Palette.AccentLight, Points = new PointCollection { new(0, 0), new(16, 10), new(0, 20) } };
    private readonly List<Block> _blocks = new();
    private TimeSpan? _last;
    private double _offset, _size = 54, _shownSize;
    private bool _isRunning;
    private Block? _current;

    public Prompter()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _text.RenderTransform = _move;
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = _mirror;
        Children.Add(_text);
        Children.Add(_arrow);
        SizeChanged += (_, _) => Arrange();
        Unloaded += (_, _) => IsRunning = false;
    }

    public double WordsPerMinute { get; set; } = 160;

    /// <summary>Height of the letters.</summary>
    public double TextSize
    {
        get => _size;
        set
        {
            _size = Math.Clamp(value, 14, 200);
            Arrange();
        }
    }

    /// <summary>For the glass of a real teleprompter, which turns the letters around.</summary>
    public bool IsMirrored { get => _mirror.ScaleX < 0; set => _mirror.ScaleX = value ? -1 : 1; }

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (_isRunning == value)
                return;
            _isRunning = value;
            _last = null;
            if (value) CompositionTarget.Rendering += Advance;
            else CompositionTarget.Rendering -= Advance;
            RunningChanged?.Invoke();
        }
    }

    public event Action? RunningChanged;

    /// <summary>Another part has reached the line that is read.</summary>
    public event Action<PrompterPart>? PartReached;

    /// <summary>Seconds of reading left.</summary>
    public double Remaining { get; private set; }

    public event Action? Moved;

    public void SetText(IEnumerable<PrompterPart> parts)
    {
        IsRunning = false;
        _blocks.Clear();
        _text.Children.Clear();
        foreach (var part in parts)
        {
            if (part.Heading.Length > 0) Add(part, part.Heading, true);
            foreach (var paragraph in part.Text.Split('\n').Select(p => p.Trim()).Where(p => p.Length > 0))
                Add(part, paragraph, false);
        }
        (_offset, _current, _shownSize) = (0, null, 0);
        _arrow.Visibility = _blocks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Arrange();
    }

    private void Add(PrompterPart part, string text, bool isHeading)
    {
        var element = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontFamily = Palette.Body, FontWeight = isHeading ? FontWeights.Bold : FontWeights.SemiBold, Foreground = isHeading ? part.Color : Brushes.White };
        _blocks.Add(new Block(element, part, RundownSegment.CountWords(text), isHeading));
        _text.Children.Add(element);
    }

    private double Guide => ActualHeight * GuideShare;

    /// <summary>Adapts the text to the size of the letters and of the window without losing the place.</summary>
    private void Arrange()
    {
        if (ActualWidth < 1)
            return;
        double place = PlaceOf(_offset);
        double side = Math.Clamp(ActualWidth * 0.07, 26, 150);
        if (_shownSize != _size)
            foreach (var block in _blocks)
            {
                block.Element.FontSize = block.IsHeading ? Math.Max(12, _size * 0.4) : _size;
                block.Element.LineHeight = block.IsHeading ? _size * 0.56 : _size * 1.32;
                block.Element.Margin = new Thickness(0, block.IsHeading ? _size * 0.7 : 0, 0, block.IsHeading ? _size * 0.05 : _size * 0.36);
            }
        _shownSize = _size;
        _text.Width = Math.Max(60, ActualWidth - 2 * side);
        SetLeft(_text, side);
        _text.UpdateLayout();
        _text.Measure(new Size(_text.Width, double.PositiveInfinity));
        _text.Arrange(new Rect(side, 0, _text.Width, _text.DesiredSize.Height));
        SetLeft(_arrow, side * 0.35);
        SetTop(_arrow, Guide - 10);
        _offset = OffsetOf(place);
        Show();
    }

    // ── Where it is ─────────────────────────────────────────────────────────

    private static double TopOf(Block block) => block.Element.TranslatePoint(default, (UIElement)block.Element.Parent).Y;

    /// <summary>Which block and which share of it, as block number + share, for a distance scrolled.</summary>
    private double PlaceOf(double offset)
    {
        for (int i = _blocks.Count - 1; i >= 0; i--)
        {
            double top = TopOf(_blocks[i]);
            if (offset >= top || i == 0)
                return i + (_blocks[i].Element.ActualHeight > 0 ? Math.Clamp((offset - top) / _blocks[i].Element.ActualHeight, 0, 0.999) : 0);
        }
        return 0;
    }

    private double OffsetOf(double place)
    {
        int i = Math.Clamp((int)place, 0, Math.Max(0, _blocks.Count - 1));
        return _blocks.Count == 0 ? 0 : TopOf(_blocks[i]) + (place - i) * _blocks[i].Element.ActualHeight;
    }

    private double End => _blocks.Count == 0 ? 0 : TopOf(_blocks[^1]) + _blocks[^1].Element.ActualHeight;

    private double SecondsOf(Block block) => block.IsHeading ? 0.25 : Math.Max(0.4, block.Words * 60 / Math.Max(20, WordsPerMinute));

    private void Show()
    {
        _move.Y = Guide - _size * 0.66 - _offset;
        if (_blocks.Count == 0)
        {
            (Remaining, _current) = (0, null);
            Moved?.Invoke();
            return;
        }
        double place = PlaceOf(_offset);
        var now = _blocks[Math.Min((int)place, _blocks.Count - 1)];
        Remaining = _offset >= End - 1 ? 0 : _blocks.Skip((int)place + 1).Sum(SecondsOf) + SecondsOf(now) * (1 - (place - (int)place));
        if (now != _current)
        {
            var before = _current?.Part;
            _current = now;
            if (now.Part != before)
            {
                // The part being read stands out from the ones around it.
                foreach (var block in _blocks)
                    block.Element.Opacity = block.Part == now.Part ? 1 : 0.42;
                PartReached?.Invoke(now.Part);
            }
        }
        Moved?.Invoke();
    }

    private void Advance(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        double seconds = _last is { } last ? Math.Min(0.1, (now - last).TotalSeconds) : 0;
        _last = now;
        if (seconds <= 0 || _blocks.Count == 0)
            return;
        var block = _blocks[Math.Min((int)PlaceOf(_offset), _blocks.Count - 1)];
        double height = block.Element.ActualHeight + block.Element.Margin.Bottom + block.Element.Margin.Top;
        _offset = Math.Min(End, _offset + height / SecondsOf(block) * seconds);
        Show();
        if (_offset >= End) IsRunning = false;
    }

    // ── Moving by hand ──────────────────────────────────────────────────────

    public void Move(double lines)
    {
        _offset = Math.Clamp(_offset + lines * _size * 1.32, 0, End);
        Show();
    }

    public void GoToStart()
    {
        _offset = 0;
        Show();
    }

    /// <summary>To the beginning of the next part or, going back, of this one and then the previous one.</summary>
    public void GoToPart(int by)
    {
        if (_blocks.Count == 0)
            return;
        var parts = _blocks.GroupBy(b => b.Part).Select(g => (Part: g.Key, Top: TopOf(g.First()))).ToList();
        int at = Math.Max(0, parts.FindLastIndex(p => p.Top <= _offset + 1));
        if (by < 0 && _offset - parts[at].Top > _size * 1.5) by = 0;
        _offset = parts[Math.Clamp(at + by, 0, parts.Count - 1)].Top;
        Show();
    }

    public void GoTo(object tag)
    {
        if (_blocks.FirstOrDefault(b => Equals(b.Part.Tag, tag)) is not { } block)
            return;
        _offset = TopOf(block);
        Show();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        Move(-e.Delta / 120.0);
        e.Handled = true;
    }
}
