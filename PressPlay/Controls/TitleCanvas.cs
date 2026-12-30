using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PressPlay.Editing;
using PressPlay.Models;
using PressPlay.Rendering;
using PressPlay.Themes;
using SkiaSharp;

namespace PressPlay.Controls;

/// <summary>
/// Where a design is drawn. What is seen is made by the same code as the story, so there are no surprises later. The
/// pieces are moved, stretched and turned with the mouse, and stick to the middle, to the margins and to each other.
/// </summary>
public sealed class TitleCanvas : FrameworkElement
{
    private enum Grip { None, Pick, Move, Stretch, Turn, Band }

    private readonly record struct Spot(double X, double Y, double Width, double Height, double Rotation, double Size);

    private const double Margins = 26, TurnDistance = 26;
    private static readonly Pen Edge = PenOf(Palette.AccentLight, 1.4), Soft = PenOf(Palette.AccentLight, 1, 0.55), Guide = PenOf(Palette.Make("#FF4FD8"), 1), Limits = PenOf(Brushes.White, 1, 0.34);

    private readonly TitleDesk _desk;
    private readonly FrameSource _images;
    private readonly List<(bool IsVertical, double At)> _guides = new();
    private readonly Dictionary<TitleLayer, Spot> _before = new();
    private WriteableBitmap? _picture;
    private ImageSource? _backdrop;
    private Rect _frame;
    private double _scale = 1;
    private bool _isStale = true, _showsLimits = true;
    private Grip _grip;
    private Point _start, _now;
    private (int X, int Y) _handle;
    private TitleLayer? _pressed;

    /// <summary>What is behind in the story. Without it there is a neutral background.</summary>
    public ImageSource? Backdrop
    {
        get => _backdrop;
        set
        {
            _backdrop = value;
            InvalidateVisual();
        }
    }

    public bool ShowsLimits
    {
        get => _showsLimits;
        set
        {
            _showsLimits = value;
            InvalidateVisual();
        }
    }

    /// <summary>Double click on a text, to write in it.</summary>
    public event Action? TextRequested;

    public TitleCanvas(TitleDesk desk, FrameSource images)
    {
        (_desk, _images) = (desk, images);
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        desk.Changed += Redraw;
        SizeChanged += (_, _) => Redraw();
    }

    private static Pen PenOf(Brush brush, double thickness, double opacity = 1)
    {
        var copy = brush.Clone();
        copy.Opacity = opacity;
        var pen = new Pen(copy, thickness);
        pen.Freeze();
        return pen;
    }

    private void Redraw()
    {
        _isStale = true;
        InvalidateVisual();
    }

    // ── Drawing ─────────────────────────────────────────────────────────────

    private void Fit()
    {
        var design = _desk.Design;
        _scale = Math.Max(0.02, Math.Min((ActualWidth - 2 * Margins) / design.Width, (ActualHeight - 2 * Margins) / design.Height));
        double width = design.Width * _scale, height = design.Height * _scale;
        _frame = new Rect((ActualWidth - width) / 2, (ActualHeight - height) / 2, width, height);
    }

    private Point ToView(double x, double y) => new(_frame.Left + x * _scale, _frame.Top + y * _scale);
    private Point ToDesign(Point p) => new((p.X - _frame.Left) / _scale, (p.Y - _frame.Top) / _scale);

