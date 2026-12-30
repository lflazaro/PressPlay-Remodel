using PressPlay.Effects;
using PressPlay.Models;
using SkiaSharp;

namespace PressPlay.Rendering;

/// <summary>What to do with the picture when the output has another shape than the project.</summary>
public enum ReframeMode
{
    /// <summary>Cover the frame, keeping each clip's point of interest in view.</summary>
    Crop,
    /// <summary>Show the whole picture over a blurred copy of itself.</summary>
    Blur
}

public sealed record RenderOptions
{
    public required int Width { get; init; }
    public required int Height { get; init; }

    /// <summary>Accept the lighter editing copies.</summary>
    public bool UseProxies { get; init; }
    public ReframeMode Reframe { get; init; }
    public bool IncludeCaptions { get; init; } = true;
    public bool IncludeGraphics { get; init; } = true;

    /// <summary>Label drawn over the picture together with the running timecode, for review copies.</summary>
    public string? BurnIn { get; init; }

    /// <summary>Set by the export: reads clips from beginning to end instead of jumping around.</summary>
    public StreamDecoder? Decoder { get; init; }
}

/// <summary>A frame whose pictures are decoded but not yet put together.</summary>
public sealed class PreparedFrame : IDisposable
{
    public required RenderTimeline Timeline { get; init; }
    public required RenderOptions Options { get; init; }
    public required int Frame { get; init; }
    internal List<PreparedLayer> Layers { get; } = new();
    internal List<CaptionTrackItem> Captions { get; } = new();

    /// <summary>
    /// The picture itself if nothing has to be done to it, which is most of a news package. The caller disposes it.
    /// </summary>
    public PlanarFrame? TakeUntouched()
    {
        if (Layers.Count != 1 || Captions.Count > 0 || Options.BurnIn is not null || Layers[0] is not { Next: null, Opacity: >= 1, White: <= 0, Raw: { } raw } layer)
            return null;
        if (raw.Width != Options.Width || raw.Height != Options.Height || EffectRenderer.HasEffects((TrackItem)layer.Item) || !Compositor.IsUntouched(layer, Options))
            return null;
        layer.Raw = null;
        return raw;
    }

    public void Dispose()
    {
        foreach (var layer in Layers)
            layer.Dispose();
        Layers.Clear();
    }
}

internal sealed class PreparedLayer : IDisposable
{
    public required TrackItemBase Item;
    public double SourceFrame;
    public Placement Place;
    public PixelBuffer? Picture;
    /// <summary>The same as it came from the decoder, until somebody needs its pixels.</summary>
    public PlanarFrame? Raw;
    public string MissingName = "";
    public float Opacity = 1;
    /// <summary>How far towards white, for fades from and to white.</summary>
    public float White;

    /// <summary>The clip that replaces this one, while both overlap.</summary>
    public PreparedLayer? Next;
    public TransitionKind Transition;
    public float Progress;

    public void Dispose()
    {
        Picture?.Dispose();
        Picture = null;
        Raw?.Dispose();
        Raw = null;
        Next?.Dispose();
    }

    /// <summary>Unpacks the decoder's format. Done while composing, where several frames advance at once.</summary>
    public void Unpack()
    {
        if (Picture is null && Raw is not null)
            Picture = Raw.ToPixels();
        Next?.Unpack();
    }
}

