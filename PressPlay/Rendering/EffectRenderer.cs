using OpenCvSharp;
using PressPlay.Effects;
using PressPlay.Models;

namespace PressPlay.Rendering;

/// <summary>Applies the effects of a clip to its picture, before it is placed in the frame.</summary>
public static class EffectRenderer
{
    public static bool HasEffects(TrackItem item)
    {
        foreach (var effect in item.Effects)
            if (effect.IsActive)
                return true;
        return false;
    }

    /// <summary>
    /// Returns the processed picture. Decoded pictures are shared through the cache, so they are copied
    /// before being changed. Takes over the caller's reference to <paramref name="source"/>.
    /// </summary>
    public static PixelBuffer Apply(PixelBuffer source, TrackItem item, double sourceFrame)
    {
        if (!HasEffects(item))
            return source;

        var result = PixelBuffer.Rent(source.Width, source.Height);
        source.CopyTo(result);
        source.Dispose();

        // The mask goes first: nothing that follows may see the face it hides.
        foreach (var effect in item.Effects)
            if (effect is IdentityMaskEffect { IsActive: true } mask)
                ApplyMask(result, mask, sourceFrame);

        foreach (var effect in item.Effects)
            if (effect is ChromaKeyEffect { IsActive: true } key)
                PixelOps.ChromaKey(result, key);

        foreach (var effect in item.Effects)
            if (effect is ColorCorrectionEffect { IsActive: true } color)
            {
                PixelOps.ApplyMatrix(result, ColorMatrix.From(color));
                PixelOps.ApplyGamma(result, color.Gamma);
            }

        return result;
    }

    // ── Protecting identities ───────────────────────────────────────────────

    private static unsafe void ApplyMask(PixelBuffer picture, IdentityMaskEffect effect, double sourceFrame)
    {
        var region = effect.RegionAt(sourceFrame);
        int width = picture.Width, height = picture.Height;
        double w = Math.Clamp(region.Width, 0.005, 1.5) * width, h = Math.Clamp(region.Height, 0.005, 1.5) * height;
        double cx = region.X * width, cy = region.Y * height;

        // A little margin, so tracking that lags a frame behind doesn't uncover an edge.
        var box = effect.Invert
            ? new Rect(0, 0, width, height)
            : new Rect((int)Math.Floor(cx - w / 2) - 2, (int)Math.Floor(cy - h / 2) - 2, (int)Math.Ceiling(w) + 5, (int)Math.Ceiling(h) + 5)
                .Intersect(new Rect(0, 0, width, height));
        if (box.Width < 2 || box.Height < 2)
            return;

        using var whole = picture.AsMat();
        using var area = new Mat(whole, box);
        using var hidden = Hide(area, effect, w, h);
        using var mask = new Mat(box.Height, box.Width, MatType.CV_8UC1, effect.Invert ? Scalar.White : Scalar.Black);

        var ink = effect.Invert ? Scalar.Black : Scalar.White;
        if (effect.Shape == MaskShape.Ellipse)
        {
            // Drawn with 4 fractional bits so a slow track doesn't jump from pixel to pixel.
            const int shift = 4, unit = 1 << shift;
            Cv2.Ellipse(mask, new Point((cx - box.X) * unit, (cy - box.Y) * unit), new Size(Math.Max(1, w / 2 * unit), Math.Max(1, h / 2 * unit)),
                0, 0, 360, ink, -1, LineTypes.AntiAlias, shift);
        }
        else
        {
            Cv2.Rectangle(mask, new Rect((int)Math.Round(cx - box.X - w / 2), (int)Math.Round(cy - box.Y - h / 2), (int)Math.Round(w), (int)Math.Round(h)), ink, -1);
        }

        PixelOps.BlendMasked((byte*)area.Data, area.Step(), (byte*)hidden.Data, hidden.Step(), (byte*)mask.Data, mask.Step(), box.Width, box.Height);
    }

    /// <summary>
    /// The replacement picture. Detail is thrown away by averaging it into a handful of cells, not merely
    /// smeared: a light blur over a face or a number can be undone, an average of a thousand pixels cannot.
    /// </summary>
    private static Mat Hide(Mat area, IdentityMaskEffect effect, double regionWidth, double regionHeight)
    {
        if (effect.Mode == MaskMode.Solid)
            return new Mat(area.Size(), MatType.CV_8UC4, new Scalar(24, 20, 18, 255));

        // From 14 cells across the region at minimum strength down to 4.
        double cells = 14 - 10 * Math.Clamp(effect.Strength, 0, 1);
        double cell = Math.Max(4, Math.Max(regionWidth, regionHeight) / cells);
        var small = new Size(Math.Max(1, (int)Math.Round(area.Cols / cell)), Math.Max(1, (int)Math.Round(area.Rows / cell)));

        using var averaged = new Mat();
        Cv2.Resize(area, averaged, small, 0, 0, InterpolationFlags.Area);

        var result = new Mat();
        if (effect.Mode == MaskMode.Pixelate)
        {
            Cv2.Resize(averaged, result, area.Size(), 0, 0, InterpolationFlags.Nearest);
        }
        else
        {
            using var soft = new Mat();
            Cv2.GaussianBlur(averaged, soft, new Size(3, 3), 0, 0, BorderTypes.Replicate);
            Cv2.Resize(soft, result, area.Size(), 0, 0, InterpolationFlags.Cubic);
        }
        return result;
    }

