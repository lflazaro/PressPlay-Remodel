using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using PressPlay.Models;
using SkiaSharp;

namespace PressPlay.Rendering;

/// <summary>A graphic rasterised for one moment, and where it goes in the output.</summary>
public sealed record GraphicPicture(PixelBuffer Buffer, int X, int Y) : IDisposable
{
    public void Dispose() => Buffer.Dispose();
}

/// <summary>
/// Draws the template graphics. Everything is laid out from the output size, so the same lower third
/// sits correctly on a 16:9 broadcast and on a vertical clip for a phone.
/// </summary>
public sealed partial class GraphicsRenderer : IDisposable
{
    /// <summary>Everything that changes how a graphic looks. Two equal keys give the same pixels.</summary>
    private readonly record struct LayoutKey(
        GraphicKind Kind, GraphicStyle Style, GraphicAnimation Animation, GraphicAnchor Anchor, string Title, string Subtitle, string Kicker,
        string ImagePath, TitleDesign? Design, double TextScale, uint Primary, uint Accent, uint Text, string HeadingFont, string BodyFont, int Width, int Height, int Length, double Fps);

    private readonly record struct PictureKey(LayoutKey Layout, int Moment);

    private sealed class Layout
    {
        public required SKRect Bounds;
        /// <summary>Canvas, appearance (0 hidden … 1 complete) and seconds since the graphic started.</summary>
        public required Action<SKCanvas, float, double> Draw;
        /// <summary>Until when it keeps moving by itself, apart from appearing and disappearing.</summary>
        public double MovesUntil;
    }

    private readonly FrameCache<PictureKey> _pictures = new(96L * 1024 * 1024);
    private readonly Dictionary<LayoutKey, Layout> _layouts = new();
    private readonly FrameSource _images;

    public GraphicsRenderer(FrameSource images) => _images = images;

    public void Dispose() => _pictures.Dispose();

    /// <summary>Seconds a graphic takes to appear, and again to disappear.</summary>
    public const double AnimationSeconds = 0.5;

    /// <summary>The space a graphic takes before it is moved or scaled, in output pixels.</summary>
    public SKRect BoundsOf(GraphicTrackItem item, BrandKit brand, int width, int height, double fps) => LayoutOf(item, brand, width, height, fps).Layout.Bounds;

    private (LayoutKey Key, Layout Layout) LayoutOf(GraphicTrackItem item, BrandKit brand, int width, int height, double fps)
    {
        static uint C(System.Windows.Media.Color c) => (uint)(c.A << 24 | c.R << 16 | c.G << 8 | c.B);
        var key = new LayoutKey(item.Kind, item.Style, item.Animation, item.Anchor, item.Title, item.Subtitle, item.Kicker,
            item.ImagePath.Length > 0 ? item.ImagePath : item.Kind == GraphicKind.Logo ? brand.LogoPath : "", item.Kind == GraphicKind.Design ? item.Design : null,
            item.TextScale, C(item.PrimaryColor ?? brand.PrimaryColor), C(item.AccentColor ?? brand.AccentColor), C(item.TextColor ?? brand.TextColor),
            brand.HeadingFont, brand.BodyFont, width, height, item.Length, fps);

        Layout layout;
        lock (_layouts)
        {
            if (!_layouts.TryGetValue(key, out layout!))
            {
                if (_layouts.Count > 200)
                    _layouts.Clear();
                _layouts[key] = layout = Build(key);
            }
        }
        return (key, layout);
    }