/// <summary>Where a picture goes, in output pixels.</summary>
internal readonly record struct Placement(
    float CenterX, float CenterY, float Width, float Height, float Rotation, bool Flip,
    float CropLeft, float CropTop, float CropRight, float CropBottom,
    int DecodeWidth, int DecodeHeight, bool HasBlurredBackground)
{
    public bool Covers(int width, int height) =>
        HasBlurredBackground ||
        (Rotation == 0 && CenterX - Width / 2 <= 0.75f && CenterY - Height / 2 <= 0.75f && CenterX + Width / 2 >= width - 0.75f && CenterY + Height / 2 >= height - 0.75f);

    /// <summary>Works out the size and place of a clip's picture in the output.</summary>
    public static Placement Of(TrackItem item, MediaInfo info, double sourceFrame, int projectWidth, int projectHeight, RenderOptions options)
    {
        double sw = info.Width > 0 ? info.Width : projectWidth, sh = info.Height > 0 ? info.Height : projectHeight;
        double cl = Math.Clamp(item.CropLeft, 0, 0.95), cr = Math.Clamp(item.CropRight, 0, 0.98 - cl);
        double ct = Math.Clamp(item.CropTop, 0, 0.95), cb = Math.Clamp(item.CropBottom, 0, 0.98 - ct);
        double keepX = 1 - cl - cr, keepY = 1 - ct - cb, vw = sw * keepX, vh = sh * keepY;

        double rawX = item.Evaluate(nameof(TrackItem.ScaleX), sourceFrame), rawY = item.Evaluate(nameof(TrackItem.ScaleY), sourceFrame);
        double scaleX = Math.Clamp(Math.Abs(rawX), 0.001, 50), scaleY = Math.Clamp(Math.Abs(rawY), 0.001, 50);
        double tx = item.Evaluate(nameof(TrackItem.TranslateX), sourceFrame), ty = item.Evaluate(nameof(TrackItem.TranslateY), sourceFrame);
        double rotation = item.Evaluate(nameof(TrackItem.Rotation), sourceFrame) % 360;
        bool flip = item.FlipHorizontal ^ rawX < 0;
        double focus = Math.Clamp((item.FocusX - cl) / keepX, 0, 1);
        if (flip) focus = 1 - focus;

        double pw = projectWidth, ph = projectHeight, ow = options.Width, oh = options.Height;
        var (bw, bh) = BaseSize(item.FitMode, vw, vh, pw, ph);
        bool reframed = Math.Abs(ow / oh - pw / ph) > 0.01;
        bool blurred = item.FitMode == FitMode.FitBlur;
        double w, h, cx, cy;

        if (!reframed)
        {
            double k = ow / pw;
            double shift = item.FitMode == FitMode.Fill ? FocusShift(bw * scaleX, pw, focus) : 0;
            w = bw * scaleX * k;
            h = bh * scaleY * k;
            cx = (pw / 2 + shift + tx) * k;
            cy = (ph / 2 + ty) * k;
        }
        else if (Math.Max(scaleX, scaleY) < 0.9)
        {
            // An inset window keeps its size and stays inside the new frame.
            double unit = Math.Min(ow, oh) / Math.Min(pw, ph);
            w = bw * scaleX * unit;
            h = bh * scaleY * unit;
            double limit = Math.Min(1, Math.Min(0.92 * ow / w, 0.92 * oh / h));
            w *= limit;
            h *= limit;
            cx = Math.Clamp((0.5 + tx / pw) * ow, w / 2 + 0.03 * ow, ow - w / 2 - 0.03 * ow);
            cy = Math.Clamp((0.5 + ty / ph) * oh, h / 2 + 0.03 * oh, oh - h / 2 - 0.03 * oh);
            blurred = false;
        }
        else
        {
            // Zoom that only served to fill the original frame isn't repeated in the new one.
            double cover = Math.Max(pw / bw, ph / bh), scale = Math.Max(scaleX, scaleY), extra = scale <= cover * 1.001 ? 1 : scale / cover;
            bool fits = options.Reframe == ReframeMode.Blur;
            (w, h) = BaseSize(fits ? FitMode.Fit : FitMode.Fill, vw, vh, ow, oh);
            w *= extra;
            h *= extra;
            cx = ow / 2 + FocusShift(w, ow, focus) + tx / (bw * scaleX) * w;
            cy = oh / 2 + ty / (bh * scaleY) * h;
            if (!fits)
            {
                cx = Math.Clamp(cx, ow - w / 2, w / 2);
                cy = Math.Clamp(cy, oh - h / 2, h / 2);
            }
            blurred = fits;
        }

        // Decode no more pixels than the biggest size the clip reaches, so a zoom doesn't change size every frame.
        double needX = w / keepX * MaxOf(item, nameof(TrackItem.ScaleX), scaleX) / scaleX;
        double needY = h / keepY * MaxOf(item, nameof(TrackItem.ScaleY), scaleY) / scaleY;
        return new Placement((float)cx, (float)cy, (float)w, (float)h, (float)rotation, flip,
            (float)cl, (float)ct, (float)cr, (float)cb,
            (int)Math.Clamp(Math.Round(needX), 2, Math.Max(2, sw)), (int)Math.Clamp(Math.Round(needY), 2, Math.Max(2, sh)), blurred);
    }

    private static (double, double) BaseSize(FitMode mode, double vw, double vh, double cw, double ch)
    {
        if (mode == FitMode.Stretch)
            return (cw, ch);
        double s = mode == FitMode.Fill ? Math.Max(cw / vw, ch / vh) : Math.Min(cw / vw, ch / vh);
        double w = vw * s, h = vh * s;
        // 1920×1088 or 854×480 aren't exactly 16:9; a hairline of black is worse than a hairline of crop.
        if (Math.Abs(w - cw) < cw * 0.008) w = cw;
        if (Math.Abs(h - ch) < ch * 0.008) h = ch;
        return (w, h);
    }

    /// <summary>How far to move a picture wider than the frame so the point of interest is as centred as possible.</summary>
    private static double FocusShift(double size, double frame, double focus) =>
        size <= frame ? 0 : Math.Clamp(frame / 2 - focus * size, frame - size, 0) + size / 2 - frame / 2;

    private static double MaxOf(TrackItem item, string property, double current)
    {
        if (!item.Keyframes.TryGetValue(property, out var curve) || curve.Count == 0)
            return current;
        double max = current;
        foreach (var key in curve.Keys)
            max = Math.Max(max, Math.Abs(key.Value));
        return max;
    }
}