    /// <summary>
    /// Finds the studio background by looking at the edges of the picture, where the presenter usually isn't.
    /// </summary>
    public static System.Windows.Media.Color? DetectKeyColor(PixelBuffer picture)
    {
        using var mat = picture.AsMat();
        using var small = new Mat();
        Cv2.Resize(mat, small, new Size(96, 54), 0, 0, InterpolationFlags.Area);

        var bins = new (double Weight, double B, double G, double R)[36];
        for (int y = 0; y < small.Rows; y++)
            for (int x = 0; x < small.Cols; x++)
            {
                bool edge = y < 12 || x < 14 || x >= small.Cols - 14;
                if (!edge)
                    continue;
                var p = small.At<Vec4b>(y, x);
                int max = Math.Max(p.Item0, Math.Max(p.Item1, p.Item2)), min = Math.Min(p.Item0, Math.Min(p.Item1, p.Item2));
                if (max < 40 || max - min < 40)
                    continue;
                double hue = max == p.Item2 ? (p.Item1 - p.Item0) / (double)(max - min)
                    : max == p.Item1 ? 2 + (p.Item0 - p.Item2) / (double)(max - min)
                    : 4 + (p.Item2 - p.Item1) / (double)(max - min);
                int bin = (int)((hue + 6) % 6 * 6) % 36;
                double weight = (max - min) / 255.0;
                bins[bin] = (bins[bin].Weight + weight, bins[bin].B + p.Item0 * weight, bins[bin].G + p.Item1 * weight, bins[bin].R + p.Item2 * weight);
            }

        int best = 0;
        for (int i = 1; i < bins.Length; i++)
            if (bins[i].Weight > bins[best].Weight)
                best = i;
        var (w, b, g, r) = bins[best];
        return w < 40 ? null : System.Windows.Media.Color.FromRgb((byte)(r / w), (byte)(g / w), (byte)(b / w));
    }

    /// <summary>
    /// Settings that spread the tones over the available range and neutralise a colour cast, using the
    /// "grey world" assumption with moderation.
    /// </summary>
    public static ColorCorrectionEffect AutoCorrect(PixelBuffer picture)
    {
        using var mat = picture.AsMat();
        using var small = new Mat();
        Cv2.Resize(mat, small, new Size(160, 90), 0, 0, InterpolationFlags.Area);

        var lumas = new List<double>(small.Rows * small.Cols);
        double sumR = 0, sumG = 0, sumB = 0;
        int count = 0;
        for (int y = 0; y < small.Rows; y++)
            for (int x = 0; x < small.Cols; x++)
            {
                var p = small.At<Vec4b>(y, x);
                double luma = 0.2126 * p.Item2 + 0.7152 * p.Item1 + 0.0722 * p.Item0;
                lumas.Add(luma);
                if (luma is > 20 and < 235)
                {
                    sumR += p.Item2;
                    sumG += p.Item1;
                    sumB += p.Item0;
                    count++;
                }
            }

        lumas.Sort();
        double low = lumas[(int)(lumas.Count * 0.01)], high = lumas[(int)(lumas.Count * 0.99)], median = lumas[lumas.Count / 2];
        var result = new ColorCorrectionEffect();
        if (high - low > 10)
        {
            result.Contrast = Math.Round(Math.Clamp(225 / (high - low), 1, 1.45), 2);
            double stretchedMiddle = ((low + high) / 2 - 128) * result.Contrast + 128;
            result.Brightness = Math.Round(Math.Clamp(126 - stretchedMiddle, -45, 45), 0);
            double newMedian = Math.Clamp((median - 128) * result.Contrast + 128 + result.Brightness, 5, 250) / 255;
            result.Gamma = Math.Round(Math.Clamp(Math.Log(0.45) / Math.Log(newMedian), 0.7, 1.2), 2);
        }

        if (count > 100)
        {
            double r = sumR / count, g = sumG / count, b = sumB / count, grey = (r + g + b) / 3;
            result.Temperature = Math.Round(Math.Clamp((b - r) / grey * 100, -35, 35), 0);
            result.Tint = Math.Round(Math.Clamp((g - (r + b) / 2) / grey * 120, -25, 25), 0);
        }
        return result;
    }
}
