using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PressPlay.Audio;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Timeline;

/// <summary>
/// The clips. Everything is drawn by hand because hundreds of controls with their pictures and waveforms
/// would never scroll smoothly. This part draws; the other one listens to the mouse.
/// </summary>
public sealed partial class TimelineSurface : FrameworkElement
{
    private const double LabelHeight = 17, Gap = 1;

    private readonly EditorSession _session;
    private readonly TimelineViewport _view;
    private readonly DrawingVisual _lanes = new(), _clips = new(), _top = new(), _needle = new();
    private readonly Dictionary<(string Text, int Width, bool Bold, Brush Brush), FormattedText> _texts = new();
    private bool _isStale;

    /// <summary>The empty stretch the user clicked.</summary>
    public (Track Track, int From, int To)? SelectedGap { get; private set; }

    public TimelineSurface(EditorSession session, TimelineViewport view)
    {
        (_session, _view) = (session, view);
        foreach (var visual in new[] { _lanes, _clips, _top, _needle })
            AddVisualChild(visual);
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(_clips, BitmapScalingMode.LowQuality);
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        AllowDrop = true;

        SizeChanged += (_, e) => _view.Resize(e.NewSize.Width, e.NewSize.Height);
        _view.Changed += () =>
        {
            Redraw();
            DrawNeedle();
        };
        session.Changed += () =>
        {
            UpdateContent();
            SelectedGap = null;
            Redraw();
        };
        session.SelectionChanged += () =>
        {
            if (_session.Primary is not null)
                SelectedGap = null;
            Redraw();
        };
        session.Programme.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(session.Programme.Position))
                OnPositionChanged();
        };
        // Pictures and sound arrive from other threads, often many at once.
        session.Thumbnails.StripChanged += _ => Dispatcher.BeginInvoke(DispatcherPriority.Background, Redraw);
        session.Sound.Ready += _ => Dispatcher.BeginInvoke(DispatcherPriority.Background, Redraw);
        session.Library.PosterChanged += _ => Dispatcher.BeginInvoke(DispatcherPriority.Background, Redraw);
        UpdateContent();
    }

    protected override int VisualChildrenCount => 4;
    protected override Visual GetVisualChild(int index) => index switch { 0 => _lanes, 1 => _clips, 2 => _top, _ => _needle };
    protected override HitTestResult HitTestCore(PointHitTestParameters parameters) => new PointHitTestResult(this, parameters.HitPoint);

    private Project Project => _session.Project;

    public void UpdateContent() => _view.SetContent(Project.DurationFrames, Project.Fps, Project.Tracks.Sum(t => t.Height + Gap) + TrackHeaders.FootHeight);

    /// <summary>Draws again before the next refresh of the screen, however many times it is asked for.</summary>
    public void Redraw()
    {
        if (_isStale)
            return;
        _isStale = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _isStale = false;
            DrawLanes();
            DrawClips();
            DrawTop();
        });
    }

    private void OnPositionChanged()
    {
        if (_session.Programme.IsPlaying && _session.Settings.FollowPlayhead && _drag == Drag.None)
            _view.Show(_session.Programme.Position);
        DrawNeedle();
    }

    // ── Where things are ────────────────────────────────────────────────────

    private IEnumerable<(Track Track, double Top)> Lanes()
    {
        double y = -_view.ScrollY;
        foreach (var track in Project.Tracks)
        {
            yield return (track, y);
            y += track.Height + Gap;
        }
    }

    private Rect RectOf(Track track, double top, int position, int length)
    {
        double left = Math.Round(_view.X(position)), right = Math.Round(_view.X(position + length));
        return new Rect(left, top + 1, Math.Max(1.5, right - left), Math.Max(2, track.Height - 2));
    }

    // ── Lanes ───────────────────────────────────────────────────────────────

    private static readonly Brush LaneBrush = Palette.Make("#26282C"), LaneActive = Palette.Make("#303238"), LaneLocked = Hatch(Palette.Make("#26282C"), Palette.Make("#31343A")), GapBrush = Palette.Make("#3A944AF2"), AfterEnd = Palette.Make("#730C0D0F"), TopShadow = Bevel.Down("#8C000000", "#00000000");

    private static Brush Hatch(Brush back, Brush line)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(back, null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
        group.Children.Add(new GeometryDrawing(null, new Pen(line, 2), Geometry.Parse("M-2 6 L6 -2 M2 10 L10 2")));
        var brush = new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 8, 8), ViewboxUnits = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }

    private void DrawLanes()
    {
        using var context = _lanes.RenderOpen();
        context.DrawRectangle(Palette.Bg0, null, new Rect(RenderSize));
        foreach (var (track, top) in Lanes())
        {
            if (top > ActualHeight || top + track.Height < 0)
                continue;
            context.DrawRectangle(track.IsLocked ? LaneLocked : track == _session.ActiveTrack ? LaneActive : LaneBrush, null, new Rect(0, top, ActualWidth, track.Height));
        }

        // The chosen stretch goes through every track.
        if (Project.MarkIn is not null || Project.MarkOut is not null)
        {
            double from = Math.Max(0, _view.X(Project.MarkIn ?? 0)), to = Math.Min(ActualWidth, _view.X(Project.MarkOut ?? Math.Max(Project.DurationFrames, Project.MarkIn ?? 0)));
            if (to > from)
                context.DrawRectangle(Palette.Make("#1E944AF2"), null, new Rect(from, 0, to - from, ActualHeight));
        }
        double end = _view.X(Project.DurationFrames);
        if (Project.DurationFrames > 0 && end < ActualWidth)
            context.DrawRectangle(AfterEnd, null, new Rect(Math.Max(0, end), 0, ActualWidth - Math.Max(0, end), ActualHeight));
        context.DrawRectangle(TopShadow, null, new Rect(0, 0, ActualWidth, 5));
    }

    // ── Clips ───────────────────────────────────────────────────────────────

    private void DrawClips()
    {
        using var context = _clips.RenderOpen();
        int first = _view.First, last = _view.Last;
        foreach (var (track, top) in Lanes())
        {
            if (top > ActualHeight || top + track.Height < 0)
                continue;
            bool isFaint = track.IsHidden || track.IsMuted && track.IsAudio;
            if (isFaint) context.PushOpacity(0.45);

            var items = track.Items.Where(i => i.Overlaps(first, last)).OrderBy(i => i.Position).ToList();
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                bool isLifted = _drag == Drag.Move && _moving.Contains(item);
                if (isLifted) context.PushOpacity(0.35);
                // What the transitions leave free for the name.
                double before = i > 0 && item is MediaTrackItem ? Math.Max(0, items[i - 1].EndPosition - item.Position) : 0, after = i + 1 < items.Count && item is MediaTrackItem ? Math.Max(0, item.EndPosition - items[i + 1].Position) : 0;
                DrawItem(context, track, item, RectOf(track, top, item.Position, item.Length), before * _view.PixelsPerFrame, after * _view.PixelsPerFrame);
                if (isLifted) context.Pop();
            }
            for (int i = 1; i < items.Count; i++)
                if (items[i] is MediaTrackItem && items[i - 1].EndPosition > items[i].Position)
                    DrawTransition(context, items[i], RectOf(track, top, items[i].Position, Math.Min(items[i - 1].EndPosition, items[i].EndPosition) - items[i].Position));
            if (isFaint) context.Pop();
        }
    }

    private Brush Colour(Track track, TrackItemBase item) => item switch
    {
        GraphicTrackItem => Palette.Graphics,
        CaptionTrackItem => Palette.Captions,
        _ => track.IsVideo && track.Role == TrackRole.Graphics ? Palette.Picture : Palette.Of(track.Role)
    };

    /// <summary>The lacquer of a kind of clip: its body, the strip with the name, the sound drawn on it and the line around it.</summary>
    private sealed record Lacquer(Brush Body, Brush Label, Brush Wave, Brush Outline);

    private static readonly Dictionary<Color, Lacquer> Shades = new();

    private static Lacquer ShadesOf(Brush brush)
    {
        var color = ((SolidColorBrush)brush).Color;
        if (Shades.TryGetValue(color, out var shades))
            return shades;
        return Shades[color] = new Lacquer(Bevel.Down(Palette.Darker(color, 0.4), Palette.Darker(color, 0.62)), Bevel.Of(Palette.Darker(color, 0.12)).Body, Bevel.Down(Palette.Lighter(color, 0.62), Palette.Lighter(color, 0.26)), Palette.Make(Palette.Darker(color, 0.85)));
    }

    private static readonly Lacquer Broken = new(Hatch(Palette.Make("#4A1D18"), Palette.Make("#6B2C24")), Bevel.Of(Palette.Make("#B3402F").Color).Body, Brushes.Gray, Palette.Make("#1E0906"));
    private static readonly Brush LightLine = Palette.Make("#66FFFFFF"), SideLight = Palette.Make("#2EFFFFFF"), ShadeLine = Palette.Make("#59000000");

    /// <summary>Light on the upper and left edges and shadow on the others, over whatever the clip shows.</summary>
    private static void Relief(DrawingContext context, Rect r, double radius)
    {
        context.DrawRectangle(ShadeLine, null, new Rect(r.X, r.Bottom - 1, r.Width, 1));
        context.DrawRectangle(ShadeLine, null, new Rect(r.Right - 1, r.Y, 1, r.Height));
        context.DrawRectangle(SideLight, null, new Rect(r.X, r.Y, 1, r.Height));
        context.DrawRectangle(LightLine, null, new Rect(r.X + radius * 0.5, r.Y, Math.Max(0, r.Width - radius), 1));
    }

    private static readonly Pen SelectedPen = FrozenPen(Brushes.White, 2), SelectedShade = FrozenPen(Palette.Make("#8C000000"), 1), HoverPen = FrozenPen(Palette.Make("#8CFFFFFF"), 1), EdgePen = FrozenPen(Palette.Make("#5A000000"), 1), FadePen = FrozenPen(Palette.Make("#B0FFFFFF"), 1),
        VolumePen = FrozenPen(Palette.Make("#E6FFFFFF"), 1.2), SnapPen = FrozenPen(Palette.AccentLight, 1), NeedlePen = FrozenPen(Brushes.White, 1.4), NeedleShadow = FrozenPen(Palette.Make("#70000000"), 3.6);
    private static readonly Brush FadeShade = Palette.Make("#8C08090C"), PictureShade = Palette.Make("#59000000");

    private static Pen FrozenPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    private void DrawItem(DrawingContext context, Track track, TrackItemBase item, Rect rect, double before, double after)
    {
        var clip = Project.ClipOf(item);
        bool isMissing = item is MediaTrackItem && clip is null or { IsOffline: true } or { Status: MediaStatus.Failed };
        var (body, label, wave, outline) = isMissing ? Broken : ShadesOf(Colour(track, item));
        double radius = Math.Min(3, rect.Width / 3);
        var outside = rect;

        if (!item.IsEnabled) context.PushOpacity(0.38);
        context.DrawRoundedRectangle(outline, null, rect, radius, radius);
        if (rect.Width > 4)
        {
            rect = Bevel.Inset(rect, 1);
            context.DrawRoundedRectangle(body, null, rect, radius - 0.5, radius - 0.5);
            var shape = new RectangleGeometry(rect, radius - 0.5, radius - 0.5);
            shape.Freeze();
            context.PushClip(shape);
            bool hasLabel = outside.Height >= 40;
            var content = hasLabel ? new Rect(rect.X, rect.Y + LabelHeight, rect.Width, rect.Height - LabelHeight) : rect;

            if (item is TrackItem picture && clip is not null)
            {
                bool showsSound = clip.Info.HasAudio && !picture.IsMuted && picture.Speed > 0 && content.Height > 26;
                double film = showsSound ? Math.Round(content.Height * 0.62) : content.Height;
                DrawFilm(context, picture, clip, new Rect(content.X, content.Y, content.Width, film));
                if (showsSound)
                {
                    var below = new Rect(content.X, content.Y + film, content.Width, content.Height - film);
                    context.DrawRectangle(body, null, below);
                    DrawWave(context, picture, clip, below, wave, fromBottom: true);
                }
            }
            else if (item is AudioTrackItem sound && clip is not null)
                DrawWave(context, sound, clip, content, wave, fromBottom: false);

            if (hasLabel)
            {
                context.DrawRectangle(label, null, new Rect(rect.X, rect.Y, rect.Width, LabelHeight));
                context.DrawRectangle(ShadeLine, null, new Rect(rect.X, rect.Y + LabelHeight, rect.Width, 1));
            }
            else if (item is TrackItem)
                context.DrawRectangle(PictureShade, null, rect);
            DrawLabel(context, item, clip, isMissing, new Rect(rect.X + before, hasLabel ? rect.Y : rect.Y + Math.Max(0, (rect.Height - LabelHeight) / 2), Math.Max(0, rect.Width - before - after), LabelHeight), hasLabel ? content : default);
            Relief(context, rect, radius);
            DrawFades(context, item, rect);
            if (item is MediaTrackItem media && (item is AudioTrackItem || item.IsSelected || item == _hovered) && !media.IsMuted && clip?.Info.HasAudio != false && media.Speed > 0)
                DrawVolume(context, media, VolumeArea(item, outside));
            context.Pop();
        }
        if (!item.IsEnabled) context.Pop();

        bool isTarget = _dropTarget == item;
        rect = outside;
        if (item.IsSelected || isTarget)
        {
            context.DrawRoundedRectangle(null, isTarget ? TargetPen : SelectedPen, new Rect(rect.X + 1, rect.Y + 1, Math.Max(0.5, rect.Width - 2), rect.Height - 2), radius, radius);
            if (rect.Width > 8) context.DrawRectangle(null, SelectedShade, new Rect(rect.X + 2.5, rect.Y + 2.5, rect.Width - 5, rect.Height - 5));
        }
        else if (item == _hovered)
            context.DrawRoundedRectangle(null, HoverPen, new Rect(rect.X + 0.5, rect.Y + 0.5, Math.Max(0.5, rect.Width - 1), rect.Height - 1), radius, radius);

        if ((item.IsSelected || item == _hovered) && rect.Width > 44 && _session.Tool == TimelineTool.Select && !track.IsLocked)
        {
            foreach (var handle in new[] { FadeHandle(item, rect, isIn: true), FadeHandle(item, rect, isIn: false) })
                Bevel.Knob(context, handle, 5.5, false, 1);
        }
    }

    private static readonly Pen TargetPen = FrozenPen(Palette.AccentLight, 3);

    /// <summary>Part of an item where its volume line is drawn.</summary>
    private Rect VolumeArea(TrackItemBase item, Rect rect)
    {
        double label = rect.Height >= 40 ? LabelHeight : 0, height = rect.Height - label;
        if (item is not TrackItem)
            return new Rect(rect.X, rect.Y + label + 2, rect.Width, Math.Max(1, height - 4));
        double film = height > 26 ? Math.Round(height * 0.62) : 0;
        return new Rect(rect.X, rect.Y + label + film, rect.Width, Math.Max(1, height - film));
    }

    private Point FadeHandle(TrackItemBase item, Rect rect, bool isIn)
    {
        double x = isIn ? rect.X + Math.Max(9, item.FadeInFrame * _view.PixelsPerFrame) : rect.Right - Math.Max(9, item.FadeOutFrame * _view.PixelsPerFrame);
        return new Point(Math.Clamp(x, rect.X + 9, rect.Right - 9), rect.Y + (rect.Height >= 40 ? LabelHeight / 2 : 8));
    }

    /// <summary>Volume from silence at the bottom to +12 dB at the top; as recorded in the middle.</summary>
    internal static double VolumeToHeight(double gain) => Math.Sqrt(Math.Clamp(gain, 0, 4) / 4);
    internal static double HeightToVolume(double height) => Math.Pow(Math.Clamp(height, 0, 1), 2) * 4;

    private void DrawVolume(DrawingContext context, MediaTrackItem item, Rect area)
    {
        double Y(double gain) => area.Bottom - VolumeToHeight(gain) * area.Height;
        if (item.VolumeKeyframes.Count == 0)
        {
            context.DrawLine(VolumePen, new Point(Math.Max(0, area.X), Y(item.Volume)), new Point(Math.Min(ActualWidth, area.Right), Y(item.Volume)));
            return;
        }
        double from = Math.Max(area.X, 0), to = Math.Min(area.Right, ActualWidth);
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            bool isFirst = true;
            for (double x = from; x <= to + 3; x += 4)
            {
                double at = Math.Min(x, to);
                var p = new Point(at, Y(item.VolumeKeyframes.Evaluate(item.SourceFrameAt(_view.FrameAt(at)), item.Volume) * 1));
                if (isFirst) g.BeginFigure(p, false, false);
                else g.LineTo(p, true, true);
                isFirst = false;
            }
        }
        line.Freeze();
        context.DrawGeometry(null, VolumePen, line);
        foreach (var key in item.VolumeKeyframes.Keys)
        {
            double x = KeyX(item, key.Frame);
            if (x < from - 5 || x > to + 5)
                continue;
            var c = new Point(x, Y(key.Value));
            context.DrawEllipse(key == _keyframe ? Palette.AccentLight : Brushes.White, EdgePen, c, 4, 4);
        }
    }

    private double KeyX(MediaTrackItem item, int sourceFrame) => _view.X(item.Position + (item.Speed > 0 ? (sourceFrame - item.Start) / item.Speed : 0));

    private void DrawLabel(DrawingContext context, TrackItemBase item, ProjectClip? clip, bool isMissing, Rect strip, Rect content)
    {
        // The name stays in view while the start of the clip is scrolled away.
        double x = Math.Max(strip.X, 0) + 5, right = Math.Min(strip.Right, ActualWidth) - 5;
        if (right - x < 12)
            return;

        void Badge(IconKind icon)
        {
            if (right - x < 30)
                return;
            right -= 13;
            context.PushTransform(new TranslateTransform(right, strip.Y + 2.5));
            IconLibrary.Draw(context, icon, 12, Brushes.White, null, 2);
            context.Pop();
            right -= 2;
        }
        void Word(string text)
        {
            var drawn = Text(text, 60, true, Brushes.White);
            if (right - x < drawn.Width + 24)
                return;
            right -= drawn.Width;
            Engrave(context, drawn, Text(text, 60, true, Palette.TextShadow), new Point(right, strip.Y + (LabelHeight - drawn.Height) / 2));
            right -= 5;
        }

        if (item is MediaTrackItem media)
        {
            if (isMissing) Badge(IconKind.Warning);
            if (media.IsFreezeFrame) Badge(IconKind.Freeze);
            else if (Math.Abs(media.Speed - 1) > 0.001) Word($"{media.Speed * 100:0}%");
            if (item is TrackItem picture)
            {
                if (picture.Effects.Any(e => e is Effects.IdentityMaskEffect && e.IsActive)) Badge(IconKind.Pixelate);
                if (picture.Effects.Any(e => e is Effects.ChromaKeyEffect && e.IsActive)) Badge(IconKind.ChromaKey);
                if (picture.Effects.Any(e => e is Effects.ColorCorrectionEffect && e.IsActive)) Badge(IconKind.Looks);
                if (picture.IsAnimated()) Badge(IconKind.Keyframe);
            }
            if (media.DisguiseVoice) Badge(IconKind.Shield);
            if (media.LinkId is not null) Badge(IconKind.Link);
            if (media.IsMuted && clip?.Info.HasAudio == true && media.LinkId is null) Badge(IconKind.SpeakerMuted);
        }

        if (item is GraphicTrackItem graphic)
        {
            context.PushTransform(new TranslateTransform(x, strip.Y + 2));
            IconLibrary.Draw(context, GraphicNames.IconOf(graphic.Kind), 13, Brushes.White, null, 2);
            context.Pop();
            x += 18;
        }
        string name = item is GraphicTrackItem g ? (g.Title.Length > 0 ? g.Title : GraphicNames.NameOf(g.Kind)) : item is CaptionTrackItem c ? c.Text : clip is { Speaker.Length: > 0 } && item.Name.Length == 0 ? clip.Speaker : item.DisplayName;
        if (right - x > 8)
        {
            name = name.ReplaceLineEndings(" ");
            var text = Text(name, (int)(right - x), false, Brushes.White);
            Engrave(context, text, Text(name, (int)(right - x), false, Palette.TextShadow), new Point(x, strip.Y + (LabelHeight - text.Height) / 2));
        }
        if (item is GraphicTrackItem { Subtitle.Length: > 0 } sub && content.Height > 18 && right - x > 8)
        {
            var text = Text(sub.Subtitle.ReplaceLineEndings(" "), (int)(Math.Min(content.Right, ActualWidth) - Math.Max(content.X, 0) - 10), false, Palette.TextSoft);
            context.DrawText(text, new Point(Math.Max(content.X, 0) + 5, content.Y + 3));
        }
        if (isMissing && content.Height > 16)
        {
            var text = Text(clip?.Status == MediaStatus.Failed ? "This file can't be read" : "File not found", (int)Math.Max(12, right - x), false, Palette.Bad);
            context.DrawText(text, new Point(Math.Max(content.X, 0) + 5, content.Y + 3));
        }
    }

    private static void Engrave(DrawingContext context, FormattedText text, FormattedText shadow, Point at)
    {
        context.DrawText(shadow, new Point(at.X, at.Y - 1));
        context.DrawText(text, at);
    }

    private static readonly Typeface Normal = new(Palette.Body, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), Figures = new(Palette.Body, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private FormattedText Text(string text, int width, bool isFigure, Brush brush)
    {
        var key = (text, width / 8, isFigure, brush);
        if (_texts.TryGetValue(key, out var known))
            return known;
        if (_texts.Count > 600)
            _texts.Clear();
        return _texts[key] = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, isFigure ? Figures : Normal, 11, brush, null, TextFormattingMode.Display, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(8, width / 8 * 8), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
        };
    }

    private void DrawFades(DrawingContext context, TrackItemBase item, Rect rect)
    {
        void Fade(double edge, double inner)
        {
            var shape = new StreamGeometry();
            using (var g = shape.Open())
            {
                g.BeginFigure(new Point(edge, rect.Top), true, true);
                g.LineTo(new Point(inner, rect.Top), true, false);
                g.LineTo(new Point(edge, rect.Bottom), true, false);
            }
            shape.Freeze();
            context.DrawGeometry(FadeShade, null, shape);
            context.DrawLine(FadePen, new Point(edge, rect.Bottom), new Point(inner, rect.Top));
        }
        if (item.FadeInFrame > 0) Fade(rect.X, rect.X + item.FadeInFrame * _view.PixelsPerFrame);
        if (item.FadeOutFrame > 0) Fade(rect.Right, rect.Right - item.FadeOutFrame * _view.PixelsPerFrame);
    }

    private static readonly Brush TransitionBrush = Bevel.Down("#E05B5F67", "#E02E3035"), TransitionTone = Bevel.Down("#D8C9A6FF", "#D87A3FD0");
    private static readonly Pen TransitionEdge = FrozenPen(Palette.LineStrong, 1);

    private void DrawTransition(DrawingContext context, TrackItemBase incoming, Rect rect)
    {
        if (rect.Width < 2)
            return;
        context.DrawRectangle(TransitionBrush, null, rect);
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(rect.BottomLeft, true, true);
            g.LineTo(rect.TopRight, false, false);
            g.LineTo(rect.BottomRight, false, false);
        }
        shape.Freeze();
        context.DrawGeometry(TransitionTone, null, shape);
        Relief(context, Bevel.Inset(rect, 1), 0);
        context.DrawRectangle(null, incoming == _hoveredTransition ? SelectedPen : TransitionEdge, new Rect(rect.X + 0.5, rect.Y + 0.5, Math.Max(0, rect.Width - 1), rect.Height - 1));
    }

    private void DrawFilm(DrawingContext context, TrackItem item, ProjectClip clip, Rect area)
    {
        if (area.Height < 14 || area.Width < 8)
            return;
        double aspect = clip.Info.AspectRatio > 0 ? Math.Clamp(clip.Info.AspectRatio, 0.4, 3) : 16.0 / 9, tile = Math.Max(12, area.Height * aspect);
        if (item.IsImage)
        {
            if (clip.Thumbnail is { } still)
                for (double x = area.X; x < Math.Min(area.Right, ActualWidth); x += tile)
                    if (x + tile > 0)
                        context.DrawImage(still, new Rect(x, area.Y, tile, area.Height));
            return;
        }

        var strip = clip.IsOffline ? null : _session.Thumbnails.StripOf(clip.FilePath, clip.Info);
        double seconds = 1 / FrameRates.Exact(Project.Fps);
        int from = Math.Max(0, (int)((0 - area.X) / tile));
        for (int i = from; ; i++)
        {
            double x = area.X + i * tile;
            if (x >= area.Right || x > ActualWidth)
                break;
            double middle = Math.Min(x + tile / 2, area.Right - 1);
            var picture = strip?.At(item.SourceFrameAt(item.Position + (middle - area.X) / _view.PixelsPerFrame) * seconds) ?? clip.Thumbnail;
            if (picture is not null)
                context.DrawImage(picture, new Rect(x, area.Y, tile + 0.5, area.Height));
        }
    }

    private void DrawWave(DrawingContext context, MediaTrackItem item, ProjectClip clip, Rect area, Brush brush, bool fromBottom)
    {
        if (area.Height < 6 || area.Width < 3 || item.Speed <= 0 || clip.IsOffline || !clip.Info.HasAudio)
            return;
        double seconds = 1 / FrameRates.Exact(Project.Fps);
        var sound = _session.Sound.TryGet(MediaLibrary.Describe(clip), new AudioVariant(1, false, false), 0, clip.Info.Duration);
        if (sound is null)
        {
            // Still being read: a quiet line says that there will be something here.
            double middle = fromBottom ? area.Bottom - 2 : area.Y + area.Height / 2;
            context.DrawLine(EdgePen, new Point(Math.Max(area.X, 0), middle), new Point(Math.Min(area.Right, ActualWidth), middle));
            return;
        }

        double from = Math.Max(area.X, 0), to = Math.Min(area.Right, ActualWidth);
        int columns = (int)(to - from);
        if (columns < 2)
            return;
        double perPixel = item.Speed * seconds / _view.PixelsPerFrame, start = (item.SourceFrameAt(_view.FrameAt(from))) * seconds - clip.AudioDelay;
        bool isAnimated = item.VolumeKeyframes.Count > 0;
        double half = fromBottom ? area.Height - 2 : area.Height / 2 - 1, axis = fromBottom ? area.Bottom : area.Y + area.Height / 2;
        var heights = new double[columns + 1];
        for (int i = 0; i <= columns; i++)
        {
            double s = start + i * perPixel, level = Loudest(sound, s, s + perPixel);
            double gain = isAnimated ? item.VolumeKeyframes.Evaluate(item.SourceFrameAt(_view.FrameAt(from + i)), item.Volume) : item.Volume;
            heights[i] = Math.Max(0.5, Math.Pow(Math.Min(1, level * gain), 0.65) * half);
        }

        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(from, axis), true, true);
            var points = new List<Point>(columns * 2 + 4);
            for (int i = 0; i <= columns; i++)
                points.Add(new Point(from + i, axis - heights[i]));
            if (!fromBottom)
                for (int i = columns; i >= 0; i--)
                    points.Add(new Point(from + i, axis + heights[i]));
            else
                points.Add(new Point(from + columns, axis));
            g.PolyLineTo(points, false, false);
        }
        shape.Freeze();
        if (item.IsMuted) context.PushOpacity(0.3);
        context.DrawGeometry(brush, null, shape);
        if (item.IsMuted) context.Pop();
    }

    /// <summary>Highest level (0 … 1) between two moments of the recording.</summary>
    private static double Loudest(PcmAudio sound, double from, double to)
    {
        double scale = PcmAudio.PeaksPerSecond / (double)PcmAudio.SampleRate, a = sound.SampleAt(from), b = sound.SampleAt(to);
        if (b < 0 || a > sound.Frames)
            return 0;
        if ((b - a) * scale < 0.8)
        {
            var (min, max) = sound.Range(a, Math.Max(b, a + 1));
            return Math.Max(Math.Abs(min), Math.Abs(max));
        }
        var peaks = sound.Peaks;
        int first = Math.Max(0, (int)(a * scale)), last = Math.Min(peaks.Length - 1, (int)(b * scale)), most = 0;
        for (int i = first; i <= last; i++)
            most = Math.Max(most, Math.Max(-peaks[i].Min, peaks[i].Max));
        return most / 127.0;
    }

    // ── What moves with the mouse ───────────────────────────────────────────

    private sealed record Ghost(Track? Track, int Position, int Length, string Text, Brush Colour, bool IsAbove = false);

    private List<Ghost> _ghosts = new();
    private int? _snapLine;
    private int? _insertLine;
    private Rect? _marquee;
    private string _hint = "";
    private Point _hintAt;

    private void DrawTop()
    {
        using var context = _top.RenderOpen();
        double contentBottom = 0;
        foreach (var (track, top) in Lanes())
        {
            contentBottom = top + track.Height;
            foreach (var ghost in _ghosts.Where(g => g.Track == track))
                DrawGhost(context, ghost, RectOf(track, top, ghost.Position, ghost.Length));
            if (SelectedGap is { } gap && gap.Track == track)
                context.DrawRectangle(GapBrush, SnapPen, new Rect(_view.X(gap.From) + 0.5, top + 1.5, Math.Max(1, (gap.To - gap.From) * _view.PixelsPerFrame - 1), track.Height - 3));
        }
        // On a track that doesn't exist yet.
        foreach (var ghost in _ghosts.Where(g => g.Track is null))
            DrawGhost(context, ghost, new Rect(_view.X(ghost.Position), ghost.IsAbove ? 2 : Math.Min(contentBottom + 3, ActualHeight - 34), Math.Max(2, ghost.Length * _view.PixelsPerFrame), 32));

        if (_marquee is { } box)
            context.DrawRectangle(Palette.AccentTone, SnapPen, box);
        if (_snapLine is { } snap)
            context.DrawLine(SnapPen, new Point(Math.Round(_view.X(snap)) + 0.5, 0), new Point(Math.Round(_view.X(snap)) + 0.5, ActualHeight));
        if (_insertLine is { } insert)
        {
            double x = Math.Round(_view.X(insert));
            context.DrawRectangle(Palette.AccentLight, null, new Rect(x - 1, 0, 2, ActualHeight));
            context.PushTransform(new TranslateTransform(x + 5, 6));
            IconLibrary.Draw(context, IconKind.Insert, 18, Palette.AccentLight);
            context.Pop();
        }
        if (_session.Tool == TimelineTool.Razor && _razorAt is { } cut && _hovered is not null)
        {
            var (_, top) = Lanes().FirstOrDefault(l => l.Track == Project.TrackOf(_hovered));
            context.DrawLine(FrozenPen(Palette.Warn, 1.4), new Point(Math.Round(_view.X(cut)) + 0.5, top), new Point(Math.Round(_view.X(cut)) + 0.5, top + (Project.TrackOf(_hovered)?.Height ?? 0)));
        }
        if (_hint.Length > 0)
        {
            var text = new FormattedText(_hint, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Normal, 12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            double x = Math.Clamp(_hintAt.X + 14, 2, Math.Max(2, ActualWidth - text.Width - 18)), y = Math.Clamp(_hintAt.Y - 30, 2, Math.Max(2, ActualHeight - 26));
            Bevel.Plate(context, new Rect(x, y, text.Width + 16, 24), new CornerRadius(3), Bevel.Popup, 1);
            context.DrawText(text, new Point(x + 8, y + (24 - text.Height) / 2));
        }
    }

    private void DrawGhost(DrawingContext context, Ghost ghost, Rect rect)
    {
        var body = ShadesOf(ghost.Colour).Label;
        context.PushOpacity(0.82);
        context.DrawRoundedRectangle(body, SelectedPen, new Rect(rect.X + 0.5, rect.Y + 0.5, Math.Max(1, rect.Width - 1), rect.Height - 1), 4, 4);
        if (rect.Width > 24)
        {
            context.PushClip(new RectangleGeometry(rect));
            context.DrawText(Text(ghost.Text, (int)Math.Max(8, rect.Width - 10), false, Brushes.White), new Point(Math.Max(rect.X, 0) + 6, rect.Y + 3));
            context.Pop();
        }
        context.Pop();
    }

    private void DrawNeedle()
    {
        using var context = _needle.RenderOpen();
        double x = Math.Round(_view.X(_session.Programme.Position)) + 0.5;
        if (x < -2 || x > ActualWidth + 2)
            return;
        context.DrawLine(NeedleShadow, new Point(x, 0), new Point(x, ActualHeight));
        context.DrawLine(NeedlePen, new Point(x, 0), new Point(x, ActualHeight));
    }
}