/// <summary>
/// Puts the pictures of the programme together. <see cref="Prepare"/> decodes and wants frames in order;
/// <see cref="Compose"/> only computes and can run for several frames at once.
/// </summary>
public sealed class Compositor : IDisposable
{
    private readonly FrameSource _frames;
    private readonly GraphicsRenderer _graphics;
    private readonly CaptionRenderer _captions = new();

    public Compositor(FrameSource frames)
    {
        _frames = frames;
        _graphics = new GraphicsRenderer(frames);
    }

    /// <summary>Where a graphic is before it is moved or scaled, in project pixels.</summary>
    public SKRect BoundsOf(GraphicTrackItem item, Project project) => _graphics.BoundsOf(item, project.Brand, project.Width, project.Height, project.Fps);

    public PixelBuffer Render(RenderTimeline timeline, int frame, RenderOptions options)
    {
        using var prepared = Prepare(timeline, frame, options);
        return Compose(prepared);
    }

    // ── Gathering ───────────────────────────────────────────────────────────

    public PreparedFrame Prepare(RenderTimeline timeline, int frame, RenderOptions options)
    {
        var result = new PreparedFrame { Timeline = timeline, Frame = frame, Options = options };
        var items = new List<TrackItemBase>();

        for (int i = timeline.Tracks.Length - 1; i >= 0; i--)
        {
            var track = timeline.Tracks[i];
            if (!track.IsVisible || track.Type == TimelineTrackType.Audio)
                continue;
            track.ItemsAt(frame, items);

            for (int n = 0; n < items.Count; n++)
            {
                switch (items[n])
                {
                    case CaptionTrackItem caption when options.IncludeCaptions && timeline.CaptionStyle.IsVisible:
                        result.Captions.Add(caption);
                        break;

                    case GraphicTrackItem graphic when options.IncludeGraphics:
                        result.Layers.Add(new PreparedLayer
                        {
                            Item = graphic,
                            SourceFrame = graphic.Start + frame - graphic.Position,
                            Opacity = OpacityOf(graphic, graphic.Start + frame - graphic.Position) * Fade(graphic, frame)
                        });
                        break;

                    case TrackItem picture:
                    {
                        var layer = LayerFor(picture, timeline, frame, options);
                        if (n + 1 < items.Count && items[n + 1] is TrackItem next)
                        {
                            int overlap = Math.Min(picture.EndPosition, next.EndPosition) - next.Position;
                            layer.Next = LayerFor(next, timeline, frame, options);
                            layer.Transition = next.Transition;
                            layer.Progress = (frame - next.Position + 1f) / (overlap + 1f);
                            n++;
                        }

                        // What a full-frame picture hides doesn't need to be decoded at all.
                        if (IsSolid(layer, timeline, options) && (layer.Next is null || IsSolid(layer.Next, timeline, options)))
                            result.Layers.Clear();
                        result.Layers.Add(layer);
                        break;
                    }
                }
            }
        }

        var pictures = result.Layers.SelectMany(l => l.Next is null ? new[] { l } : new[] { l, l.Next }).Where(l => l.Item is TrackItem).ToList();
        if (pictures.Count > 1)
            Parallel.ForEach(pictures, l => Load(l, timeline, options));
        else if (pictures.Count == 1)
            Load(pictures[0], timeline, options);
        return result;
    }