    public GraphicPicture? Render(GraphicTrackItem item, BrandKit brand, int width, int height, int localFrame, double fps)
    {
        var (key, layout) = LayoutOf(item, brand, width, height, fps);
        int x = (int)Math.Floor(layout.Bounds.Left), y = (int)Math.Floor(layout.Bounds.Top);
        int w = (int)Math.Ceiling(layout.Bounds.Right) - x, h = (int)Math.Ceiling(layout.Bounds.Bottom) - y;
        if (w <= 0 || h <= 0)
            return null;

        double seconds = localFrame / fps;
        float progress = Progress(item.Animation, localFrame, item.Length, fps);

        // While nothing moves every frame shares one picture.
        bool settled = progress >= 1 && seconds >= layout.MovesUntil;
        var pictureKey = new PictureKey(key, settled ? -1 : localFrame);
        var picture = _pictures.Get(pictureKey);
        if (picture is null)
        {
            picture = PixelBuffer.Rent(w, h);
            picture.Clear();
            using (var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul), picture.Pointer, picture.Stride))
            {
                surface.Canvas.Translate(-x, -y);
                layout.Draw(surface.Canvas, progress, settled ? double.MaxValue : seconds);
            }
            _pictures.Add(pictureKey, picture);
        }
        return new GraphicPicture(picture, x, y);
    }

    private static float Progress(GraphicAnimation animation, int frame, int length, double fps)
    {
        if (animation == GraphicAnimation.None)
            return 1;
        double frames = Math.Min(AnimationSeconds * fps, length / 3.0);
        double appearing = (frame + 1) / frames, disappearing = (length - frame) / frames;
        return (float)Math.Clamp(Math.Min(appearing, disappearing), 0, 1);
    }

    /// <summary>Slows down towards the end. <paramref name="from"/> and <paramref name="to"/> stagger the parts of a graphic.</summary>
    private static float Ease(float progress, float from = 0, float to = 1)
    {
        float t = Math.Clamp((progress - from) / (to - from), 0, 1);
        return 1 - MathF.Pow(1 - t, 3);
    }

    // ── Shared pieces ───────────────────────────────────────────────────────

    private readonly struct Sheet
    {
        public readonly LayoutKey Key;
        public readonly float W, H;
        /// <summary>One design pixel. Graphics are designed on a 1080-line screen.</summary>
        public readonly float U;
        public readonly bool IsVertical;
        public readonly SKColor Primary, Accent, Text;

        public Sheet(LayoutKey key)
        {
            Key = key;
            (W, H) = (key.Width, key.Height);
            IsVertical = H > W * 1.1f;
            U = Math.Min(W, H) / 1080f * (IsVertical ? 1.12f : 1) * (float)Math.Clamp(key.TextScale, 0.3, 4);
            (Primary, Accent, Text) = (key.Primary, key.Accent, key.Text);
        }

        public float SideMargin => W * 0.06f;
        /// <summary>Phones cover the bottom of vertical video with their own buttons and captions.</summary>
        public float BottomMargin => H * (IsVertical ? 0.22f : 0.1f);
        public float TopMargin => H * (IsVertical ? 0.1f : 0.07f);

        public TextStyle Heading(float size, int weight = 700, float spacing = 0) => new(Key.HeadingFont, weight, size, 1.12f, spacing);
        public TextStyle Body(float size, int weight = 600, float line = 1.28f) => new(Key.BodyFont, weight, size, line);

        public SKRect Place(GraphicAnchor anchor, GraphicAnchor standard, float width, float height)
        {
            if (anchor == GraphicAnchor.Auto)
                anchor = standard;
            float x = anchor switch
            {
                GraphicAnchor.BottomLeft or GraphicAnchor.TopLeft => SideMargin,
                GraphicAnchor.BottomRight or GraphicAnchor.TopRight => W - SideMargin - width,
                _ => (W - width) / 2
            };
            float y = anchor switch
            {
                GraphicAnchor.TopLeft or GraphicAnchor.TopCenter or GraphicAnchor.TopRight => TopMargin,
                GraphicAnchor.Center => (H - height) / 2,
                _ => H - BottomMargin - height
            };
            return SKRect.Create(MathF.Round(x), MathF.Round(y), MathF.Ceiling(width), MathF.Ceiling(height));
        }
    }

    private static SKPaint Fill(SKColor color) => new() { Color = color, IsAntialias = true };

    private static SKPaint ShadowedText(SKColor color, float unit) => new()
    {
        Color = color,
        IsAntialias = true,
        ImageFilter = SKImageFilter.CreateDropShadow(0, 2 * unit, 5 * unit, 5 * unit, new SKColor(0, 0, 0, 190))
    };

    /// <summary>Black or white, whichever reads better on a background.</summary>
    private static SKColor ReadableOn(SKColor background, SKColor preferred)
    {
        static double L(SKColor c)
        {
            static double Linear(byte v) => Math.Pow(v / 255.0, 2.2);
            return 0.2126 * Linear(c.Red) + 0.7152 * Linear(c.Green) + 0.0722 * Linear(c.Blue);
        }
        double contrast = (Math.Max(L(background), L(preferred)) + 0.05) / (Math.Min(L(background), L(preferred)) + 0.05);
        return contrast >= 3 ? preferred : L(background) > 0.35 ? new SKColor(16, 18, 22) : SKColors.White;
    }

    /// <summary>Draws one part of a graphic while it appears. The part itself doesn't need to know how.</summary>
    private static void Appear(SKCanvas canvas, GraphicAnimation animation, SKRect area, float amount, float unit, Action draw)
    {
        if (amount <= 0)
            return;
        if (amount >= 1)
        {
            draw();
            return;
        }

        int saved = canvas.Save();
        switch (animation)
        {
            case GraphicAnimation.Wipe:
                canvas.ClipRect(new SKRect(area.Left - 12 * unit, area.Top - 40 * unit, area.Left + area.Width * amount, area.Bottom + 40 * unit), SKClipOperation.Intersect, true);
                break;
            case GraphicAnimation.Slide:
                canvas.Translate(-(1 - amount) * 70 * unit, 0);
                goto case GraphicAnimation.Fade;
            case GraphicAnimation.Fade:
            {
                using var layer = new SKPaint { Color = SKColors.White.WithAlpha((byte)(amount * 255)) };
                canvas.SaveLayer(layer);
                break;
            }
        }
        draw();
        canvas.RestoreToCount(saved);
    }

    private static SKRect Around(SKRect area, float padding) => SKRect.Inflate(area, padding, padding);

    private Layout Build(LayoutKey key)
    {
        var s = new Sheet(key);
        return key.Kind switch
        {
            GraphicKind.LowerThird => LowerThird(s),
            GraphicKind.Location => Location(s),
            GraphicKind.Headline => Headline(s),
            GraphicKind.Ticker => Ticker(s),
            GraphicKind.Quote => Quote(s),
            GraphicKind.KeyFigure => KeyFigure(s),
            GraphicKind.BulletList => BulletList(s),
            GraphicKind.SourceCredit => SourceCredit(s),
            GraphicKind.Tag => Tag(s),
            GraphicKind.Title => Title(s),
            GraphicKind.Credits => Credits(s),
            GraphicKind.Logo => Logo(s),
            GraphicKind.Design => Design(s),
            _ => new Layout { Bounds = SKRect.Empty, Draw = (_, _, _) => { } }
        };
    }

    // ── Templates ───────────────────────────────────────────────────────────

    private static Layout LowerThird(Sheet s)
    {
        float u = s.U, maxWidth = s.W - 2 * s.SideMargin - 70 * u;
        var (name, nameLines) = TextStyle.Fit(z => s.Heading(z), 50 * u, s.Key.Title, maxWidth, 2);
        var (role, roleLines) = TextStyle.Fit(z => s.Body(z), 31 * u, s.Key.Subtitle, maxWidth, 2);
        bool hasRole = s.Key.Subtitle.Trim().Length > 0;

        float padX = 26 * u, padY = 17 * u, bar = 10 * u;
        float nameW = name.MaxWidth(nameLines) + padX * 2, nameH = name.CapHeight + (nameLines.Count - 1) * name.LineHeight + padY * 2;
        float roleW = hasRole ? role.MaxWidth(roleLines) + padX * 2 : 0, roleH = hasRole ? role.CapHeight + (roleLines.Count - 1) * role.LineHeight + padY * 1.5f : 0;
        var animation = s.Key.Animation;

        void Lines(SKCanvas canvas, TextStyle style, List<string> lines, float x, float top, SKPaint paint)
        {
            for (int i = 0; i < lines.Count; i++)
                style.Draw(canvas, lines[i], x, top + style.CapHeight + i * style.LineHeight, paint);
        }

        switch (s.Key.Style)
        {
            case GraphicStyle.Line:
            {
                float gap = 15 * u, rule = 4 * u;
                float height = name.CapHeight + (nameLines.Count - 1) * name.LineHeight + (hasRole ? gap * 2 + rule + role.CapHeight + (roleLines.Count - 1) * role.LineHeight : gap + rule);
                float width = Math.Max(nameW, roleW) - padX * 2;
                var box = s.Place(s.Key.Anchor, GraphicAnchor.BottomLeft, width, height);
                float ruleTop = box.Top + name.CapHeight + (nameLines.Count - 1) * name.LineHeight + gap;
                return new Layout
                {
                    Bounds = Around(box, 24 * u),
                    Draw = (canvas, p, _) =>
                    {
                        using var text = ShadowedText(s.Text, u);
                        using var accent = Fill(s.Accent);
                        canvas.DrawRect(box.Left, ruleTop, box.Width * Ease(p, 0, 0.7f), rule, accent);
                        Appear(canvas, animation, new SKRect(box.Left, box.Top, box.Right, ruleTop), Ease(p, 0.15f, 0.85f), u, () => Lines(canvas, name, nameLines, box.Left, box.Top, text));
                        if (hasRole)
                            Appear(canvas, animation, new SKRect(box.Left, ruleTop + rule, box.Right, box.Bottom), Ease(p, 0.3f, 1), u, () => Lines(canvas, role, roleLines, box.Left, ruleTop + rule + gap, text));
                    }
                };
            }

            case GraphicStyle.Glass:
            {
                float gap = hasRole ? 13 * u : 0;
                float width = Math.Max(nameW, roleW) + bar, height = padY * 2 + name.CapHeight + (nameLines.Count - 1) * name.LineHeight + (hasRole ? gap + role.CapHeight + (roleLines.Count - 1) * role.LineHeight : 0) + 6 * u;
                var box = s.Place(s.Key.Anchor, GraphicAnchor.BottomLeft, width, height);
                return new Layout
                {
                    Bounds = Around(box, 20 * u),
                    Draw = (canvas, p, _) => Appear(canvas, animation, box, Ease(p, 0, 0.9f), u, () =>
                    {
                        using var panel = Fill(s.Primary.WithAlpha(205));
                        using var accent = Fill(s.Accent);
                        using var text = Fill(ReadableOn(s.Primary, s.Text));
                        using var soft = Fill(ReadableOn(s.Primary, s.Text).WithAlpha(215));
                        canvas.DrawRoundRect(box, 9 * u, 9 * u, panel);
                        canvas.DrawRoundRect(box.Left + 14 * u, box.Top + 15 * u, 6 * u, (box.Height - 30 * u) * Ease(p, 0.3f, 1), 3 * u, 3 * u, accent);
                        float x = box.Left + padX + bar, y = box.Top + padY + 3 * u;
                        Lines(canvas, name, nameLines, x, y, text);
                        if (hasRole)
                            Lines(canvas, role, roleLines, x, y + name.CapHeight + (nameLines.Count - 1) * name.LineHeight + gap + 3 * u, soft);
                    })
                };
            }

            case GraphicStyle.Split:
            {
                float indent = hasRole ? 22 * u : 0;
                var box = s.Place(s.Key.Anchor, GraphicAnchor.BottomLeft, Math.Max(nameW, roleW + indent), nameH + roleH);
                var first = SKRect.Create(box.Left, box.Top, nameW, nameH);
                var second = SKRect.Create(box.Left + indent, first.Bottom, roleW, roleH);
                return new Layout
                {
                    Bounds = Around(box, 16 * u),
                    Draw = (canvas, p, _) =>
                    {
                        if (hasRole)
                            Appear(canvas, animation, second, Ease(p, 0.25f, 1), u, () =>
                            {
                                using var back = Fill(s.Primary);
                                using var text = Fill(ReadableOn(s.Primary, s.Text));
                                canvas.DrawRect(second, back);
                                Lines(canvas, role, roleLines, second.Left + padX, second.Top + padY * 0.75f, text);
                            });
                        Appear(canvas, animation, first, Ease(p, 0, 0.75f), u, () =>
                        {
                            using var back = Fill(s.Accent);
                            using var text = Fill(ReadableOn(s.Accent, s.Text));
                            canvas.DrawRect(first, back);
                            Lines(canvas, name, nameLines, first.Left + padX, first.Top + padY, text);
                        });
                    }
                };
            }

            default:
            {
                var box = s.Place(s.Key.Anchor, GraphicAnchor.BottomLeft, bar + Math.Max(nameW, roleW), nameH + roleH);
                var first = SKRect.Create(box.Left + bar, box.Top, nameW, nameH);
                var second = SKRect.Create(box.Left + bar, first.Bottom, roleW, roleH);
                return new Layout
                {
                    Bounds = Around(box, 16 * u),
                    Draw = (canvas, p, _) =>
                    {
                        float grow = animation == GraphicAnimation.None ? 1 : Ease(p, 0, 0.5f);
                        using (var accent = Fill(s.Accent))
                            canvas.DrawRect(box.Left, box.Bottom - box.Height * grow, bar, box.Height * grow, accent);
                        Appear(canvas, animation, first, Ease(p, 0.15f, 0.85f), u, () =>
                        {
                            using var back = Fill(s.Primary);
                            using var text = Fill(ReadableOn(s.Primary, s.Text));
                            canvas.DrawRect(first, back);
                            Lines(canvas, name, nameLines, first.Left + padX, first.Top + padY, text);
                        });
                        if (hasRole)
                            Appear(canvas, animation, second, Ease(p, 0.35f, 1), u, () =>
                            {
                                using var back = Fill(new SKColor(245, 245, 243));
                                using var text = Fill(new SKColor(22, 24, 30));
                                canvas.DrawRect(second, back);
                                Lines(canvas, role, roleLines, second.Left + padX, second.Top + padY * 0.75f, text);
                            });
                    }
                };
            }
        }
    }

    private static Layout Location(Sheet s)
    {
        float u = s.U, h = 58 * u, pad = 18 * u;
        var place = s.Heading(30 * u, 700, 0.8f * u);
        var date = s.Body(25 * u, 600);
        var title = s.Key.Title.ToUpperInvariant();
        bool hasDate = s.Key.Subtitle.Trim().Length > 0;
        float pin = 26 * u;
        float placeW = pad + pin + 10 * u + place.Measure(title) + pad, dateW = hasDate ? date.Measure(s.Key.Subtitle) + pad * 2 : 0;
        var box = s.Place(s.Key.Anchor, GraphicAnchor.TopLeft, placeW + dateW, h);
        var first = SKRect.Create(box.Left, box.Top, placeW, h);
        var second = SKRect.Create(first.Right, box.Top, dateW, h);
        return new Layout
        {
            Bounds = Around(box, 12 * u),
            Draw = (canvas, p, _) =>
            {
                if (hasDate)
                    Appear(canvas, s.Key.Animation, second, Ease(p, 0.35f, 1), u, () =>
                    {
                        using var back = Fill(new SKColor(245, 245, 243));
                        using var text = Fill(new SKColor(22, 24, 30));
                        canvas.DrawRect(second, back);
                        date.Draw(canvas, s.Key.Subtitle, second.Left + pad, second.MidY + date.CapHeight / 2, text);
                    });
                Appear(canvas, s.Key.Animation, first, Ease(p, 0, 0.8f), u, () =>
                {
                    using var back = Fill(s.Primary);
                    using var accent = Fill(s.Accent);
                    using var text = Fill(ReadableOn(s.Primary, s.Text));
                    canvas.DrawRect(first, back);
                    float cx = first.Left + pad + pin / 2, cy = first.MidY - 3 * u, r = 9.5f * u;
                    using var drop = new SKPath();
                    drop.AddArc(new SKRect(cx - r, cy - r, cx + r, cy + r), 150, 240);
                    drop.LineTo(cx, cy + r * 2.05f);
                    drop.Close();
                    canvas.DrawPath(drop, accent);
                    canvas.DrawCircle(cx, cy, r * 0.38f, back);
                    place.Draw(canvas, title, first.Left + pad + pin + 10 * u, first.MidY + place.CapHeight / 2, text);
                });
            }
        };
    }

    private static Layout Headline(Sheet s)
    {
        var look = s.Key.Style;
        bool isPanel = look == GraphicStyle.Glass, isLine = look == GraphicStyle.Line, isSplit = look == GraphicStyle.Split;
        float u = s.U, padY = 26 * u, inset = isPanel ? 34 * u : 0, left = s.SideMargin + inset, width = s.W - 2 * left;
        var kicker = s.Heading((isLine || isPanel ? 28 : 32) * u, 700, 1.6f * u);
        var (title, lines) = TextStyle.Fit(z => s.Heading(z), (s.IsVertical ? 66 : 60) * u, s.Key.Title, width, s.IsVertical ? 4 : 2);
        var (sub, subLines) = TextStyle.Fit(z => s.Body(z), 31 * u, s.Key.Subtitle, width, 2);
        bool hasKicker = s.Key.Kicker.Trim().Length > 0, hasSub = s.Key.Subtitle.Trim().Length > 0;
        var label = s.Key.Kicker.ToUpperInvariant();

        // Block and split hang the kicker on top of the band; the other two write it inside.
        bool hangs = !isLine && !isPanel;
        float kickerH = hasKicker ? hangs ? 56 * u : kicker.CapHeight + 26 * u : 0;
        float titleH = title.CapHeight + (lines.Count - 1) * title.LineHeight, subH = hasSub ? sub.CapHeight + (subLines.Count - 1) * sub.LineHeight : 0;
        float bandH = padY * 2 + titleH + (hangs ? 0 : kickerH) + (hasSub ? isSplit ? 38 * u + subH : 34 * u + subH : 0);
        bool top = s.Key.Anchor is GraphicAnchor.TopLeft or GraphicAnchor.TopCenter or GraphicAnchor.TopRight;
        float above = hangs ? kickerH : 0;
        float bottom = s.Key.Anchor == GraphicAnchor.Center ? (s.H + bandH + above) / 2 : top ? s.TopMargin + above + bandH : s.H - (s.IsVertical ? s.BottomMargin : s.H * 0.075f);
        var band = new SKRect(isPanel ? s.SideMargin : 0, MathF.Round(bottom - bandH), isPanel ? s.W - s.SideMargin : s.W, MathF.Round(bottom));
        var tag = SKRect.Create(left, band.Top - kickerH, kicker.Measure(label) + 44 * u, kickerH);
        float fade = isLine ? 90 * u : 0;

        return new Layout
        {
            Bounds = new SKRect(0, band.Top - above - fade - 4 * u, s.W, band.Bottom + Math.Max(fade, 8 * u)),
            Draw = (canvas, p, _) =>
            {
                Appear(canvas, isLine && s.Key.Animation == GraphicAnimation.Wipe ? GraphicAnimation.Fade : s.Key.Animation, band, Ease(p, 0, 0.8f), u, () =>
                {
                    var paper = isSplit ? s.Accent : s.Primary;
                    var ink = isLine ? s.Text : ReadableOn(paper, s.Text);
                    using var back = Fill(isSplit ? s.Accent : s.Primary.WithAlpha(isPanel ? (byte)205 : (byte)245));
                    using var accent = Fill(s.Accent);
                    using var text = isLine ? ShadowedText(ink, u) : Fill(ink);
                    using var soft = isLine ? ShadowedText(ink, u) : Fill(ReadableOn(s.Primary, s.Text).WithAlpha(215));

                    float y = band.Top + padY;
                    switch (look)
                    {
                        case GraphicStyle.Line:
                        {
                            // Only a soft shade, so the picture stays in view.
                            using var shader = SKShader.CreateLinearGradient(new SKPoint(0, band.Top - fade), new SKPoint(0, band.Bottom + fade),
                                new[] { new SKColor(0, 0, 0, 0), new SKColor(0, 0, 0, 120), new SKColor(0, 0, 0, 120), new SKColor(0, 0, 0, 0) }, new[] { 0, 0.35f, 0.72f, 1 }, SKShaderTileMode.Clamp);
                            using var shade = new SKPaint { Shader = shader };
                            canvas.DrawRect(new SKRect(0, band.Top - fade, s.W, band.Bottom + fade), shade);
                            canvas.DrawRect(left - 26 * u, y, 6 * u, (bandH - 2 * padY) * Ease(p, 0.2f, 1), accent);
                            break;
                        }
                        case GraphicStyle.Glass:
                            canvas.DrawRoundRect(band, 12 * u, 12 * u, back);
                            canvas.DrawRoundRect(band.Left + 14 * u, y, 6 * u, (bandH - 2 * padY) * Ease(p, 0.2f, 1), 3 * u, 3 * u, accent);
                            break;
                        case GraphicStyle.Split:
                        {
                            float cut = band.Top + padY * 2 + titleH;
                            canvas.DrawRect(new SKRect(0, band.Top, s.W, cut), back);
                            using var second = Fill(s.Primary);
                            canvas.DrawRect(new SKRect(0, cut, s.W, band.Bottom), second);
                            break;
                        }
                        default:
                            canvas.DrawRect(band, back);
                            canvas.DrawRect(band.Left, band.Bottom, band.Width, 6 * u, accent);
                            break;
                    }

                    if (hasKicker && !hangs)
                    {
                        using var colored = isLine ? ShadowedText(ink, u) : Fill(ReadableOn(s.Primary, s.Accent));
                        kicker.Draw(canvas, label, left, y + kicker.CapHeight, colored);
                        y += kickerH;
                    }
                    for (int i = 0; i < lines.Count; i++)
                        title.Draw(canvas, lines[i], left, y + title.CapHeight + i * title.LineHeight, text);
                    y += titleH + (isSplit ? padY + 19 * u : 34 * u);
                    for (int i = 0; hasSub && i < subLines.Count; i++)
                        sub.Draw(canvas, subLines[i], left, y + sub.CapHeight + i * sub.LineHeight, soft);
                });
                if (hasKicker && hangs)
                    Appear(canvas, s.Key.Animation, tag, Ease(p, 0.35f, 1), u, () =>
                    {
                        var paper = isSplit ? s.Primary : s.Accent;
                        using var back = Fill(paper);
                        using var text = Fill(ReadableOn(paper, s.Text));
                        canvas.DrawRect(tag, back);
                        kicker.Draw(canvas, label, tag.Left + 22 * u, tag.MidY + kicker.CapHeight / 2, text);
                    });
            }
        };
    }

    private static Layout Ticker(Sheet s)
    {
        float u = s.U, h = 66 * u;
        var label = s.Key.Kicker.ToUpperInvariant();
        var labelStyle = s.Heading(29 * u, 700, 1.2f * u);
        var style = s.Body(31 * u, 600);
        float labelW = label.Trim().Length > 0 ? labelStyle.Measure(label) + 48 * u : 0;
        var items = s.Key.Title.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        float gap = 62 * u;
        var widths = items.Select(style.Measure).ToArray();
        float total = widths.Sum() + gap * items.Length;
        float bottom = s.IsVertical ? s.H - s.BottomMargin : s.H * 0.965f;
        var strip = new SKRect(0, bottom - h, s.W, bottom);
        float speed = 165 * u;

        return new Layout
        {
            Bounds = strip,
            MovesUntil = double.MaxValue,
            Draw = (canvas, p, seconds) =>
            {
                float shown = Ease(p);
                canvas.Save();
                canvas.ClipRect(new SKRect(strip.Left, strip.Bottom - strip.Height * shown, strip.Right, strip.Bottom));
                using var back = Fill(s.Primary.WithAlpha(238));
                using var accent = Fill(s.Accent);
                using var text = Fill(ReadableOn(s.Primary, s.Text));
                canvas.DrawRect(strip, back);

                if (total > 0)
                {
                    // Starts entering from the right and repeats without a gap for as long as the clip lasts.
                    float x = s.W - (float)(seconds * speed);
                    if (x < 0)
                        x = -(-x % total);
                    float baseline = strip.MidY + style.CapHeight / 2;
                    while (x < s.W)
                        for (int i = 0; i < items.Length; i++)
                        {
                            if (x < s.W && x + widths[i] > labelW)
                                style.Draw(canvas, items[i], x, baseline, text);
                            x += widths[i] + gap;
                            if (x - gap / 2 > labelW && x - gap / 2 < s.W)
                                canvas.DrawRect(x - gap / 2 - 5 * u, strip.MidY - 5 * u, 10 * u, 10 * u, accent);
                        }
                }

                if (labelW > 0)
                {
                    using var labelText = Fill(ReadableOn(s.Accent, s.Text));
                    canvas.DrawRect(0, strip.Top, labelW, h, accent);
                    labelStyle.Draw(canvas, label, 24 * u, strip.MidY + labelStyle.CapHeight / 2, labelText);
                }
                canvas.Restore();
            }
        };
    }

    private static Layout Quote(Sheet s)
    {
        float u = s.U, pad = 64 * u;
        float width = s.IsVertical ? s.W - 2 * s.SideMargin : Math.Min(s.W - 2 * s.SideMargin, 1240 * u);
        var words = s.Key.Title.Trim().Trim('"', '“', '”', '«', '»');
        var (quote, lines) = TextStyle.Fit(z => s.Body(z, 600, 1.3f), 56 * u, words, width - pad * 2, s.IsVertical ? 9 : 5);
        var author = s.Heading(36 * u);
        var role = s.Body(28 * u, 400);
        var mark = s.Heading(190 * u);
        bool hasAuthor = s.Key.Kicker.Trim().Length > 0, hasRole = s.Key.Subtitle.Trim().Length > 0;

        float top = 132 * u;
        float height = top + quote.CapHeight + (lines.Count - 1) * quote.LineHeight + (hasAuthor || hasRole ? 54 * u : 0) + (hasAuthor ? 40 * u : 0) + (hasRole ? 42 * u : 0) + pad * 0.9f;
        var box = s.Place(s.Key.Anchor, GraphicAnchor.Center, width, height);

        return new Layout
        {
            Bounds = Around(box, 20 * u),
            Draw = (canvas, p, _) => Appear(canvas, s.Key.Animation == GraphicAnimation.Wipe ? GraphicAnimation.Fade : s.Key.Animation, box, Ease(p, 0, 0.8f), u, () =>
            {
                using var back = Fill(s.Primary.WithAlpha(s.Key.Style == GraphicStyle.Glass ? (byte)190 : (byte)232));
                using var accent = Fill(s.Accent);
                using var text = Fill(ReadableOn(s.Primary, s.Text));
                using var soft = Fill(ReadableOn(s.Primary, s.Text).WithAlpha(200));
                canvas.DrawRect(box, back);
                canvas.DrawRect(box.Left, box.Top, 10 * u, box.Height * Ease(p, 0.2f, 1), accent);
                mark.Draw(canvas, "“", box.Left + pad - 10 * u, box.Top + 168 * u, accent);
                float y = box.Top + top + quote.CapHeight;
                foreach (var line in lines)
                {
                    quote.Draw(canvas, line, box.Left + pad, y, text);
                    y += quote.LineHeight;
                }
                y += 54 * u + (hasAuthor ? author.CapHeight : role.CapHeight) - quote.LineHeight;
                if (hasAuthor)
                {
                    author.Draw(canvas, s.Key.Kicker, box.Left + pad, y, text);
                    y += 42 * u;
                }
                if (hasRole)
                    role.Draw(canvas, s.Key.Subtitle, box.Left + pad, y, soft);
            })
        };
    }

    [GeneratedRegex(@"^(\D*?)(-?\d[\d.,\u00A0\u202F ]*\d|\d)(.*)$", RegexOptions.Singleline)]
    private static partial Regex FigurePattern();

    /// <summary>
    /// The figure while it counts up, keeping its own separators and unit, or null if the text isn't a number.
    /// </summary>
    internal static string? CountUp(string figure, double amount)
    {
        var match = FigurePattern().Match(figure);
        if (!match.Success)
            return null;
        var number = match.Groups[2].Value;

        // The last separator is a decimal mark only if it isn't followed by exactly three digits.
        int mark = number.LastIndexOfAny(new[] { '.', ',' });
        int decimals = mark >= 0 && number.Length - mark - 1 != 3 ? number.Length - mark - 1 : 0;
        var digits = new string(number.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length is 0 or > 15)
            return null;

        long shown = (long)Math.Round(long.Parse(digits, CultureInfo.InvariantCulture) * Math.Clamp(amount, 0, 1));
        var text = shown.ToString(CultureInfo.InvariantCulture).PadLeft(decimals + 1, '0');

        // Put the digits back into the original pattern, right to left.
        var result = new System.Text.StringBuilder();
        int d = text.Length - 1;
        for (int i = number.Length - 1; i >= 0 && d >= 0; i--)
            result.Insert(0, char.IsAsciiDigit(number[i]) ? text[d--] : number[i]);
        return match.Groups[1].Value + result.ToString().TrimStart('.', ',', ' ', '\u00A0', '\u202F') + match.Groups[3].Value;
    }

    private static Layout KeyFigure(Sheet s)
    {
        float u = s.U, pad = 60 * u, available = s.W - 2 * s.SideMargin - pad * 2;
        var (figure, _) = TextStyle.Fit(z => s.Heading(z), 230 * u, s.Key.Title, available, 1);
        float figureW = figure.Measure(s.Key.Title);
        float textW = Math.Min(available, Math.Max(figureW, 720 * u));
        var (caption, lines) = TextStyle.Fit(z => s.Body(z, 600), 46 * u, s.Key.Subtitle, textW, 3);
        var source = s.Body(24 * u, 400);
        bool hasCaption = s.Key.Subtitle.Trim().Length > 0, hasSource = s.Key.Kicker.Trim().Length > 0;

        float width = Math.Max(figureW, Math.Max(caption.MaxWidth(lines), hasSource ? source.Measure(s.Key.Kicker) : 0)) + pad * 2;
        float height = pad * 2 + figure.CapHeight + (hasCaption ? 44 * u + caption.CapHeight + (lines.Count - 1) * caption.LineHeight : 0) + (hasSource ? 48 * u : 0);
        var box = s.Place(s.Key.Anchor, GraphicAnchor.Center, width, height);
        const double counting = 1.1;
        bool counts = CountUp(s.Key.Title, 1) is not null;

        return new Layout
        {
            Bounds = Around(box, 20 * u),
            MovesUntil = counts ? counting : 0,
            Draw = (canvas, p, seconds) => Appear(canvas, s.Key.Animation == GraphicAnimation.Wipe ? GraphicAnimation.Fade : s.Key.Animation, box, Ease(p, 0, 0.8f), u, () =>
            {
                using var back = Fill(s.Primary.WithAlpha(s.Key.Style == GraphicStyle.Glass ? (byte)190 : (byte)236));
                using var accent = Fill(s.Accent);
                using var text = Fill(ReadableOn(s.Primary, s.Text));
                using var soft = Fill(ReadableOn(s.Primary, s.Text).WithAlpha(185));
                canvas.DrawRect(box, back);
                canvas.DrawRect(box.Left, box.Bottom - 10 * u, box.Width * Ease(p, 0.2f, 1), 10 * u, accent);
                float y = box.Top + pad + figure.CapHeight;
                var shown = counts && seconds < counting ? CountUp(s.Key.Title, Ease((float)(seconds / counting))) ?? s.Key.Title : s.Key.Title;
                figure.Draw(canvas, shown, box.Left + pad, y, text);
                y += 44 * u + caption.CapHeight;
                if (hasCaption)
                    foreach (var line in lines)
                    {
                        caption.Draw(canvas, line, box.Left + pad, y, text);
                        y += caption.LineHeight;
                    }
                if (hasSource)
                    source.Draw(canvas, s.Key.Kicker, box.Left + pad, box.Bottom - pad + 6 * u, soft);
            })
        };
    }

    private static Layout BulletList(Sheet s)
    {
        float u = s.U, pad = 52 * u, bullet = 44 * u;
        float width = s.IsVertical ? s.W - 2 * s.SideMargin : Math.Min(s.W * 0.56f, 1000 * u);
        var heading = s.Heading(48 * u);
        var body = s.Body(38 * u, 600, 1.26f);
        bool hasHeading = s.Key.Kicker.Trim().Length > 0;
        var headingLines = hasHeading ? heading.Wrap(s.Key.Kicker, width - pad * 2) : new List<string>();
        var points = s.Key.Title.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => body.Wrap(t.TrimStart('-', '•', '*', ' '), width - pad * 2 - bullet)).ToList();

        float headingH = hasHeading ? headingLines.Count * heading.LineHeight + 26 * u : 0;
        float height = pad * 2 + headingH + points.Sum(l => l.Count * body.LineHeight) + Math.Max(0, points.Count - 1) * 20 * u - (body.LineHeight - body.CapHeight);
        var box = s.Place(s.Key.Anchor, s.IsVertical ? GraphicAnchor.Center : GraphicAnchor.BottomLeft, width, height);

        // Every point is on screen by the time 55 % of the graphic has passed.
        double duration = s.Key.Length / s.Key.Fps, step = points.Count == 0 ? 0 : Math.Min(1.6, duration * 0.55 / points.Count);

        return new Layout
        {
            Bounds = Around(box, 20 * u),
            MovesUntil = 0.4 + step * points.Count + 0.5,
            Draw = (canvas, p, seconds) => Appear(canvas, s.Key.Animation, box, Ease(p, 0, 0.8f), u, () =>
            {
                using var back = Fill(s.Primary.WithAlpha(s.Key.Style == GraphicStyle.Glass ? (byte)190 : (byte)236));
                using var accent = Fill(s.Accent);
                using var text = Fill(ReadableOn(s.Primary, s.Text));
                canvas.DrawRect(box, back);
                canvas.DrawRect(box.Left, box.Top, box.Width * Ease(p, 0.2f, 1), 8 * u, accent);
                float y = box.Top + pad + (hasHeading ? heading.CapHeight : body.CapHeight);
                if (hasHeading)
                {
                    foreach (var line in headingLines)
                    {
                        heading.Draw(canvas, line, box.Left + pad, y, text);
                        y += heading.LineHeight;
                    }
                    y += 26 * u + body.CapHeight - heading.CapHeight;
                }
                for (int i = 0; i < points.Count; i++)
                {
                    float amount = Ease((float)((seconds - 0.4 - i * step) / 0.4));
                    float top = y;
                    if (amount > 0)
                    {
                        using var layer = new SKPaint { Color = SKColors.White.WithAlpha((byte)(amount * 255)) };
                        int saved = amount < 1 ? canvas.SaveLayer(layer) : canvas.Save();
                        canvas.Translate((1 - amount) * -24 * u, 0);
                        canvas.DrawRect(box.Left + pad, top - body.CapHeight / 2 - 7 * u, 14 * u, 14 * u, accent);
                        for (int l = 0; l < points[i].Count; l++)
                            body.Draw(canvas, points[i][l], box.Left + pad + bullet, top + l * body.LineHeight, text);
                        canvas.RestoreToCount(saved);
                    }
                    y += points[i].Count * body.LineHeight + 20 * u;
                }
            })
        };
    }

    private static Layout SourceCredit(Sheet s)
    {
        float u = s.U, pad = 14 * u;
        var style = s.Body(25 * u, 600);
        var text = s.Key.Kicker.Trim().Length > 0 ? $"{s.Key.Kicker.Trim()} {s.Key.Title}" : s.Key.Title;
        var box = s.Place(s.Key.Anchor, GraphicAnchor.TopRight, style.Measure(text) + pad * 2, 44 * u);
        return new Layout
        {
            Bounds = Around(box, 8 * u),
            Draw = (canvas, p, _) => Appear(canvas, GraphicAnimation.Fade, box, Ease(p), u, () =>
            {
                using var back = Fill(new SKColor(10, 11, 14, 150));
                using var ink = Fill(SKColors.White);
                canvas.DrawRoundRect(box, 5 * u, 5 * u, back);
                style.Draw(canvas, text, box.Left + pad, box.MidY + style.CapHeight / 2, ink);
            })
        };
    }

    private static Layout Tag(Sheet s)
    {
        float u = s.U, h = 54 * u, pad = 20 * u;
        var style = s.Heading(30 * u, 700, 1.6f * u);
        var detail = s.Body(25 * u, 600);
        var title = s.Key.Title.ToUpperInvariant();
        bool isLive = title is "LIVE" or "DIRECTO" or "EN DIRECTO" or "EN VIVO", hasDetail = s.Key.Subtitle.Trim().Length > 0;
        float dot = isLive ? 30 * u : 0, firstW = style.Measure(title) + pad * 2 + dot, secondW = hasDetail ? detail.Measure(s.Key.Subtitle) + pad * 2 : 0;
        var box = s.Place(s.Key.Anchor, GraphicAnchor.TopLeft, firstW + secondW, h);
        var first = SKRect.Create(box.Left, box.Top, firstW, h);
        var second = SKRect.Create(first.Right, box.Top, secondW, h);
        return new Layout
        {
            Bounds = Around(box, 10 * u),
            Draw = (canvas, p, _) =>
            {
                Appear(canvas, s.Key.Animation, first, Ease(p, 0, 0.8f), u, () =>
                {
                    using var back = Fill(s.Accent);
                    using var ink = Fill(ReadableOn(s.Accent, s.Text));
                    canvas.DrawRect(first, back);
                    if (isLive)
                        canvas.DrawCircle(first.Left + pad + 8 * u, first.MidY, 8 * u, ink);
                    style.Draw(canvas, title, first.Left + pad + dot, first.MidY + style.CapHeight / 2, ink);
                });
                if (hasDetail)
                    Appear(canvas, s.Key.Animation, second, Ease(p, 0.35f, 1), u, () =>
                    {
                        using var back = Fill(s.Primary);
                        using var ink = Fill(ReadableOn(s.Primary, s.Text));
                        canvas.DrawRect(second, back);
                        detail.Draw(canvas, s.Key.Subtitle, second.Left + pad, second.MidY + detail.CapHeight / 2, ink);
                    });
            }
        };
    }

    private static Layout Title(Sheet s)
    {
        float u = s.U, maxWidth = s.W - 2 * s.SideMargin;
        var kicker = s.Heading(36 * u, 600, 3 * u);
        var (title, lines) = TextStyle.Fit(z => s.Heading(z), 118 * u, s.Key.Title, maxWidth, s.IsVertical ? 5 : 3);
        var (sub, subLines) = TextStyle.Fit(z => s.Body(z, 400), 42 * u, s.Key.Subtitle, maxWidth, 3);
        bool hasKicker = s.Key.Kicker.Trim().Length > 0, hasSub = s.Key.Subtitle.Trim().Length > 0;
        float height = (hasKicker ? kicker.CapHeight + 34 * u : 0) + title.CapHeight + (lines.Count - 1) * title.LineHeight + 40 * u + 7 * u + (hasSub ? 38 * u + sub.CapHeight + (subLines.Count - 1) * sub.LineHeight : 0);
        var box = s.Place(s.Key.Anchor, GraphicAnchor.Center, maxWidth, height);
        bool left = s.Key.Anchor is GraphicAnchor.BottomLeft or GraphicAnchor.TopLeft;
        var align = left ? SKTextAlign.Left : SKTextAlign.Center;
        float x = left ? box.Left : box.MidX;
        bool isPanel = s.Key.Style == GraphicStyle.Glass, isSplit = s.Key.Style == GraphicStyle.Split, isPlate = s.Key.Style is GraphicStyle.Block or GraphicStyle.Split, hasPlate = isPlate || isPanel;
        float textW = Math.Max(title.MaxWidth(lines), Math.Max(hasSub ? sub.MaxWidth(subLines) : 0, hasKicker ? kicker.Measure(s.Key.Kicker.ToUpperInvariant()) : 0));
        var panel = SKRect.Inflate(SKRect.Create(left ? box.Left : box.MidX - textW / 2, box.Top, textW, box.Height), 72 * u, 62 * u);

        return new Layout
        {
            Bounds = isPlate ? new SKRect(0, 0, s.W, s.H) : isPanel ? Around(panel, 4 * u) : Around(box, 40 * u),
            Draw = (canvas, p, _) =>
            {
                float shown = Ease(p, 0, 0.7f);
                if (isPlate)
                {
                    using var plate = Fill(s.Primary.WithAlpha((byte)(s.Primary.Alpha * shown)));
                    canvas.DrawRect(0, 0, s.W, s.H, plate);
                }
                if (isSplit)
                {
                    // A slanted block of the accent colour on the left third.
                    using var block = Fill(s.Accent.WithAlpha((byte)(s.Accent.Alpha * shown)));
                    using var shape = new SKPath();
                    float edge = s.W * 0.045f * shown, slant = s.W * 0.02f;
                    shape.MoveTo(0, 0);
                    shape.LineTo(edge + slant, 0);
                    shape.LineTo(edge, s.H);
                    shape.LineTo(0, s.H);
                    shape.Close();
                    canvas.DrawPath(shape, block);
                }
                if (isPanel)
                {
                    using var glass = Fill(s.Primary.WithAlpha((byte)(205 * shown)));
                    canvas.DrawRoundRect(panel, 14 * u, 14 * u, glass);
                }
                var ink = hasPlate ? ReadableOn(s.Primary, s.Text) : s.Text;
                using var text = hasPlate ? Fill(ink) : ShadowedText(ink, u * 1.4f);
                using var soft = hasPlate ? Fill(ink.WithAlpha(205)) : ShadowedText(ink, u);
                using var accent = Fill(s.Accent);
                var mode = s.Key.Animation == GraphicAnimation.Wipe ? GraphicAnimation.Fade : s.Key.Animation;
                float y = box.Top;
                if (hasKicker)
                {
                    float at = y + kicker.CapHeight;
                    Appear(canvas, mode, box, Ease(p, 0.1f, 0.7f), u, () => kicker.Draw(canvas, s.Key.Kicker.ToUpperInvariant(), x, at, accent, align));
                    y += kicker.CapHeight + 34 * u;
                }
                float titleTop = y;
                Appear(canvas, mode, box, Ease(p, 0.2f, 0.85f), u, () =>
                {
                    for (int i = 0; i < lines.Count; i++)
                        title.Draw(canvas, lines[i], x, titleTop + title.CapHeight + i * title.LineHeight, text, align);
                });
                y += title.CapHeight + (lines.Count - 1) * title.LineHeight + 40 * u;
                float rule = 150 * u * Ease(p, 0.2f, 1);
                canvas.DrawRect(left ? x : x - rule / 2, y, rule, 7 * u, accent);
                y += 7 * u + 38 * u;
                if (hasSub)
                    Appear(canvas, mode, box, Ease(p, 0.35f, 1), u, () =>
                    {
                        for (int i = 0; i < subLines.Count; i++)
                            sub.Draw(canvas, subLines[i], x, y + sub.CapHeight + i * sub.LineHeight, soft, align);
                    });
            }
        };
    }

    private static Layout Credits(Sheet s)
    {
        float u = s.U, gap = 26 * u, line = 58 * u;
        var role = s.Body(27 * u, 400);
        var name = s.Heading(34 * u);
        var rows = s.Key.Title.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.Split(':', 2, StringSplitOptions.TrimEntries)).Select(t => t.Length == 2 ? (Role: t[0], Name: t[1]) : (Role: "", Name: t[0])).ToList();
        float roleW = rows.Select(r => role.Measure(r.Role)).DefaultIfEmpty(0).Max(), nameW = rows.Select(r => name.Measure(r.Name)).DefaultIfEmpty(0).Max();
        float column = roleW > 0 ? roleW + gap : 0;
        var box = s.Place(s.Key.Anchor, GraphicAnchor.BottomLeft, 26 * u + column + nameW, Math.Max(1, rows.Count) * line);
        return new Layout
        {
            Bounds = Around(box, 26 * u),
            Draw = (canvas, p, _) =>
            {
                using var accent = Fill(s.Accent);
                using var text = ShadowedText(s.Text, u);
                using var soft = ShadowedText(s.Text.WithAlpha(215), u);
                canvas.DrawRect(box.Left, box.Top, 6 * u, box.Height * Ease(p, 0, 0.7f), accent);
                for (int i = 0; i < rows.Count; i++)
                {
                    float y = box.Top + i * line + line / 2, from = 0.15f + 0.4f * i / Math.Max(1, rows.Count);
                    var row = rows[i];
                    Appear(canvas, s.Key.Animation, SKRect.Create(box.Left, y - line / 2, box.Width, line), Ease(p, from, from + 0.45f), u, () =>
                    {
                        role.Draw(canvas, row.Role, box.Left + 26 * u + column - (column > 0 ? gap : 0), y + role.CapHeight / 2, soft, SKTextAlign.Right);
                        name.Draw(canvas, row.Name, box.Left + 26 * u + column, y + name.CapHeight / 2, text);
                    });
                }
            }
        };
    }

    private Layout Logo(Sheet s)
    {
        float u = s.U;
        if (s.Key.ImagePath.Length == 0 || !File.Exists(s.Key.ImagePath))
            return new Layout { Bounds = SKRect.Empty, Draw = (_, _, _) => { } };

        using var original = StillImages.LoadOrPlaceholder(s.Key.ImagePath);
        float height = 92 * u, width = height * original.Width / original.Height, limit = 330 * u;
        if (width > limit)
            (width, height) = (limit, limit * original.Height / original.Width);
        var box = s.Place(s.Key.Anchor, GraphicAnchor.TopRight, width, height);
        var path = s.Key.ImagePath;
        var images = _images;
        return new Layout
        {
            Bounds = box,
            Draw = (canvas, p, _) =>
            {
                using var picture = images.GetStill(path, (int)box.Width, (int)box.Height);
                using var image = picture.AsImage();
                using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * Ease(p))) };
                canvas.DrawImage(image, box.Left, box.Top, paint);
            }
        };
    }

    /// <summary>Drawn in the title editor. Its pieces come in one after another, from the back to the front.</summary>
    private Layout Design(Sheet s)
    {
        var design = s.Key.Design;
        var layers = design?.Layers.Where(l => !l.IsHidden).ToList() ?? new List<TitleLayer>();
        if (design is null || layers.Count == 0)
            return new Layout { Bounds = SKRect.Empty, Draw = (_, _, _) => { } };

        float scale = (float)Math.Min(s.W / design.Width, s.H / design.Height), left = (float)(s.W - design.Width * scale) / 2, top = (float)(s.H - design.Height * scale) / 2;
        var areas = layers.Select(TitlePainter.AreaOf).ToList();
        var all = areas.Aggregate(SKRect.Union);
        var bounds = new SKRect(left + all.Left * scale, top + all.Top * scale, left + all.Right * scale, top + all.Bottom * scale);
        var frame = new SKRect(0, 0, s.W, s.H);
        var (images, animation) = (_images, s.Key.Animation);
        return new Layout
        {
            Bounds = bounds.IntersectsWith(frame) ? SKRect.Intersect(bounds, frame) : SKRect.Empty,
            Draw = (canvas, p, _) =>
            {
                int saved = canvas.Save();
                canvas.Translate(left, top);
                canvas.Scale(scale);
                float step = layers.Count > 1 ? 0.5f / (layers.Count - 1) : 0;
                for (int i = 0; i < layers.Count; i++)
                {
                    var layer = layers[i];
                    Appear(canvas, animation, areas[i], Ease(p, i * step, i * step + 0.5f), 1, () => TitlePainter.Draw(canvas, layer, images, scale));
                }
                canvas.RestoreToCount(saved);
            }
        };
    }
}
