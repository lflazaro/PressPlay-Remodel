using System.Collections.Concurrent;
using System.Text;
using SkiaSharp;

namespace PressPlay.Rendering;

/// <summary>Font lookup with a cache shared by all threads.</summary>
internal static class Fonts
{
    private static readonly ConcurrentDictionary<(string Family, int Weight, bool Condensed, bool Italic), SKTypeface> Faces = new();
    private static readonly ConcurrentDictionary<(int CodePoint, int Weight), SKTypeface?> Fallbacks = new();

    public static SKTypeface Get(string family, int weight, bool condensed = false, bool isItalic = false) => Faces.GetOrAdd((family, weight, condensed, isItalic), k =>
        SKFontManager.Default.MatchFamily(k.Family, new SKFontStyle(k.Weight, (int)(k.Condensed ? SKFontStyleWidth.SemiCondensed : SKFontStyleWidth.Normal), k.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright))
        ?? SKTypeface.FromFamilyName("Segoe UI", new SKFontStyle(k.Weight, (int)SKFontStyleWidth.Normal, SKFontStyleSlant.Upright))
        ?? SKTypeface.Default);

    /// <summary>A font that has the character, for names in other alphabets.</summary>
    public static SKTypeface? Fallback(int codePoint, int weight) => Fallbacks.GetOrAdd((codePoint, weight), k =>
        SKFontManager.Default.MatchCharacter(null, new SKFontStyle(k.Weight, (int)SKFontStyleWidth.Normal, SKFontStyleSlant.Upright), null, k.CodePoint));
}

/// <summary>A font at a size, with measuring, wrapping and per-character fallback.</summary>
internal sealed class TextStyle
{
    private readonly record struct Run(string Text, SKTypeface Face);

    public SKTypeface Face { get; }
    public float Size { get; }
    public float Spacing { get; }
    public int Weight { get; }

    /// <summary>Height of a capital letter: what the eye uses to centre text in a box.</summary>
    public float CapHeight { get; }
    public float LineHeight { get; }

    public TextStyle(string family, int weight, float size, float lineHeight = 1.18f, float spacing = 0, bool condensed = false, bool isItalic = false)
    {
        Face = Fonts.Get(family, weight, condensed, isItalic);
        Weight = weight;
        Size = size;
        Spacing = spacing;
        using var font = Font(Face);
        CapHeight = font.Metrics.CapHeight > 0 ? font.Metrics.CapHeight : size * 0.7f;
        LineHeight = size * lineHeight;
    }

    private SKFont Font(SKTypeface face) => new(face, Size)
    {
        Edging = SKFontEdging.Antialias,
        Subpixel = true,
        Hinting = SKFontHinting.None,
        LinearMetrics = true
    };

    private List<Run> Split(string text)
    {
        var runs = new List<Run>();
        var builder = new StringBuilder();
        var current = Face;
        foreach (var rune in text.EnumerateRunes())
        {
            var face = Face.ContainsGlyph(rune.Value) || Rune.IsWhiteSpace(rune) ? Face : Fonts.Fallback(rune.Value, Weight) ?? Face;
            if (!ReferenceEquals(face, current) && builder.Length > 0)
            {
                runs.Add(new Run(builder.ToString(), current));
                builder.Clear();
            }
            current = face;
            builder.Append(rune.ToString());
        }
        if (builder.Length > 0)
            runs.Add(new Run(builder.ToString(), current));
        return runs;
    }

    public float Measure(string text)
    {
        if (text.Length == 0)
            return 0;
        float width = 0;
        foreach (var run in Split(text))
            using (var font = Font(run.Face))
                width += font.MeasureText(run.Text);
        return width + Spacing * Math.Max(0, text.Length - 1);
    }

    /// <summary>Draws one line. <paramref name="baseline"/> is the bottom of the letters.</summary>
    public void Draw(SKCanvas canvas, string text, float x, float baseline, SKPaint paint, SKTextAlign align = SKTextAlign.Left)
    {
        if (text.Length == 0)
            return;
        if (align != SKTextAlign.Left)
            x -= Measure(text) * (align == SKTextAlign.Center ? 0.5f : 1);

        foreach (var run in Split(text))
        {
            using var font = Font(run.Face);
            if (Spacing == 0)
            {
                canvas.DrawText(run.Text, x, baseline, SKTextAlign.Left, font, paint);
                x += font.MeasureText(run.Text);
                continue;
            }
            foreach (var rune in run.Text.EnumerateRunes())
            {
                var glyph = rune.ToString();
                canvas.DrawText(glyph, x, baseline, SKTextAlign.Left, font, paint);
                x += font.MeasureText(glyph) + Spacing;
            }
        }
    }

    public List<string> Wrap(string text, float maxWidth)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && Measure(candidate) > maxWidth)
                {
                    lines.Add(line);
                    line = word;
                }
                else
                {
                    line = candidate;
                }
            }
            lines.Add(line);
        }
        while (lines.Count > 1 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>The largest size, down to 55 %, at which the text fits in a number of lines.</summary>
    public static (TextStyle Style, List<string> Lines) Fit(Func<float, TextStyle> create, float size, string text, float maxWidth, int maxLines)
    {
        for (float scale = 1; ; scale -= 0.05f)
        {
            var style = create(size * scale);
            var lines = style.Wrap(text, maxWidth);
            bool fits = lines.Count <= maxLines && lines.All(l => style.Measure(l) <= maxWidth * 1.001f);
            if (fits || scale <= 0.56f)
                return (style, lines);
        }
    }

    public float MaxWidth(IEnumerable<string> lines) => lines.Select(Measure).DefaultIfEmpty(0).Max();
}