    private static PreparedLayer LayerFor(TrackItem item, RenderTimeline timeline, int frame, RenderOptions options)
    {
        double sourceFrame = item.SourceFrameAt(frame);
        float fade = Fade(item, frame);
        return new PreparedLayer
        {
            Item = item,
            SourceFrame = sourceFrame,
            Place = Placement.Of(item, timeline.MediaOf(item)?.Info ?? new MediaInfo(), sourceFrame, timeline.Width, timeline.Height, options),
            Opacity = OpacityOf(item, sourceFrame) * (item.FadeColor == FadeColor.White ? 1 : fade),
            White = item.FadeColor == FadeColor.White ? 1 - fade : 0
        };
    }

    private static float OpacityOf(IVisualItem item, double sourceFrame) =>
        (float)Math.Clamp(item.Evaluate(nameof(IVisualItem.Opacity), sourceFrame), 0, 1);

    /// <summary>0 … 1 along the fades at both ends.</summary>
    internal static float Fade(TrackItemBase item, int frame)
    {
        float value = 1;
        if (item.FadeInFrame > 0)
            value = Math.Min(value, (frame - item.Position + 1f) / (item.FadeInFrame + 1f));
        if (item.FadeOutFrame > 0)
            value = Math.Min(value, (item.EndPosition - frame) / (item.FadeOutFrame + 1f));
        return Math.Clamp(value, 0, 1);
    }

    /// <summary>Hides everything behind it for certain.</summary>
    private static bool IsSolid(PreparedLayer layer, RenderTimeline timeline, RenderOptions options)
    {
        if (layer.Item is not TrackItem item || layer.Opacity < 1 || item.BlendMode != BlendMode.Normal || !layer.Place.Covers(options.Width, options.Height))
            return false;
        if (timeline.MediaOf(item) is not { IsAvailable: true } media)
            return false;
        if (media.Info.IsImage && media.Info.VideoCodec is not ("jpg" or "jpeg"))
            return false;
        foreach (var effect in item.Effects)
            if (effect is ChromaKeyEffect { IsActive: true, ShowMatte: false })
                return false;
        return true;
    }

    private void Load(PreparedLayer layer, RenderTimeline timeline, RenderOptions options)
    {
        var item = (TrackItem)layer.Item;
        if (timeline.MediaOf(item) is not { IsAvailable: true } media)
        {
            layer.MissingName = item.FileName.Length > 0 ? item.FileName : item.DisplayName;
            return;
        }

        var place = layer.Place;
        if (options.Decoder is { } decoder && StreamDecoder.Supports(item, media))
        {
            int frame = (int)Math.Round(item.Position + (layer.SourceFrame - item.Start) / item.Speed);
            layer.Raw = decoder.Get(item, media, frame, place.DecodeWidth, place.DecodeHeight);
            if (layer.Raw is not null)
                return;
        }
        layer.Picture = media.Info.IsImage
            ? _frames.GetStill(media.Path, place.DecodeWidth, place.DecodeHeight)
            : _frames.GetVideo(item.InstanceId, media, layer.SourceFrame * timeline.SecondsPerFrame, place.DecodeWidth, place.DecodeHeight, options.UseProxies);
        if (layer.Picture is null)
            layer.MissingName = item.FileName;
    }

