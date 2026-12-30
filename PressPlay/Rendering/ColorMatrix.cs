using PressPlay.Effects;
using PressPlay.Models;

namespace PressPlay.Rendering;

/// <summary>
/// A 3×4 colour transform on 8-bit RGB. Everything that can be expressed as one is folded into a single
/// pass over the picture.
/// </summary>
public readonly struct ColorMatrix
{
    // Rows are the output channels R, G, B; columns the inputs R, G, B and a constant in 0…255.
    public readonly double RR, RG, RB, R0, GR, GG, GB, G0, BR, BG, BB, B0;

    public ColorMatrix(double rr, double rg, double rb, double r0, double gr, double gg, double gb, double g0, double br, double bg, double bb, double b0)
    {
        (RR, RG, RB, R0) = (rr, rg, rb, r0);
        (GR, GG, GB, G0) = (gr, gg, gb, g0);
        (BR, BG, BB, B0) = (br, bg, bb, b0);
    }

    public static readonly ColorMatrix Identity = new(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0);

    public static ColorMatrix Scale(double r, double g, double b) => new(r, 0, 0, 0, 0, g, 0, 0, 0, 0, b, 0);

    public bool IsIdentity =>
        Near(RR, 1) && Near(RG, 0) && Near(RB, 0) && Math.Abs(R0) < 0.05 &&
        Near(GR, 0) && Near(GG, 1) && Near(GB, 0) && Math.Abs(G0) < 0.05 &&
        Near(BR, 0) && Near(BG, 0) && Near(BB, 1) && Math.Abs(B0) < 0.05;

    private static bool Near(double a, double b) => Math.Abs(a - b) < 0.0005;

    /// <summary>This transform first, then <paramref name="n"/>.</summary>
    public ColorMatrix Then(in ColorMatrix n) => new(
        n.RR * RR + n.RG * GR + n.RB * BR, n.RR * RG + n.RG * GG + n.RB * BG, n.RR * RB + n.RG * GB + n.RB * BB, n.RR * R0 + n.RG * G0 + n.RB * B0 + n.R0,
        n.GR * RR + n.GG * GR + n.GB * BR, n.GR * RG + n.GG * GG + n.GB * BG, n.GR * RB + n.GG * GB + n.GB * BB, n.GR * R0 + n.GG * G0 + n.GB * B0 + n.G0,
        n.BR * RR + n.BG * GR + n.BB * BR, n.BR * RG + n.BG * GG + n.BB * BG, n.BR * RB + n.BG * GB + n.BB * BB, n.BR * R0 + n.BG * G0 + n.BB * B0 + n.B0);

    /// <summary>RGB → Y'CbCr with the given luma weights, all in the same 0…255 scale and chroma centred on 0.</summary>
    private static ColorMatrix ToYcc(double kr, double kb)
    {
        double kg = 1 - kr - kb;
        return new ColorMatrix(
            kr, kg, kb, 0,
            -kr / (2 * (1 - kb)), -kg / (2 * (1 - kb)), 0.5, 0,
            0.5, -kg / (2 * (1 - kr)), -kb / (2 * (1 - kr)), 0);
    }

    private static ColorMatrix FromYcc(double kr, double kb)
    {
        double kg = 1 - kr - kb;
        return new ColorMatrix(
            1, 0, 2 * (1 - kr), 0,
            1, -2 * kb * (1 - kb) / kg, -2 * kr * (1 - kr) / kg, 0,
            1, 2 * (1 - kb), 0, 0);
    }

    /// <summary>
    /// OpenCV decodes every video as if it were standard definition (BT.601). HD uses BT.709, so without
    /// this correction reds turn orange-ish and greens shift; a pure (200,16,46) came out as (181,0,41).
    /// </summary>
    public static ColorMatrix DecoderCorrection(MediaInfo info)
    {
        if (info.IsImage || info.PixelFormat.StartsWith("rgb", StringComparison.Ordinal) || info.PixelFormat.StartsWith("bgr", StringComparison.Ordinal) ||
            info.PixelFormat.StartsWith("gbr", StringComparison.Ordinal) || info.PixelFormat.StartsWith("gray", StringComparison.Ordinal) || info.PixelFormat.StartsWith("pal", StringComparison.Ordinal))
            return Identity;

        var matrix = info.ColorMatrix;
        if (matrix is "bt470bg" or "smpte170m" or "fcc")
            return Identity;

        if (matrix is "bt2020nc" or "bt2020c")
        {
            // Also bring the wider BT.2020 primaries into BT.709, approximated on gamma-encoded values.
            var gamut = new ColorMatrix(1.3, -0.24, -0.06, 0, -0.08, 1.1, -0.02, 0, -0.01, -0.07, 1.08, 0);
            return ToYcc(0.299, 0.114).Then(FromYcc(0.2627, 0.0593)).Then(gamut);
        }

        // Untagged files follow the usual convention: high definition means BT.709.
        bool isHd = matrix == "bt709" || Math.Max(info.CodedWidth, info.CodedHeight) >= 1280 || Math.Min(info.CodedWidth, info.CodedHeight) >= 720;
        return isHd ? ToYcc(0.299, 0.114).Then(FromYcc(0.2126, 0.0722)) : Identity;
    }

    /// <summary>All of a colour correction except its gamma, which isn't linear.</summary>
    public static ColorMatrix From(ColorCorrectionEffect effect)
    {
        var result = Identity;

        double warm = effect.Temperature / 100, tint = effect.Tint / 100;
        if (warm != 0 || tint != 0)
        {
            double r = 1 + 0.25 * warm + 0.08 * tint, g = 1 - 0.16 * tint, b = 1 - 0.25 * warm + 0.08 * tint;
            // Keep the brightness of a neutral grey.
            double y = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            result = result.Then(Scale(r / y, g / y, b / y));
        }

        double c = effect.Contrast, offset = 128 * (1 - c) + effect.Brightness;
        result = result.Then(new ColorMatrix(c, 0, 0, offset, 0, c, 0, offset, 0, 0, c, offset));

        double s = effect.Saturation;
        if (Math.Abs(s - 1) > 0.0001)
        {
            const double lr = 0.2126, lg = 0.7152, lb = 0.0722;
            result = result.Then(new ColorMatrix(
                lr * (1 - s) + s, lg * (1 - s), lb * (1 - s), 0,
                lr * (1 - s), lg * (1 - s) + s, lb * (1 - s), 0,
                lr * (1 - s), lg * (1 - s), lb * (1 - s) + s, 0));
        }

        double strength = effect.TintStrength;
        if (strength > 0.001)
        {
            var t = effect.TintColor;
            result = result.Then(Scale(
                1 - strength + strength * t.R / 255.0,
                1 - strength + strength * t.G / 255.0,
                1 - strength + strength * t.B / 255.0));
        }

        return result;
    }
}