    protected override void OnRender(DrawingContext c)
    {
        c.DrawRectangle(Palette.Bg0, null, new Rect(RenderSize));
        if (ActualWidth < 80 || ActualHeight < 80)
            return;
        Fit();
        if (Backdrop is not null) c.DrawImage(Backdrop, _frame);
        else c.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x7B, 0x8A, 0x99), Color.FromRgb(0x3C, 0x46, 0x52), 90), null, _frame);
        if (_isStale) Paint();
        c.DrawImage(_picture, new Rect(RenderSize));

        // What sticks out isn't seen in the story.
        var outside = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(RenderSize)), new RectangleGeometry(_frame));
        c.PushOpacity(0.72);
        c.DrawGeometry(Palette.Bg0, null, outside);
        c.Pop();
        c.DrawRectangle(null, PenOf(Palette.LineStrong, 1), new Rect(Math.Round(_frame.Left) - 0.5, Math.Round(_frame.Top) - 0.5, Math.Round(_frame.Width) + 1, Math.Round(_frame.Height) + 1));
        if (ShowsLimits)
            foreach (double margin in new[] { 0.035, 0.05 })
                c.DrawRectangle(null, Limits, Rect.Inflate(_frame, -_frame.Width * margin, -_frame.Height * margin));

        foreach (var (isVertical, at) in _guides)
        {
            var from = isVertical ? new Point(Math.Round(ToView(at, 0).X) + 0.5, 0) : new Point(0, Math.Round(ToView(0, at).Y) + 0.5);
            c.DrawLine(Guide, from, isVertical ? new Point(from.X, ActualHeight) : new Point(ActualWidth, from.Y));
        }
        foreach (var layer in _desk.Selection)
            DrawFrameOf(c, layer, layer == _desk.Primary && _desk.Selection.Count == 1);
        if (_grip == Grip.Band)
            c.DrawRectangle(Palette.Selection, Edge, new Rect(_start, _now));
    }

    /// <summary>The design in the pixels of the screen, including what sticks out of the frame.</summary>
    private unsafe void Paint()
    {
        _isStale = false;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int width = Math.Max(1, (int)Math.Round(ActualWidth * dpi)), height = Math.Max(1, (int)Math.Round(ActualHeight * dpi));
        if (_picture is null || _picture.PixelWidth != width || _picture.PixelHeight != height)
            _picture = new WriteableBitmap(width, height, 96 * dpi, 96 * dpi, PixelFormats.Pbgra32, null);
        _picture.Lock();
        using (var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), _picture.BackBuffer, _picture.BackBufferStride))
        {
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            canvas.Translate((float)(_frame.Left * dpi), (float)(_frame.Top * dpi));
            float scale = (float)(_scale * dpi);
            canvas.Scale(scale);
            foreach (var layer in _desk.Design.Layers)
                TitlePainter.Draw(canvas, layer, _images, scale);
        }
        _picture.AddDirtyRect(new Int32Rect(0, 0, width, height));
        _picture.Unlock();
    }

    private void DrawFrameOf(DrawingContext c, TitleLayer layer, bool hasHandles)
    {
        var corners = new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) }.Select(p => PointOf(layer, p.Item1, p.Item2)).ToArray();
        for (int i = 0; i < 4; i++) c.DrawLine(hasHandles ? Edge : Soft, corners[i], corners[(i + 1) % 4]);
        if (!hasHandles || layer.IsLocked)
            return;
        var top = PointOf(layer, 0, -1);
        var turn = TurnPointOf(layer);
        c.DrawLine(Soft, top, turn);
        c.DrawEllipse(Palette.Accent, PenOf(Brushes.White, 1.4), turn, 5, 5);
        foreach (var (x, y) in HandlesOf(layer))
        {
            var p = PointOf(layer, x, y);
            c.DrawRoundedRectangle(Brushes.White, Edge, new Rect(p.X - 4, p.Y - 4, 8, 8), 1.5, 1.5);
        }
    }

    /// <summary>Texts are made larger from their corners and wider from their sides: their height comes from the words.</summary>
    private IEnumerable<(int X, int Y)> HandlesOf(TitleLayer layer)
    {
        double w = layer.Width * _scale, h = layer.Height * _scale;
        bool isThin = h < 20, isNarrow = w < 20;
        if (!isThin && !isNarrow) foreach (var corner in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) }) yield return corner;
        if (isThin || h > 44) foreach (var side in new[] { (-1, 0), (1, 0) }) yield return side;
        if (layer.Kind != TitleLayerKind.Text && (isNarrow || w > 44)) foreach (var side in new[] { (0, -1), (0, 1) }) yield return side;
    }

    /// <summary>A place of a piece on the screen: -1 is the left or the top, 1 the right or the bottom.</summary>
    private Point PointOf(TitleLayer layer, double x, double y)
    {
        var p = Turned(x * layer.Width / 2, y * layer.Height / 2, layer.Rotation);
        return ToView(layer.Center.X + p.X, layer.Center.Y + p.Y);
    }

    private Point TurnPointOf(TitleLayer layer)
    {
        var top = PointOf(layer, 0, -1);
        return top + Turned(0, -TurnDistance, layer.Rotation);
    }

    private static Vector Turned(double x, double y, double degrees)
    {
        double angle = degrees * Math.PI / 180, cos = Math.Cos(angle), sin = Math.Sin(angle);
        return new Vector(x * cos - y * sin, x * sin + y * cos);
    }

    // ── Mouse ───────────────────────────────────────────────────────────────

    private (Grip Grip, (int X, int Y) Handle, TitleLayer? Layer) HitAt(Point p)
    {
        if (_desk.Selection.Count == 1 && _desk.Primary is { IsLocked: false } primary)
        {
            if ((p - TurnPointOf(primary)).Length < 9)
                return (Grip.Turn, default, primary);
            foreach (var handle in HandlesOf(primary))
                if (PointOf(primary, handle.X, handle.Y) is var at && Math.Abs(p.X - at.X) <= 7 && Math.Abs(p.Y - at.Y) <= 7)
                    return (Grip.Stretch, handle, primary);
        }
        var point = ToDesign(p);
        bool Contains(TitleLayer layer)
        {
            var local = Turned(point.X - layer.Center.X, point.Y - layer.Center.Y, -layer.Rotation);
            // Something to hold on to in thin lines.
            double room = 5 / _scale;
            return Math.Abs(local.X) <= Math.Max(layer.Width / 2, room) && Math.Abs(local.Y) <= Math.Max(layer.Height / 2, room);
        }
        // What is selected comes first, even under something else.
        var found = _desk.Selection.FirstOrDefault(l => !l.IsLocked && Contains(l)) is { } selected && Keyboard.Modifiers == ModifierKeys.None ? selected
            : _desk.Design.Layers.AsEnumerable().Reverse().FirstOrDefault(l => l is { IsHidden: false, IsLocked: false } && Contains(l));
        return (found is null ? Grip.None : Grip.Move, default, found);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        e.Handled = true;
        _desk.FinishTyping();
        var p = e.GetPosition(this);
        var (grip, handle, layer) = HitAt(p);
        (_start, _now, _handle, _pressed) = (p, p, handle, layer);
        bool adds = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
        if (grip == Grip.None)
        {
            if (!adds) _desk.Select(null);
            _grip = Grip.Band;
        }
        else if (grip == Grip.Move)
        {
            if (adds)
            {
                _desk.Select(layer, adds: true);
                return;
            }
            if (!_desk.Selection.Contains(layer!)) _desk.Select(layer);
            if (e.ClickCount == 2 && layer!.Kind == TitleLayerKind.Text)
            {
                TextRequested?.Invoke();
                return;
            }
            _grip = Grip.Pick;
        }
        else
            _grip = grip;
        Remember();
        CaptureMouse();
    }

    private void Remember()
    {
        _before.Clear();
        foreach (var layer in _desk.Selection.Where(l => !l.IsLocked)) _before[layer] = new Spot(layer.X, layer.Y, layer.Width, layer.Height, layer.Rotation, layer.Size);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_grip == Grip.None)
        {
            var (grip, handle, layer) = HitAt(p);
            Cursor = grip switch { Grip.Turn => Cursors.Hand, Grip.Move => Cursors.SizeAll, Grip.Stretch => CursorOf(handle, layer!.Rotation), _ => null };
            return;
        }
        if (!IsMouseCaptured)
            return;
        _now = p;
        if (_grip == Grip.Pick && (p - _start).Length > 3) _grip = Grip.Move;
        _guides.Clear();
        switch (_grip)
        {
            case Grip.Move: Move(); break;
            case Grip.Stretch: Stretch(); break;
            case Grip.Turn: Turn(); break;
            case Grip.Band: InvalidateVisual(); break;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_grip == Grip.None)
            return;
        var grip = _grip;
        _grip = Grip.None;
        _guides.Clear();
        ReleaseMouseCapture();
        switch (grip)
        {
            case Grip.Pick when _desk.Selection.Count > 1: _desk.Select(_pressed); break;
            case Grip.Move: _desk.CommitEdit("Move"); break;
            case Grip.Stretch: _desk.CommitEdit("Size"); break;
            case Grip.Turn: _desk.CommitEdit("Turn"); break;
            case Grip.Band when (_now - _start).Length > 4:
                var band = new Rect(ToDesign(_start), ToDesign(_now));
                foreach (var layer in _desk.Design.Layers.Where(l => l is { IsHidden: false, IsLocked: false } && !_desk.Selection.Contains(l)).ToList())
                    if (TitleDesk.BoundsOf(layer) is var b && band.Contains(new Rect(b.Left, b.Top, b.Right - b.Left, b.Bottom - b.Top)))
                        _desk.Select(layer, adds: true);
                break;
        }
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        // Another window came in front in the middle of a drag.
        if (_grip is Grip.Move or Grip.Stretch or Grip.Turn) _desk.CommitEdit("Move");
        _grip = Grip.None;
    }

    private static Cursor CursorOf((int X, int Y) handle, double rotation)
    {
        double angle = Math.Atan2(handle.Y, handle.X) * 180 / Math.PI + rotation;
        return ((((int)Math.Round(angle / 45) % 4) + 4) % 4) switch { 0 => Cursors.SizeWE, 1 => Cursors.SizeNWSE, 2 => Cursors.SizeNS, _ => Cursors.SizeNESW };
    }

    // ── Moving, stretching and turning ──────────────────────────────────────

    /// <summary>Lines that attract what is being moved: the frame, its margins and the other pieces.</summary>
    private List<double> LinesOf(bool isVertical)
    {
        double size = isVertical ? _desk.Design.Width : _desk.Design.Height;
        var lines = new List<double> { 0, size * 0.05, size / 2, size * 0.95, size };
        foreach (var other in _desk.Design.Layers.Where(l => !l.IsHidden && !_before.ContainsKey(l)))
        {
            var b = TitleDesk.BoundsOf(other);
            var (from, to) = isVertical ? (b.Left, b.Right) : (b.Top, b.Bottom);
            lines.AddRange(new[] { from, (from + to) / 2, to });
        }
        return lines;
    }

    /// <summary>How much has to be added so that one of the edges falls on a line.</summary>
    private double Snap(bool isVertical, params double[] edges)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            return 0;
        double best = 7 / _scale, move = 0, line = double.NaN;
        foreach (double at in LinesOf(isVertical))
            foreach (double edge in edges)
                if (Math.Abs(at - edge) < best - 1e-6)
                    (best, move, line) = (Math.Abs(at - edge), at - edge, at);
        if (!double.IsNaN(line)) _guides.Add((isVertical, line));
        return move;
    }

    private void Move()
    {
        var by = (_now - _start) / _scale;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            by = Math.Abs(by.X) > Math.Abs(by.Y) ? new Vector(by.X, 0) : new Vector(0, by.Y);
        void Place(Vector move)
        {
            foreach (var (layer, spot) in _before) (layer.X, layer.Y) = (spot.X + move.X, spot.Y + move.Y);
        }
        Place(by);
        if (_before.Count == 0 || _desk.BoundsOfSelection() is not { } b)
            return;
        by.X += Snap(true, b.Left, (b.Left + b.Right) / 2, b.Right);
        by.Y += Snap(false, b.Top, (b.Top + b.Bottom) / 2, b.Bottom);
        Place(by);
        _desk.Touch();
    }

    private void Stretch()
    {
        if (_desk.Primary is not { } layer || !_before.TryGetValue(layer, out var b))
            return;
        var pointer = ToDesign(_now);
        if (layer.Rotation == 0 && _handle.X != 0) pointer.X += Snap(true, pointer.X);
        if (layer.Rotation == 0 && _handle.Y != 0) pointer.Y += Snap(false, pointer.Y);

        // The opposite side stays where it was, also in pieces that are turned.
        var center = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
        var anchor = center + Turned(-_handle.X * b.Width / 2, -_handle.Y * b.Height / 2, b.Rotation);
        var local = Turned(pointer.X - anchor.X, pointer.Y - anchor.Y, -b.Rotation);
        double width = _handle.X == 0 ? b.Width : Math.Max(4, local.X * _handle.X), height = _handle.Y == 0 ? b.Height : Math.Max(2, local.Y * _handle.Y);
        bool isCorner = _handle.X != 0 && _handle.Y != 0;
        if (layer.Kind == TitleLayerKind.Text)
        {
            if (isCorner)
            {
                double factor = Math.Clamp(Math.Max(width / b.Width, height / b.Height), 8 / b.Size, 900 / b.Size);
                (layer.Size, width) = (Math.Round(b.Size * factor, 1), b.Width * factor);
            }
            layer.Width = Math.Max(20, width);
            height = TitlePainter.HeightOf(layer);
        }
        else if (isCorner && (layer.Kind == TitleLayerKind.Image) != Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            // Pictures keep their shape, and so do the others with Shift.
            double factor = Math.Max(width / b.Width, height / b.Height);
            (width, height) = (b.Width * factor, b.Height * factor);
        }
        (layer.Width, layer.Height) = (Math.Max(4, width), Math.Max(2, height));
        var middle = anchor + Turned(_handle.X * layer.Width / 2, (_handle.Y == 0 ? 0 : _handle.Y) * layer.Height / 2, b.Rotation);
        // A text made wider keeps its first line in place.
        if (_handle.Y == 0) middle += Turned(0, (layer.Height - b.Height) / 2, b.Rotation);
        (layer.X, layer.Y) = (middle.X - layer.Width / 2, middle.Y - layer.Height / 2);
        _desk.Touch();
    }

    private void Turn()
    {
        if (_desk.Primary is not { } layer)
            return;
        var p = ToDesign(_now);
        double angle = Math.Atan2(p.Y - layer.Center.Y, p.X - layer.Center.X) * 180 / Math.PI + 90;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) angle = Math.Round(angle / 15) * 15;
        else if (Math.Abs(angle - Math.Round(angle / 90) * 90) < 2.5) angle = Math.Round(angle / 90) * 90;
        layer.Rotation = Math.Round((angle % 360 + 540) % 360 - 180, 1);
        _desk.Touch();
    }

    protected override Size MeasureOverride(Size available) => new(double.IsInfinity(available.Width) ? 800 : available.Width, double.IsInfinity(available.Height) ? 500 : available.Height);
}