    /// <summary>Opens the decoders of clips that are about to appear.</summary>
    public void Preroll(RenderTimeline timeline, int frame, int horizon, RenderOptions options)
    {
        options.Decoder?.Prepare(frame, horizon, (item, media) =>
        {
            var place = Placement.Of(item, media.Info, item.Start, timeline.Width, timeline.Height, options);
            return (place.DecodeWidth, place.DecodeHeight);
        });
        foreach (var track in timeline.Tracks)
        {
            if (!track.IsVisible || track.Type != TimelineTrackType.Video)
                continue;
            foreach (var item in track.Items)
            {
                if (item.Position <= frame)
                    continue;
                if (item.Position > frame + horizon)
                    break;
                if (item is not TrackItem { IsEnabled: true } picture || timeline.MediaOf(picture) is not { IsAvailable: true } media)
                    continue;
                var place = Placement.Of(picture, media.Info, picture.Start, timeline.Width, timeline.Height, options);
                if (media.Info.IsImage)
                    _frames.GetStill(media.Path, place.DecodeWidth, place.DecodeHeight).Dispose();
                else if (options.Decoder is null || !StreamDecoder.Supports(picture, media))
                    _frames.Prepare(picture.InstanceId, media, picture.Start * timeline.SecondsPerFrame, place.DecodeWidth, place.DecodeHeight, options.UseProxies);
            }
        }
    }

    // ── Drawing ─────────────────────────────────────────────────────────────

    /// <summary>The finished picture. It may be shared with the cache: read it, don't write to it, dispose it.</summary>
    public PixelBuffer Compose(PreparedFrame prepared)
    {
        var options = prepared.Options;
        foreach (var layer in prepared.Layers)
            layer.Unpack();

        // The commonest frame of all, one clip and nothing else, needs no drawing.
        if (prepared.Layers.Count == 1 && prepared.Captions.Count == 0 && options.BurnIn is null &&
            prepared.Layers[0] is { Next: null, Opacity: >= 1, White: <= 0, Picture: { IsOpaque: true } only } single &&
            only.Width == options.Width && only.Height == options.Height && IsUntouched(single, options))
            return EffectRenderer.Apply(only.AddReference(), (TrackItem)single.Item, single.SourceFrame);

        var target = PixelBuffer.Rent(options.Width, options.Height);
        target.Clear(255);

        foreach (var layer in prepared.Layers)
        {
            if (layer.Item is GraphicTrackItem graphic)
                DrawGraphic(target, prepared, layer, graphic);
            else if (layer.Next is not null)
                DrawTransition(target, layer);
            else
                DrawPicture(target, layer);
        }

        foreach (var caption in prepared.Captions)
            using (var text = _captions.Render(caption.Text, prepared.Timeline.CaptionStyle, options.Width, options.Height))
                if (text is not null)
                    DrawOverlay(target, text, SKMatrix.CreateTranslation(text.X, text.Y), Compositor.Fade(caption, prepared.Frame));

        if (options.BurnIn is not null)
            DrawBurnIn(target, options.BurnIn, TimeCode.Format(prepared.Frame, prepared.Timeline.Fps));

        target.IsOpaque = true;
        return target;
    }

    internal static bool IsUntouched(PreparedLayer layer, RenderOptions options)
    {
        var p = layer.Place;
        var item = (TrackItem)layer.Item;
        if (item.BlendMode != BlendMode.Normal || p.Flip || p.Rotation != 0 || p.HasBlurredBackground || p.CropLeft + p.CropTop + p.CropRight + p.CropBottom > 0)
            return false;
        foreach (var effect in item.Effects)
            if (effect is ChromaKeyEffect { IsActive: true, ShowMatte: false })
                return false;
        return Math.Abs(p.Width - options.Width) < 1 && Math.Abs(p.Height - options.Height) < 1 &&
               Math.Abs(p.CenterX - options.Width / 2f) < 0.51f && Math.Abs(p.CenterY - options.Height / 2f) < 0.51f;
    }

