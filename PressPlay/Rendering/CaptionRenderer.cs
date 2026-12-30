using PressPlay.Models;
using SkiaSharp;

namespace PressPlay.Rendering;

/// <summary>Draws burnt-in captions.</summary>
public sealed class CaptionRenderer : IDisposable
{
    private readonly record struct Key(string Text, int Width, int Height, double Size, double Margin, CaptionBackground Background, uint Ink, uint Box, bool Bold);

    private readonly FrameCache<Key> _pictures = new(32L * 1024 * 1024);
    private readonly Dictionary<Key, (int X, int Y)> _positions = new();

    public GraphicPicture? Render(string text, CaptionStyle style, int width, int height)
    {
        text = text.Trim();
        if (text.Length == 0)
            return null;

        static uint C(System.Windows.Media.Color c) => (uint)(c.A << 24 | c.R << 16 | c.G << 8 | c.B);
        var key = new Key(text, width, height, style.Size, style.BottomMargin, style.Background, C(style.TextColor), C(style.BoxColor), style.IsBold);
        lock (_positions)
            if (_positions.TryGetValue(key, out var at) && _pictures.Get(key) is { } cached)
                return new GraphicPicture(cached, at.X, at.Y);

        bool vertical = height > width * 1.1;
        // Tall screens are held close to the eye but are narrow: size the text from both sides.
        float size = (float)(Math.Min(height, width * 1.25) * Math.Clamp(style.Size, 1, 20) / 100);
        var font = new TextStyle("Segoe UI", style.IsBold ? 600 : 400, size, 1.32f);
        var lines = Balance(font, text, width * (vertical ? 0.86f : 0.78f));

        float padX = size * 0.34f, padY = size * 0.2f, line = font.LineHeight;
        float margin = (float)(height * Math.Clamp(vertical ? Math.Max(style.BottomMargin, 20) : style.BottomMargin, 0, 90) / 100);
        float bleed = size * 0.3f;
        int w = (int)Math.Ceiling(Math.Min(font.MaxWidth(lines), width * 1.5f) + 2 * (padX + bleed)), h = (int)Math.Ceiling(lines.Count * line + 2 * (padY + bleed));
        int x = (width - w) / 2, y = (int)Math.Round(height - margin - h + bleed);

        var picture = PixelBuffer.Rent(w, h);
        picture.Clear();
        using (var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul), picture.Pointer, picture.Stride))
            Draw(surface.Canvas, font, lines, key, w, bleed, padX, padY);

        _pictures.Add(key, picture);
        lock (_positions)
        {
            if (_positions.Count > 500)
                _positions.Clear();
            _positions[key] = (x, y);
        }
        return new GraphicPicture(picture, x, y);
    }

    private static void Draw(SKCanvas canvas, TextStyle font, List<string> lines, Key key, int width, float bleed, float padX, float padY)
    {
        float size = font.Size, line = font.LineHeight, mid = width / 2f;
        float Baseline(int i) => bleed + padY + i * line + (line + font.CapHeight) / 2;

        if (key.Background == CaptionBackground.Box)
        {
            // One shape for all lines, so overlapping translucent boxes don't show a darker seam.
            using var shape = new SKPath();
            for (int i = 0; i < lines.Count; i++)
            {
                float w = font.Measure(lines[i]) + 2 * padX;
                var box = SKRect.Create(mid - w / 2, bleed + i * line, w, line + 2 * padY);
                using var part = new SKPath();
                part.AddRoundRect(box, size * 0.12f, size * 0.12f);
                shape.Op(part, SKPathOp.Union, shape);
            }
            using var back = new SKPaint { Color = key.Box, IsAntialias = true };
            canvas.DrawPath(shape, back);
        }
        else if (key.Background == CaptionBackground.Outline)
        {
            using var edge = new SKPaint { Color = new SKColor(0, 0, 0, 235), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = size * 0.17f, StrokeJoin = SKStrokeJoin.Round };
            for (int i = 0; i < lines.Count; i++)
                font.Draw(canvas, lines[i], mid, Baseline(i), edge, SKTextAlign.Center);
        }

        using var ink = new SKPaint { Color = key.Ink, IsAntialias = true };
        if (key.Background == CaptionBackground.Shadow)
            ink.ImageFilter = SKImageFilter.CreateDropShadow(0, size * 0.05f, size * 0.09f, size * 0.09f, new SKColor(0, 0, 0, 230));
        for (int i = 0; i < lines.Count; i++)
            font.Draw(canvas, lines[i], mid, Baseline(i), ink, SKTextAlign.Center);
    }

    /// <summary>Lines of similar length are read faster than a long one followed by a single word.</summary>
    private static List<string> Balance(TextStyle font, string text, float maxWidth)
    {
        var best = font.Wrap(text, maxWidth);
        if (best.Count < 2 || text.Contains('\n'))
            return best;
        for (float width = maxWidth * 0.95f; width > maxWidth * 0.45f; width -= maxWidth * 0.05f)
        {
            var lines = font.Wrap(text, width);
            if (lines.Count > best.Count || font.MaxWidth(lines) > width)
                break;
            best = lines;
        }
        return best;
    }

    public void Dispose() => _pictures.Dispose();
}
