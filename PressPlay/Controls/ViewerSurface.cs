using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PressPlay.Playback;
using PressPlay.Rendering;
using PressPlay.Themes;
using RenderOptions = System.Windows.Media.RenderOptions;

namespace PressPlay.Controls;

/// <summary>Shows the pictures of a playback engine as large as they fit, and room to draw over them.</summary>
public class ViewerSurface : FrameworkElement
{
    private readonly DrawingVisual _picture = new(), _overlay = new();
    private WriteableBitmap? _bitmap;
    private PlaybackEngine? _engine;
    private double _aspect = 16.0 / 9;

    /// <summary>The user clicked while choosing a colour.</summary>
    private Action<Color, Point>? _picking;

    public ViewerSurface()
    {
        AddVisualChild(_picture);
        AddVisualChild(_overlay);
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        // The engine already delivers the exact size; enlarging only happens at reduced quality.
        RenderOptions.SetBitmapScalingMode(_picture, BitmapScalingMode.Linear);
        SizeChanged += (_, _) => Fit();
        IsVisibleChanged += (_, _) => Fit();
    }

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int index) => index == 0 ? _picture : _overlay;

    public PlaybackEngine? Engine
    {
        get => _engine;
        set
        {
            if (_engine is not null)
                _engine.FrameReady -= Show;
            _engine = value;
            if (_engine is not null)
                _engine.FrameReady += Show;
            Fit();
        }
    }

    /// <summary>Shape of the programme.</summary>
    public double Aspect
    {
        get => _aspect;
        set
        {
            if (Math.Abs(_aspect - value) < 0.0001 || !(value > 0))
                return;
            _aspect = value;
            Fit();
        }
    }

    /// <summary>Space around the picture.</summary>
    public double Padding { get; set; } = 10;

    /// <summary>Where the picture is, in this element's units.</summary>
    public Rect Picture { get; private set; }

    /// <summary>The frame on screen. Can be a little behind the engine's position.</summary>
    public int ShownFrame { get; private set; }

    public event Action? FrameShown;

    /// <summary>Asks the engine for pictures of this size again, after it has been working for another view.</summary>
    public void Refit() => Fit();

    protected override Size MeasureOverride(Size available) => new(double.IsInfinity(available.Width) ? 320 : available.Width, double.IsInfinity(available.Height) ? 180 : available.Height);

    private void Fit()
    {
        double w = Math.Max(1, ActualWidth - 2 * Padding), h = Math.Max(1, ActualHeight - 2 * Padding);
        double width = Math.Min(w, h * _aspect), height = width / _aspect;
        var dpi = VisualTreeHelper.GetDpi(this);
        // Whole pixels, so nothing gets blurred on the way to the screen.
        int pw = Math.Max(2, (int)(width * dpi.DpiScaleX) & ~1), ph = Math.Max(2, (int)(height * dpi.DpiScaleY) & ~1);
        double x = Math.Round((ActualWidth - width) / 2 * dpi.DpiScaleX) / dpi.DpiScaleX, y = Math.Round((ActualHeight - height) / 2 * dpi.DpiScaleY) / dpi.DpiScaleY;
        Picture = new Rect(x, y, pw / dpi.DpiScaleX, ph / dpi.DpiScaleY);
        if (IsVisible)
            _engine?.SetViewSize(pw, ph);
        Draw();
        RefreshOverlay();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Fit();
    }

    private unsafe void Show(PixelBuffer picture, int frame)
    {
        if (_bitmap is null || _bitmap.PixelWidth != picture.Width || _bitmap.PixelHeight != picture.Height)
        {
            _bitmap = new WriteableBitmap(picture.Width, picture.Height, 96, 96, PixelFormats.Bgr32, null);
            Draw();
        }
        _bitmap.Lock();
        try
        {
            byte* target = (byte*)_bitmap.BackBuffer;
            int row = picture.Width * 4, stride = _bitmap.BackBufferStride;
            for (int y = 0; y < picture.Height; y++)
                Buffer.MemoryCopy(picture.Row(y), target + (long)y * stride, row, row);
            _bitmap.AddDirtyRect(new Int32Rect(0, 0, picture.Width, picture.Height));
        }
        finally
        {
            _bitmap.Unlock();
        }
        ShownFrame = frame;
        FrameShown?.Invoke();
        if (NeedsOverlayPerFrame)
            RefreshOverlay();
    }

    /// <summary>Forgets the last picture, for when there is nothing to show.</summary>
    public void Blank()
    {
        _bitmap = null;
        Draw();
    }

    private void Draw()
    {
        using var context = _picture.RenderOpen();
        context.DrawRectangle(Brushes.Black, null, Picture);
        if (_bitmap is not null)
            context.DrawImage(_bitmap, Picture);
    }

    protected virtual bool NeedsOverlayPerFrame => false;

    public void RefreshOverlay()
    {
        using var context = _overlay.RenderOpen();
        DrawOverlay(context);
        if (_picking is not null)
            context.DrawRectangle(null, new Pen(Palette.AccentLight, 2), Picture);
    }

    protected virtual void DrawOverlay(DrawingContext context) { }

    protected override HitTestResult HitTestCore(PointHitTestParameters parameters) => new PointHitTestResult(this, parameters.HitPoint);

    /// <summary>A copy of what is on screen.</summary>
    public BitmapSource? Snapshot()
    {
        if (_bitmap is null)
            return null;
        var copy = new WriteableBitmap(_bitmap);
        copy.Freeze();
        return copy;
    }

    // ── Taking a colour from the picture ────────────────────────────────────

    /// <summary>The next click on the picture chooses a colour. The point is a fraction of the picture.</summary>
    public void PickColor(Action<Color, Point> chosen)
    {
        _picking = chosen;
        Cursor = Cursors.Cross;
        RefreshOverlay();
    }

    public bool IsPicking => _picking is not null;

    public void CancelPicking()
    {
        _picking = null;
        Cursor = null;
        RefreshOverlay();
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (_picking is not { } chosen)
            return;
        e.Handled = true;
        var at = e.GetPosition(this);
        if (_bitmap is null || !Picture.Contains(at))
        {
            CancelPicking();
            return;
        }
        double fx = (at.X - Picture.X) / Picture.Width, fy = (at.Y - Picture.Y) / Picture.Height;
        int x = Math.Clamp((int)(fx * _bitmap.PixelWidth), 2, Math.Max(2, _bitmap.PixelWidth - 3)), y = Math.Clamp((int)(fy * _bitmap.PixelHeight), 2, Math.Max(2, _bitmap.PixelHeight - 3));
        // The average of a few pixels: one alone may be noise.
        var pixels = new byte[5 * 5 * 4];
        _bitmap.CopyPixels(new Int32Rect(x - 2, y - 2, 5, 5), pixels, 20, 0);
        int r = 0, g = 0, b = 0;
        for (int i = 0; i < pixels.Length; i += 4)
            (b, g, r) = (b + pixels[i], g + pixels[i + 1], r + pixels[i + 2]);
        CancelPicking();
        chosen(Color.FromRgb((byte)(r / 25), (byte)(g / 25), (byte)(b / 25)), new Point(fx, fy));
    }

    /// <summary>From this element's units to project pixels, given the project's size.</summary>
    protected Point ToProject(Point p, double width, double height) => new((p.X - Picture.X) / Picture.Width * width, (p.Y - Picture.Y) / Picture.Height * height);
}