    private static void DrawTransition(PixelBuffer target, PreparedLayer from)
    {
        var to = from.Next!;
        float t = Math.Clamp(from.Progress, 0, 1);
        switch (from.Transition)
        {
            case TransitionKind.WhiteFlash:
            case TransitionKind.DipToBlack:
            {
                var color = from.Transition == TransitionKind.WhiteFlash ? SKColors.White : SKColors.Black;
                DrawPicture(target, t < 0.5f ? from : to);
                float cover = 1 - Math.Abs(t - 0.5f) * 2;
                using var paint = new SKPaint { Color = color.WithAlpha((byte)(cover * 255)) };
                DrawBands(target, 0, target.Height, c => c.DrawPaint(paint));
                break;
            }

            case TransitionKind.Push:
            {
                // Slow start and end look less mechanical.
                float eased = t * t * (3 - 2 * t);
                DrawPicture(target, from, -eased * target.Width);
                DrawPicture(target, to, (1 - eased) * target.Width);
                break;
            }

            default:
            {
                using var incoming = PixelBuffer.Rent(target.Width, target.Height);
                target.CopyTo(incoming);
                DrawPicture(target, from);
                DrawPicture(incoming, to);
                if (from.Transition == TransitionKind.Wipe)
                    PixelOps.Wipe(target, incoming, t);
                else
                    PixelOps.Mix(target, incoming, t);
                break;
            }
        }
    }

    private static SKBlendMode ToSkia(BlendMode mode) => mode switch
    {
        BlendMode.Multiply => SKBlendMode.Multiply,
        BlendMode.Screen => SKBlendMode.Screen,
        BlendMode.Overlay => SKBlendMode.Overlay,
        BlendMode.Darken => SKBlendMode.Darken,
        BlendMode.Lighten => SKBlendMode.Lighten,
        BlendMode.ColorDodge => SKBlendMode.ColorDodge,
        BlendMode.ColorBurn => SKBlendMode.ColorBurn,
        BlendMode.HardLight => SKBlendMode.HardLight,
        BlendMode.SoftLight => SKBlendMode.SoftLight,
        BlendMode.Difference => SKBlendMode.Difference,
        BlendMode.Exclusion => SKBlendMode.Exclusion,
        BlendMode.Additive => SKBlendMode.Plus,
        _ => SKBlendMode.SrcOver
    };

