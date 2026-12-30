using PressPlay.Models;

namespace PressPlay.Timeline;

/// <summary>Which part of the timeline is on screen, shared by the ruler, the headers and the clips.</summary>
public sealed class TimelineViewport
{
    public const double MaxPixelsPerFrame = 48;

    public double PixelsPerFrame { get; private set; } = 1.6;
    public double ScrollX { get; private set; }
    public double ScrollY { get; private set; }
    public double Width { get; private set; }
    public double Height { get; private set; }

    /// <summary>End of the scrollable area, in frames.</summary>
    public int Extent { get; private set; } = 1;
    public double ContentHeight { get; private set; }

    public event Action? Changed;

    public double X(double frame) => frame * PixelsPerFrame - ScrollX;
    public double FrameAt(double x) => (x + ScrollX) / PixelsPerFrame;
    public int First => Math.Max(0, (int)Math.Floor(FrameAt(0)));
    public int Last => (int)Math.Ceiling(FrameAt(Width));

    public double MaxScrollX => Math.Max(0, Extent * PixelsPerFrame - Width);
    public double MaxScrollY => Math.Max(0, ContentHeight - Height);

    /// <summary>Zoomed out until the story takes half the window, at most.</summary>
    private double Smallest => Math.Min(0.4, Width > 0 ? Width / 2 / Math.Max(1, Extent) : 0.05);

    public void Resize(double width, double height)
    {
        if (Width == width && Height == height)
            return;
        (Width, Height) = (width, height);
        Scroll(ScrollX, ScrollY);
        Changed?.Invoke();
    }

    public void SetContent(int duration, double fps, double height)
    {
        // Always some free space after the last clip to drop the next one.
        int extent = Math.Max(duration + FrameRates.ToFrames(30, fps), (int)(duration * 1.25));
        if (extent == Extent && height == ContentHeight)
            return;
        (Extent, ContentHeight) = (extent, height);
        Scroll(ScrollX, ScrollY);
        Changed?.Invoke();
    }

    public void Scroll(double x, double y)
    {
        x = Math.Clamp(x, 0, MaxScrollX);
        y = Math.Clamp(y, 0, MaxScrollY);
        if (x == ScrollX && y == ScrollY)
            return;
        (ScrollX, ScrollY) = (x, y);
        Changed?.Invoke();
    }

    /// <summary>Changes the zoom keeping the frame under <paramref name="x"/> where it is.</summary>
    public void Zoom(double pixelsPerFrame, double x)
    {
        double frame = FrameAt(x);
        PixelsPerFrame = Math.Clamp(pixelsPerFrame, Math.Max(0.002, Smallest), MaxPixelsPerFrame);
        ScrollX = Math.Clamp(frame * PixelsPerFrame - x, 0, MaxScrollX);
        Changed?.Invoke();
    }

    public void Fit(int from, int to)
    {
        if (Width < 40)
            return;
        PixelsPerFrame = Math.Clamp((Width - 60) / Math.Max(1, to - from), 0.002, MaxPixelsPerFrame);
        ScrollX = Math.Clamp(from * PixelsPerFrame - 20, 0, MaxScrollX);
        Changed?.Invoke();
    }

    public void Show(int frame)
    {
        double x = X(frame);
        if (x < 0 || x > Width - 20)
            Scroll(frame * PixelsPerFrame - Width * 0.12, ScrollY);
    }
}
