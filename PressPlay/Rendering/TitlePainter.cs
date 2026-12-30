using PressPlay.Models;
using SkiaSharp;

namespace PressPlay.Rendering;

/// <summary>Draws the pieces of a design in its own measures. The title editor and the story use the same strokes.</summary>
internal static class TitlePainter
{
    private static SKColor Of(System.Windows.Media.Color c) => new(c.R, c.G, c.B, c.A);

    private static TextStyle StyleOf(TitleLayer layer) =>
        new(layer.Font, layer.IsBold ? 700 : 400, (float)Math.Max(1, layer.Size), (float)layer.LineHeight, (float)layer.Spacing, isItalic: layer.IsItalic);

    /// <summary>How tall a text gets when it is written in its width.</summary>
    public static double HeightOf(TitleLayer layer)
    {
        var style = StyleOf(layer);
        return Math.Max(1, style.Wrap(layer.Text, (float)layer.Width).Count) * style.LineHeight;
    }

    /// <summary>The narrowest box that keeps the lines of a text as they are.</summary>
    public static double WidthOf(TitleLayer layer)
    {
        var style = StyleOf(layer);
        return Math.Ceiling(style.MaxWidth(layer.Text.ReplaceLineEndings("\n").Split('\n')) + 2);
    }

    /// <summary>The space a layer takes, with its turn, its outline and its shadow.</summary>
    public static SKRect AreaOf(TitleLayer layer)
    {
        float outline = layer.Outline is null ? 0 : (float)layer.OutlineWidth;
        var box = new SKRect((float)layer.X, (float)layer.Y, (float)(layer.X + layer.Width), (float)(layer.Y + layer.Height));
        // Slanted letters and long tails stick out of their box.
        if (layer.Kind == TitleLayerKind.Text) box.Inflate((float)layer.Size * 0.18f, (float)layer.Size * 0.18f);
        box.Inflate(outline + 1, outline + 1);
        if (layer.Shadow is not null)
        {
            float blur = (float)layer.ShadowBlur * 1.6f + 1;
            var shadow = box;
            shadow.Inflate(blur, blur);
            shadow.Offset((float)layer.ShadowX, (float)layer.ShadowY);
            box.Union(shadow);
        }
        return layer.Rotation == 0 ? box : SKMatrix.CreateRotationDegrees((float)layer.Rotation, (float)layer.Center.X, (float)layer.Center.Y).MapRect(box);
    }