    private static void DrawPicture(PixelBuffer target, PreparedLayer layer, float offsetX = 0)
    {
        var item = (TrackItem)layer.Item;
        var p = layer.Place;
        if (layer.Picture is null)
        {
            DrawMissing(target, layer, offsetX);
            return;
        }
        if (layer.Opacity <= 0)
            return;

        using var picture = EffectRenderer.Apply(layer.Picture.AddReference(), item, layer.SourceFrame);
        if (p.HasBlurredBackground)
            DrawBackground(target, picture, layer, offsetX);

        using var image = picture.AsImage();
        float left = p.CropLeft * picture.Width, top = p.CropTop * picture.Height;
        var crop = new SKRect(left, top, picture.Width - p.CropRight * picture.Width, picture.Height - p.CropBottom * picture.Height);
        float sx = p.Width / crop.Width, sy = p.Height / crop.Height;
        float cx = p.CenterX + offsetX, cy = p.CenterY;

        // Same size within a pixel: copy instead of resampling, which would soften the picture.
        bool exact = p.Rotation == 0 && Math.Abs(p.Width - crop.Width) < 1 && Math.Abs(p.Height - crop.Height) < 1 && p.CropLeft + p.CropRight + p.CropTop + p.CropBottom == 0;
        if (exact)
        {
            sx = sy = 1;
            cx = MathF.Round(cx - crop.Width / 2) + crop.Width / 2;
            cy = MathF.Round(cy - crop.Height / 2) + crop.Height / 2;
        }

        var matrix = SKMatrix.CreateTranslation(cx, cy)
            .PreConcat(SKMatrix.CreateRotationDegrees(p.Rotation))
            .PreConcat(SKMatrix.CreateScale(p.Flip ? -sx : sx, sy))
            .PreConcat(SKMatrix.CreateTranslation(-crop.MidX, -crop.MidY));

        using var paint = new SKPaint
        {
            BlendMode = item.BlendMode == BlendMode.Normal && picture.IsOpaque && layer.Opacity >= 1 && exact && layer.White <= 0 ? SKBlendMode.Src : ToSkia(item.BlendMode),
            Color = SKColors.White.WithAlpha((byte)MathF.Round(Math.Clamp(layer.Opacity, 0, 1) * 255)),
            IsAntialias = !exact && (p.Rotation != 0 || !p.Covers(target.Width, target.Height))
        };
        using var whiten = layer.White > 0 ? SKColorFilter.CreateBlendMode(SKColors.White.WithAlpha((byte)MathF.Round(Math.Clamp(layer.White, 0, 1) * 255)), SKBlendMode.SrcATop) : null;
        paint.ColorFilter = whiten;

        var sampling = exact ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKFilterMode.Linear, sx < 0.6f || sy < 0.6f ? SKMipmapMode.Linear : SKMipmapMode.None);
        var bounds = matrix.MapRect(crop);
        DrawBands(target, (int)Math.Floor(bounds.Top) - 1, (int)Math.Ceiling(bounds.Bottom) + 1, canvas =>
        {
            canvas.Concat(matrix);
            canvas.DrawImage(image, crop, crop, sampling, paint);
        });
    }

    /// <summary>A darkened, unrecognisably soft copy that fills the bars. Made from the finished picture, so masks apply to it too.</summary>
    private static void DrawBackground(PixelBuffer target, PixelBuffer picture, PreparedLayer layer, float offsetX)
    {
        int w = Math.Min(picture.Width, 48), h = Math.Max(2, Math.Min(picture.Height, (int)Math.Round(48.0 * picture.Height / picture.Width)));
        using var small = FrameConverter.Resize(picture, w, h);
        using (var mat = small.AsMat())
            OpenCvSharp.Cv2.GaussianBlur(mat, mat, new OpenCvSharp.Size(0, 0), 2.2, 2.2, OpenCvSharp.BorderTypes.Replicate);

        using var image = small.AsImage();
        float scale = Math.Max((float)target.Width / w, (float)target.Height / h) * 1.08f;
        var area = SKRect.Create((target.Width - w * scale) / 2 + offsetX, (target.Height - h * scale) / 2, w * scale, h * scale);
        using var dim = SKColorFilter.CreateBlendMode(new SKColor(8, 9, 12, 120), SKBlendMode.SrcATop);
        using var paint = new SKPaint { ColorFilter = dim, Color = SKColors.White.WithAlpha((byte)(layer.Opacity * 255)) };
        var clip = SKRect.Create(offsetX, 0, target.Width, target.Height);
        DrawBands(target, 0, target.Height, canvas =>
        {
            canvas.ClipRect(clip);
            canvas.DrawImage(image, area, new SKSamplingOptions(SKFilterMode.Linear), paint);
        });
    }

    private static void DrawMissing(PixelBuffer target, PreparedLayer layer, float offsetX)
    {
        var p = layer.Place;
        var area = SKRect.Create(p.CenterX - p.Width / 2 + offsetX, p.CenterY - p.Height / 2, p.Width, p.Height);
        float size = Math.Clamp(Math.Min(area.Width / 22, area.Height / 9), 6, 60);
        var title = new TextStyle("Bahnschrift", 700, size, spacing: size * 0.06f);
        var detail = new TextStyle("Segoe UI", 400, size * 0.62f);
        DrawBands(target, 0, target.Height, canvas =>
        {
            using var back = new SKPaint { Color = new SKColor(58, 18, 20) };
            using var ink = new SKPaint { Color = new SKColor(255, 214, 208), IsAntialias = true };
            canvas.DrawRect(area, back);
            title.Draw(canvas, "MEDIA OFFLINE", area.MidX, area.MidY, ink, SKTextAlign.Center);
            detail.Draw(canvas, layer.MissingName, area.MidX, area.MidY + size * 1.2f, ink, SKTextAlign.Center);
        });
    }

    private void DrawGraphic(PixelBuffer target, PreparedFrame prepared, PreparedLayer layer, GraphicTrackItem item)
    {
        if (layer.Opacity <= 0)
            return;
        var timeline = prepared.Timeline;
        using var graphic = _graphics.Render(item, timeline.Brand, target.Width, target.Height, prepared.Frame - item.Position, timeline.Fps);
        if (graphic is null)
            return;

        float cx = target.Width / 2f, cy = target.Height / 2f;
        float tx = (float)(item.Evaluate(nameof(IVisualItem.TranslateX), layer.SourceFrame) * target.Width / timeline.Width);
        float ty = (float)(item.Evaluate(nameof(IVisualItem.TranslateY), layer.SourceFrame) * target.Height / timeline.Height);
        float sx = (float)item.Evaluate(nameof(IVisualItem.ScaleX), layer.SourceFrame), sy = (float)item.Evaluate(nameof(IVisualItem.ScaleY), layer.SourceFrame);
        float rotation = (float)item.Evaluate(nameof(IVisualItem.Rotation), layer.SourceFrame);

        var matrix = sx == 1 && sy == 1 && rotation == 0
            ? SKMatrix.CreateTranslation(MathF.Round(graphic.X + tx), MathF.Round(graphic.Y + ty))
            : SKMatrix.CreateTranslation(cx + tx, cy + ty)
                .PreConcat(SKMatrix.CreateRotationDegrees(rotation))
                .PreConcat(SKMatrix.CreateScale(sx, sy))
                .PreConcat(SKMatrix.CreateTranslation(graphic.X - cx, graphic.Y - cy));
        DrawOverlay(target, graphic, matrix, layer.Opacity);
    }

    private static void DrawOverlay(PixelBuffer target, GraphicPicture overlay, SKMatrix matrix, float opacity)
    {
        using var image = overlay.Buffer.AsImage();
        using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)MathF.Round(Math.Clamp(opacity, 0, 1) * 255)) };
        bool exact = matrix is { ScaleX: 1, ScaleY: 1, SkewX: 0, SkewY: 0 };
        var sampling = new SKSamplingOptions(exact ? SKFilterMode.Nearest : SKFilterMode.Linear);
        var bounds = matrix.MapRect(new SKRect(0, 0, overlay.Buffer.Width, overlay.Buffer.Height));
        DrawBands(target, (int)Math.Floor(bounds.Top) - 1, (int)Math.Ceiling(bounds.Bottom) + 1, canvas =>
        {
            canvas.Concat(matrix);
            canvas.DrawImage(image, 0, 0, sampling, paint);
        });
    }

    private static void DrawBurnIn(PixelBuffer target, string label, string timecode)
    {
        float unit = Math.Min(target.Width, target.Height) / 1080f, size = 40 * unit;
        var digits = new TextStyle("Consolas", 700, size);
        var text = new TextStyle("Segoe UI", 600, size * 0.62f);
        float codeWidth = digits.Measure(timecode), labelWidth = label.Length > 0 ? text.Measure(label) + 26 * unit : 0;
        var box = SKRect.Create((target.Width - codeWidth - labelWidth) / 2 - 22 * unit, 34 * unit, codeWidth + labelWidth + 44 * unit, 62 * unit);
        DrawBands(target, (int)box.Top - 1, (int)box.Bottom + 2, canvas =>
        {
            using var back = new SKPaint { Color = new SKColor(0, 0, 0, 165), IsAntialias = true };
            using var ink = new SKPaint { Color = SKColors.White, IsAntialias = true };
            canvas.DrawRoundRect(box, 8 * unit, 8 * unit, back);
            digits.Draw(canvas, timecode, box.Left + 22 * unit, box.MidY + digits.CapHeight / 2, ink);
            if (label.Length > 0)
                text.Draw(canvas, label, box.Left + 22 * unit + codeWidth + 26 * unit, box.MidY + text.CapHeight / 2, ink);
        });
    }

    /// <summary>Skia draws on one core. Horizontal strips of the same picture let it use all of them.</summary>
    private static void DrawBands(PixelBuffer target, int top, int bottom, Action<SKCanvas> draw)
    {
        top = Math.Clamp(top, 0, target.Height);
        bottom = Math.Clamp(bottom, 0, target.Height);
        if (bottom <= top)
            return;

        PixelOps.ForBands(bottom - top, target.Width, (from, to) =>
        {
            var info = new SKImageInfo(target.Width, to - from, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info, target.Pointer + (nint)(top + from) * target.Stride, target.Stride);
            surface.Canvas.Translate(0, -(top + from));
            draw(surface.Canvas);
        });
    }

    public void Dispose()
    {
        _graphics.Dispose();
        _captions.Dispose();
    }
}