    /// <param name="scale">Pixels for each unit of the design, to load the pictures at their size.</param>
    public static void Draw(SKCanvas canvas, TitleLayer layer, FrameSource images, float scale)
    {
        if (layer.IsHidden || layer.Opacity <= 0 || layer.Width <= 0 || layer.Height <= 0)
            return;
        int saved = canvas.Save();
        if (layer.Rotation != 0) canvas.RotateDegrees((float)layer.Rotation, (float)layer.Center.X, (float)layer.Center.Y);
        using var shadow = layer.Shadow is { } dark ? SKImageFilter.CreateDropShadow((float)layer.ShadowX, (float)layer.ShadowY, (float)layer.ShadowBlur / 2, (float)layer.ShadowBlur / 2, Of(dark)) : null;
        // The outline and the filling cast one shadow and fade as one.
        using var group = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(Math.Clamp(layer.Opacity, 0, 1) * 255)), ImageFilter = shadow };
        if (shadow is not null || layer.Opacity < 1) canvas.SaveLayer(group);

        var box = new SKRect((float)layer.X, (float)layer.Y, (float)(layer.X + layer.Width), (float)(layer.Y + layer.Height));
        using var shader = GradientOf(layer, box);
        using var fill = new SKPaint { IsAntialias = true, Color = Of(layer.Fill), Shader = shader };
        using var line = layer.Outline is { } edge && layer.OutlineWidth > 0
            ? new SKPaint { IsAntialias = true, Color = Of(edge), Style = SKPaintStyle.Stroke, StrokeWidth = (float)layer.OutlineWidth, StrokeJoin = SKStrokeJoin.Round } : null;
        float corner = Math.Min((float)layer.Corner, Math.Min(box.Width, box.Height) / 2);
        switch (layer.Kind)
        {
            case TitleLayerKind.Text:
                // Behind the letters and twice as wide, so it doesn't eat them.
                if (line is not null)
                {
                    line.StrokeWidth *= 2;
                    Write(canvas, layer, box, line);
                }
                Write(canvas, layer, box, fill);
                break;

            case TitleLayerKind.Rectangle:
                canvas.DrawRoundRect(box, corner, corner, fill);
                if (line is not null) canvas.DrawRoundRect(box, corner, corner, line);
                break;

            case TitleLayerKind.Ellipse:
                canvas.DrawOval(box, fill);
                if (line is not null) canvas.DrawOval(box, line);
                break;

            case TitleLayerKind.Image:
                DrawImage(canvas, layer, box, corner, images, scale);
                if (line is not null) canvas.DrawRoundRect(box, corner, corner, line);
                break;
        }
        canvas.RestoreToCount(saved);
    }

    private static SKShader? GradientOf(TitleLayer layer, SKRect box)
    {
        if (layer.FillEnd is not { } end)
            return null;
        double angle = layer.FillAngle * Math.PI / 180, cos = Math.Cos(angle), sin = Math.Sin(angle);
        // Long enough for both colours to reach the corners.
        double half = (Math.Abs(box.Width * cos) + Math.Abs(box.Height * sin)) / 2;
        var from = new SKPoint((float)(box.MidX - cos * half), (float)(box.MidY - sin * half));
        var to = new SKPoint((float)(box.MidX + cos * half), (float)(box.MidY + sin * half));
        return SKShader.CreateLinearGradient(from, to, new[] { Of(layer.Fill), Of(end) }, SKShaderTileMode.Clamp);
    }

    private static void Write(SKCanvas canvas, TitleLayer layer, SKRect box, SKPaint paint)
    {
        var style = StyleOf(layer);
        var (x, align) = layer.Side switch { TextSide.Left => (box.Left, SKTextAlign.Left), TextSide.Right => (box.Right, SKTextAlign.Right), _ => (box.MidX, SKTextAlign.Center) };
        float baseline = box.Top + (style.LineHeight + style.CapHeight) / 2;
        foreach (var text in style.Wrap(layer.Text, box.Width))
        {
            style.Draw(canvas, text, x, baseline, paint, align);
            baseline += style.LineHeight;
        }
    }

    private static void DrawImage(SKCanvas canvas, TitleLayer layer, SKRect box, float corner, FrameSource images, float scale)
    {
        int saved = canvas.Save();
        using var shape = new SKRoundRect(box, corner);
        if (corner > 0) canvas.ClipRoundRect(shape, SKClipOperation.Intersect, true);
        if (layer.ImagePath.Length > 0 && System.IO.File.Exists(layer.ImagePath))
        {
            int width = Math.Clamp((int)Math.Round(box.Width * scale), 1, 8192), height = Math.Clamp((int)Math.Round(box.Height * scale), 1, 8192);
            using var picture = images.GetStill(layer.ImagePath, width, height);
            using var image = picture.AsImage();
            canvas.DrawImage(image, box, new SKSamplingOptions(SKFilterMode.Linear));
        }
        else
        {
            // Its place, so the design can still be recognised.
            using var gap = new SKPaint { Color = new SKColor(128, 134, 144, 110) };
            canvas.DrawRect(box, gap);
            using var cross = new SKPaint { Color = new SKColor(255, 255, 255, 120), StrokeWidth = Math.Max(1, box.Height / 90), IsAntialias = true };
            canvas.DrawLine(box.Left, box.Top, box.Right, box.Bottom, cross);
            canvas.DrawLine(box.Left, box.Bottom, box.Right, box.Top, cross);
        }
        canvas.RestoreToCount(saved);
    }
}
