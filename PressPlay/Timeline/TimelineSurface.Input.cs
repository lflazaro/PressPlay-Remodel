using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PressPlay.Common;
using PressPlay.Editing;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Timeline;

/// <summary>Where the user pressed the right button.</summary>
public sealed record TimelineSpot(Track? Track, TrackItemBase? Item, int Frame, (int From, int To)? Gap);

public sealed partial class TimelineSurface
{
    private enum Drag { None, Press, Marquee, Move, TrimStart, TrimEnd, Roll, Slip, FadeIn, FadeOut, Volume, VolumeKey, Pan }
    private enum Part { None, Body, LeftEdge, RightEdge, FadeIn, FadeOut, Volume, VolumeKey, Transition }

    private readonly record struct Hit(Track? Track, TrackItemBase? Item, Part Part, Keyframe? Key, double Top);

    /// <summary>Values an item had before the drag started.</summary>
    private readonly record struct Before(TrackItemBase Item, int Position, int Length, double Start, int FadeIn, int FadeOut)
    {
        public static Before Of(TrackItemBase i) => new(i, i.Position, i.Length, i.Start, i.FadeInFrame, i.FadeOutFrame);
        public void Restore() => (Item.Position, Item.Length, Item.Start, Item.FadeInFrame, Item.FadeOutFrame) = (Position, Length, Start, FadeIn, FadeOut);
    }

    private const double SnapReach = 9;

    private Drag _drag;
    private TrackItemBase? _hovered, _hoveredTransition, _dropTarget, _dragged, _rollLeft;
    private Keyframe? _keyframe;
    private Point _pressed, _lastMouse;
    private double _pressedFrame, _pressedScrollX, _pressedScrollY, _startVolume;
    private int? _razorAt;
    private int _needleBefore, _dragDelta;
    private bool _collapseOnRelease;
    private HashSet<TrackItemBase> _moving = new();
    private List<Before> _before = new();
    private List<(TrackItemBase Item, Track? Track, int Position)> _moves = new();
    private bool _newTrackAbove, _newTrackBelow;
    private int[] _snapPoints = Array.Empty<int>();
    private DispatcherTimer? _scroller;

    /// <summary>Help for whatever is under the mouse.</summary>
    public event Action<string>? HelpChanged;
    public event Action<TimelineSpot>? ContextRequested;

    /// <summary>A graphic was double-clicked.</summary>
    public event Action? EditRequested;

    /// <summary>A clip was double-clicked, at a moment of its material in seconds.</summary>
    public event Action<ProjectClip, double>? SourceRequested;

    /// <summary>A file is about to be placed on the story.</summary>
    public event Action<ProjectClip>? ClipPlacing;

    // ── What is under the mouse ─────────────────────────────────────────────

    private Hit At(Point p)
    {
        foreach (var (track, top) in Lanes())
        {
            if (p.Y < top || p.Y >= top + track.Height + Gap)
                continue;
            var near = track.Items.Select(i => (Item: i, Rect: RectOf(track, top, i.Position, i.Length))).Where(c => p.X >= c.Rect.X - 3 && p.X <= c.Rect.Right + 3).ToList();
            if (near.Count == 0)
                return new Hit(track, null, Part.None, null, top);
            var inside = near.Where(c => p.X >= c.Rect.X && p.X < c.Rect.Right).OrderBy(c => c.Item.Position).ToList();

            // Two at once: this is a transition.
            if (inside.Count == 2 && inside[1].Item is MediaTrackItem)
            {
                double from = inside[1].Rect.X, to = Math.Min(inside[0].Rect.Right, inside[1].Rect.Right), edge = Math.Min(6, (to - from) / 4);
                if (!track.IsLocked && p.X < from + edge) return new Hit(track, inside[1].Item, Part.LeftEdge, null, top);
                if (!track.IsLocked && p.X > to - edge) return new Hit(track, inside[0].Item, Part.RightEdge, null, top);
                return new Hit(track, inside[1].Item, Part.Transition, null, top);
            }

            var (item, rect) = inside.Count > 0 ? inside[^1] : near.MinBy(c => Math.Min(Math.Abs(p.X - c.Rect.X), Math.Abs(p.X - c.Rect.Right)));
            if (track.IsLocked)
                return new Hit(track, item, Part.Body, null, top);

            if ((item.IsSelected || item == _hovered) && rect.Width > 44)
            {
                if ((FadeHandle(item, rect, true) - p).Length < 8) return new Hit(track, item, Part.FadeIn, null, top);
                if ((FadeHandle(item, rect, false) - p).Length < 8) return new Hit(track, item, Part.FadeOut, null, top);
            }
            double reach = Math.Min(7, rect.Width / 4);
            if (p.X < rect.X + reach) return new Hit(track, item, Part.LeftEdge, null, top);
            if (p.X > rect.Right - reach) return new Hit(track, item, Part.RightEdge, null, top);

            if (item is MediaTrackItem { IsMuted: false, Speed: > 0 } media && (item is AudioTrackItem || item.IsSelected || item == _hovered) && Project.ClipOf(item)?.Info.HasAudio != false && rect.Height > 30)
            {
                var area = VolumeArea(item, rect);
                foreach (var key in media.VolumeKeyframes.Keys)
                    if ((new Point(KeyX(media, key.Frame), area.Bottom - VolumeToHeight(key.Value) * area.Height) - p).Length < 7)
                        return new Hit(track, item, Part.VolumeKey, key, top);
                double gain = media.VolumeKeyframes.Evaluate(media.SourceFrameAt(_view.FrameAt(p.X)), media.Volume);
                if (area.Contains(p) && Math.Abs(p.Y - (area.Bottom - VolumeToHeight(gain) * area.Height)) < 5)
                    return new Hit(track, item, Part.Volume, null, top);
            }
            return new Hit(track, item, Part.Body, null, top);
        }
        return new Hit(null, null, Part.None, null, 0);
    }

    private void Hover(Point p)
    {
        var hit = At(p);
        bool isRazor = _session.Tool == TimelineTool.Razor;
        var transition = hit.Part == Part.Transition ? hit.Item : null;
        int? razor = isRazor && hit.Item is not null ? Snap((int)Math.Round(_view.FrameAt(p.X)), 0) : null;
        if (hit.Item != _hovered || hit.Key != _keyframe || transition != _hoveredTransition || razor != _razorAt)
        {
            (_hovered, _keyframe, _hoveredTransition, _razorAt) = (hit.Item, hit.Key, transition, razor);
            Redraw();
        }

        Cursor = isRazor ? hit.Item is null ? Cursors.Arrow : Cursors.IBeam : hit.Part switch
        {
            Part.LeftEdge or Part.RightEdge => Cursors.SizeWE,
            Part.Volume or Part.VolumeKey => Cursors.SizeNS,
            Part.FadeIn or Part.FadeOut => Cursors.Hand,
            _ => Cursors.Arrow
        };
        HelpChanged?.Invoke(isRazor ? "Click to cut · V: selection tool" : hit.Part switch
        {
            Part.LeftEdge or Part.RightEdge => "Drag to trim · Ctrl: ripple · Alt: roll the cut",
            Part.FadeIn or Part.FadeOut => "Drag to fade",
            Part.Volume => "Drag to change volume · Ctrl+click: add point",
            Part.VolumeKey => "Drag the point · Drag it out to remove it",
            Part.Transition => "Transition · Drag an edge to change its length",
            Part.Body when hit.Track is { IsLocked: true } => "Track locked",
            Part.Body => "Drag to move · Ctrl: insert · Alt: copy",
            _ => hit.Track is null ? "" : "Click to move the playhead · Drag to select"
        });
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_drag != Drag.None)
            return;
        (_hovered, _hoveredTransition, _razorAt, _keyframe) = (null, null, null, null);
        HelpChanged?.Invoke("");
        Redraw();
    }

    // ── Snapping ────────────────────────────────────────────────────────────

    private void CollectSnapPoints(IReadOnlySet<TrackItemBase> except, bool withNeedle = true)
    {
        var points = new SortedSet<int>(_session.Editor.Edges(i => !except.Contains(i)));
        if (withNeedle) points.Add(_session.Programme.Position);
        foreach (var marker in Project.Markers) points.Add(marker.Frame);
        foreach (var segment in Project.Rundown.Where(s => s is { IsPlaced: true, IsFloated: false })) points.UnionWith(new[] { segment.StartFrame!.Value, segment.EndFrame!.Value });
        if (Project.MarkIn is { } markIn) points.Add(markIn);
        if (Project.MarkOut is { } markOut) points.Add(markOut);
        _snapPoints = points.ToArray();
    }

    /// <summary>Holding Shift does the opposite of the snapping button.</summary>
    private bool IsSnapping => Project.IsSnappingEnabled != Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

    /// <summary>The nearest interesting frame if any of the given places comes close to one.</summary>
    private int Snap(int frame, params int[] offsets)
    {
        _snapLine = null;
        if (!IsSnapping || _snapPoints.Length == 0)
            return frame;
        int reach = (int)Math.Ceiling(SnapReach / _view.PixelsPerFrame), best = int.MaxValue, result = frame;
        foreach (int offset in offsets)
        {
            int at = frame + offset, index = Array.BinarySearch(_snapPoints, at);
            if (index < 0) index = ~index;
            foreach (int i in new[] { index - 1, index })
                if (i >= 0 && i < _snapPoints.Length && Math.Abs(_snapPoints[i] - at) is var distance && distance <= reach && distance < best)
                    (best, result, _snapLine) = (distance, _snapPoints[i] - offset, _snapPoints[i]);
        }
        return result;
    }

    // ── Pressing ────────────────────────────────────────────────────────────

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var p = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Middle)
        {
            Begin(Drag.Pan, p);
            Cursor = Cursors.ScrollAll;
            return;
        }

        var hit = At(p);
        if (hit.Track is { } lane && _session.ActiveTrack != lane)
        {
            _session.ActiveTrack = lane;
            Redraw();
        }
        int frame = Math.Max(0, (int)Math.Floor(_view.FrameAt(p.X)));

        if (e.ChangedButton == MouseButton.Right)
        {
            if (hit.Item is { IsSelected: false } other)
                _session.Select(other);
            var gap = GapAt(hit.Track, frame);
            if (hit.Item is null)
                _session.Select(null);
            ContextRequested?.Invoke(new TimelineSpot(hit.Track, hit.Item, frame, gap));
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Left)
            return;
        e.Handled = true;

        if (e.ClickCount == 2 && hit.Item is { } chosen)
        {
            if (chosen is GraphicTrackItem or CaptionTrackItem)
                EditRequested?.Invoke();
            else if (chosen is MediaTrackItem media && Project.ClipOf(media) is { } clip)
                SourceRequested?.Invoke(clip, FrameRates.ToSeconds((int)media.SourceFrameAt(frame), Project.Fps));
            return;
        }

        CollectSnapPoints(new HashSet<TrackItemBase>());
        if (hit.Item is null)
        {
            Begin(Drag.Press, p);
            return;
        }

        if (_session.Tool == TimelineTool.Razor)
        {
            _session.Editor.Split(Snap((int)Math.Round(_view.FrameAt(p.X)), 0), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? Project.AllItems.ToList() : new[] { hit.Item });
            _session.CommitEdit("Split");
            _snapLine = null;
            return;
        }

        var modifiers = Keyboard.Modifiers;
        if (hit.Part is Part.Body or Part.Transition && modifiers is ModifierKeys.Control or ModifierKeys.Shift)
        {
            // Not known yet whether this is the start of a drag or a click to add to the selection.
            _dragged = hit.Item;
            _collapseOnRelease = false;
            Begin(Drag.Press, p);
            return;
        }
        _collapseOnRelease = hit.Item.IsSelected;
        if (!hit.Item.IsSelected)
            _session.Select(hit.Item);
        if (hit.Track!.IsLocked)
            return;

        _dragged = hit.Item;
        switch (hit.Part)
        {
            case Part.LeftEdge or Part.RightEdge:
                BeginTrim(hit, p, modifiers.HasFlag(ModifierKeys.Alt));
                break;
            case Part.FadeIn:
                BeginChange(Drag.FadeIn, p);
                break;
            case Part.FadeOut:
                BeginChange(Drag.FadeOut, p);
                break;
            case Part.Volume when modifiers.HasFlag(ModifierKeys.Control) || ((MediaTrackItem)hit.Item).VolumeKeyframes.Count > 0:
                var sound = (MediaTrackItem)hit.Item;
                int source = (int)Math.Round(sound.SourceFrameAt(_view.FrameAt(p.X)));
                if (sound.VolumeKeyframes.Count == 0 && sound.SourceFrameAt(sound.Position) is var begins && Math.Abs(begins - source) > 1)
                    sound.VolumeKeyframes.Set((int)Math.Round(begins), sound.Volume);
                _keyframe = sound.VolumeKeyframes.Set(source, sound.VolumeKeyframes.Evaluate(source, sound.Volume));
                BeginChange(Drag.VolumeKey, p);
                _session.Touch();
                break;
            case Part.VolumeKey:
                _keyframe = hit.Key;
                BeginChange(Drag.VolumeKey, p);
                break;
            case Part.Volume:
                _startVolume = ((MediaTrackItem)hit.Item).Volume;
                BeginChange(Drag.Volume, p);
                break;
            default:
                Begin(Drag.Press, p);
                break;
        }
    }

    private void Begin(Drag drag, Point p)
    {
        _drag = drag;
        _pressed = _lastMouse = p;
        _pressedFrame = _view.FrameAt(p.X);
        (_pressedScrollX, _pressedScrollY) = (_view.ScrollX, _view.ScrollY);
        _needleBefore = _session.Programme.Position;
        _dragDelta = 0;
        CaptureMouse();
        if (drag is not (Drag.Pan or Drag.Volume or Drag.VolumeKey or Drag.FadeIn or Drag.FadeOut))
        {
            _scroller ??= new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Input, (_, _) => ScrollAtEdges(), Dispatcher);
            _scroller.Start();
        }
    }

    private void BeginChange(Drag drag, Point p)
    {
        _before = new List<Before> { Before.Of(_dragged!) };
        Begin(drag, p);
    }

    private void BeginTrim(Hit hit, Point p, bool isRoll)
    {
        var item = hit.Item!;
        bool isStart = hit.Part == Part.LeftEdge;
        var neighbour = isStart ? TimelineEditor.Previous(hit.Track!, item) : TimelineEditor.Next(hit.Track!, item);
        if (isRoll && neighbour is not null && (isStart ? neighbour.EndPosition >= item.Position : neighbour.Position <= item.EndPosition))
        {
            (_rollLeft, _dragged) = isStart ? (neighbour, item) : (item, neighbour);
            _before = new List<Before> { Before.Of(_rollLeft), Before.Of(_dragged) };
            CollectSnapPoints(new HashSet<TrackItemBase> { _rollLeft, _dragged });
            Begin(Drag.Roll, p);
            return;
        }

        // Linked sound that begins or ends at the same place goes along.
        var together = Project.WithLinked(item).Where(i => Project.TrackOf(i) is { IsLocked: false } && (isStart ? i.Position == item.Position : i.EndPosition == item.EndPosition)).ToList();
        _before = together.Prepend(item).Distinct().Select(Before.Of).ToList();
        CollectSnapPoints(together.ToHashSet());
        Begin(isStart ? Drag.TrimStart : Drag.TrimEnd, p);
    }

    private void BeginMove(Point p)
    {
        if (_dragged is null)
            return;
        if (!_dragged.IsSelected)
            _session.Select(_dragged, add: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt) && _dragged is MediaTrackItem)
        {
            _before = Project.WithLinked(_dragged).Select(Before.Of).ToList();
            _drag = Drag.Slip;
            return;
        }
        _moving = Project.SelectedItems.Where(i => Project.TrackOf(i) is { IsLocked: false }).ToHashSet();
        CollectSnapPoints(_moving);
        _drag = Drag.Move;
    }

    // ── Dragging ────────────────────────────────────────────────────────────

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_drag == Drag.None)
        {
            Hover(p);
            return;
        }
        _lastMouse = p;
        Continue(p);
    }

    private void Continue(Point p)
    {
        if (_drag == Drag.Press)
        {
            if ((p - _pressed).Length < 4)
                return;
            if (_dragged is not null) BeginMove(p);
            else _drag = Drag.Marquee;
            if (_drag == Drag.Press)
                return;
        }

        int delta = (int)Math.Round(_view.FrameAt(p.X) - _pressedFrame);
        _hintAt = p;
        switch (_drag)
        {
            case Drag.Pan:
                _view.Scroll(_pressedScrollX - (p.X - _pressed.X), _pressedScrollY - (p.Y - _pressed.Y));
                return;
            case Drag.Marquee:
                SelectInside(p);
                break;
            case Drag.Move:
                PreviewMove(p, delta);
                break;
            case Drag.TrimStart or Drag.TrimEnd or Drag.Roll:
                PreviewTrim(delta);
                break;
            case Drag.Slip:
                foreach (var b in _before) b.Restore();
                _dragDelta = -_session.Editor.Slip(_dragged!, -delta);
                _hint = $"Slip {Signed(_dragDelta)}";
                _session.Touch();
                break;
            case Drag.FadeIn or Drag.FadeOut:
            {
                var item = _dragged!;
                var b = _before[0];
                int frames = Math.Clamp(_drag == Drag.FadeIn ? b.FadeIn + delta : b.FadeOut - delta, 0, item.Length - (_drag == Drag.FadeIn ? item.FadeOutFrame : item.FadeInFrame));
                // The handle sits a little inside the clip even without a fade.
                if (frames < 3) frames = 0;
                if (_drag == Drag.FadeIn) item.FadeInFrame = frames;
                else item.FadeOutFrame = frames;
                _hint = frames == 0 ? "No fade" : $"Fade {FrameRates.ToSeconds(frames, Project.Fps):0.0} s";
                _session.Touch();
                break;
            }
            case Drag.Volume or Drag.VolumeKey:
                DragVolume(p);
                break;
        }
        Redraw();
    }

    private string Signed(int frames) => (frames < 0 ? "−" : "+") + TimeCode.Format(Math.Abs(frames), Project.Fps)[3..];

    private void DragVolume(Point p)
    {
        var item = (MediaTrackItem)_dragged!;
        var (track, top) = Lanes().First(l => l.Track == Project.TrackOf(item));
        var area = VolumeArea(item, RectOf(track, top, item.Position, item.Length));
        double gain = HeightToVolume((area.Bottom - p.Y) / area.Height);
        if (Math.Abs(p.Y - (area.Bottom - VolumeToHeight(1) * area.Height)) < 4)
            gain = 1;
        if (_drag == Drag.Volume)
        {
            double ratio = _startVolume > 0.001 ? gain / _startVolume : 1;
            foreach (var other in Project.SelectedItems.OfType<MediaTrackItem>().Where(i => i != item && i.VolumeKeyframes.Count == 0))
                other.Volume = Math.Clamp(ratio == 1 ? other.Volume : gain, 0, 4);
            item.Volume = gain;
        }
        else if (_keyframe is not null)
        {
            bool isOut = p.Y < area.Top - 40 || p.Y > area.Bottom + 40;
            int source = (int)Math.Round(Math.Clamp(item.SourceFrameAt(_view.FrameAt(p.X)), item.Start, item.SourceEnd));
            if (source != _keyframe.Frame && item.VolumeKeyframes.At(source) is null)
                item.VolumeKeyframes.Move(_keyframe, source);
            _keyframe.Value = gain;
            if (isOut)
            {
                _hint = "Release to remove";
                _session.Touch();
                return;
            }
        }
        _hint = gain < 0.001 ? "Silent" : $"{20 * Math.Log10(gain):+0.0;−0.0;0.0} dB";
        _session.Touch();
    }

    private void PreviewTrim(int delta)
    {
        foreach (var b in _before) b.Restore();
        bool isStart = _drag == Drag.TrimStart, isRipple = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (_drag == Drag.Roll)
        {
            int at = _session.Editor.Roll(_rollLeft!, _dragged!, Snap(_before[1].Position + delta, 0));
            _hint = $"Cut {Signed(at - _before[1].Position)}";
            _session.Touch();
            _session.Programme.Seek(at);
            return;
        }

        var lead = _before[0];
        int edge = isStart ? lead.Position : lead.Position + lead.Length, target = Snap(edge + delta, 0), applied = 0;
        foreach (var b in _before)
        {
            // While dragging only the clip itself changes; the rest follows on release.
            var limits = isStart ? _session.Editor.StartLimits(b.Item) : _session.Editor.EndLimits(b.Item);
            applied = isRipple
                ? Math.Clamp(target, isStart && b.Item is not MediaTrackItem ? 0 : limits.Min, limits.Max) - edge
                : (isStart ? _session.Editor.TrimStart(b.Item, target) : _session.Editor.TrimEnd(b.Item, target)) - edge;
            if (isRipple)
            {
                if (isStart)
                {
                    b.Item.Start += b.Item is MediaTrackItem m ? applied * m.Speed : 0;
                    b.Item.Length -= applied;
                }
                else
                    b.Item.Length += applied;
            }
        }
        _dragDelta = applied;
        if (_snapLine != edge + applied || isRipple && isStart)
            _snapLine = null;
        int length = lead.Length + (isStart ? -applied : applied);
        _hint = $"{Signed(applied)}   {TimeCode.Format(length, Project.Fps)[3..]}{(isRipple ? "   the rest follows" : "")}";
        _session.Touch();
        // Show the frame being chosen, which is the point of trimming.
        _session.Programme.Seek(isStart ? _dragged!.Position : Math.Max(_dragged!.Position, _dragged.EndPosition - 1));
    }

    private void PreviewMove(Point p, int delta)
    {
        var lead = _dragged!;
        var offsets = _moving.Take(60).SelectMany(i => new[] { i.Position - lead.Position, i.EndPosition - lead.Position }).Distinct().ToArray();
        int at = Snap(lead.Position + delta, offsets);
        int lowest = _moving.Min(i => i.Position) - lead.Position;
        if (at + lowest < 0)
            (at, _snapLine) = (-lowest, null);
        delta = at - lead.Position;

        var tracks = Project.Tracks;
        var home = Project.TrackOf(lead)!;
        var hovered = Lanes().FirstOrDefault(l => p.Y >= l.Top && p.Y < l.Top + l.Track.Height + Gap).Track;
        double bottom = Lanes().Select(l => l.Top + l.Track.Height).DefaultIfEmpty(0).Max();
        _newTrackAbove = hovered is null && p.Y < 0 && home.IsVideo;
        _newTrackBelow = hovered is null && p.Y > bottom && home.IsAudio;
        int shift = hovered is { IsLocked: false } && hovered.Accepts(lead) ? tracks.IndexOf(hovered) - tracks.IndexOf(home) : 0;

        _moves.Clear();
        _ghosts.Clear();
        foreach (var item in _moving)
        {
            var own = Project.TrackOf(item)!;
            Track? target = own;
            if (own.Type == home.Type)
            {
                int index = tracks.IndexOf(own) + shift;
                if (index >= 0 && index < tracks.Count && tracks[index].Accepts(item) && !tracks[index].IsLocked)
                    target = tracks[index];
                if (item == lead && (_newTrackAbove || _newTrackBelow))
                    target = null;
            }
            _moves.Add((item, target, item.Position + delta));
            _ghosts.Add(new Ghost(target, item.Position + delta, item.Length, item.DisplayName, Colour(own, item), _newTrackAbove));
        }

        bool isInsert = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), isCopy = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        _insertLine = isInsert ? InsertionPoint(p) : null;
        _dragDelta = delta;
        _hint = isInsert ? "Insert here" : _newTrackAbove || _newTrackBelow ? "On a new track" : Signed(delta);
        if (isCopy && !isInsert)
            _hint = "Copy   " + _hint;
        else if (!isInsert && _moves.Count(m => m.Item is MediaTrackItem) <= 2 && _moves.First(m => m.Item == lead).Track is { } landing)
        {
            var (before, after) = _session.Editor.TransitionsAt(landing, lead, at, _moving);
            if (before + after > 0)
                _hint += $"   {(lead is AudioTrackItem ? "crossfade" : "dissolve")} {FrameRates.ToSeconds(Math.Max(before, after), Project.Fps):0.0} s";
        }
    }

    /// <summary>The cut nearest to the mouse on the main track, for putting clips between others.</summary>
    private int InsertionPoint(Point p)
    {
        int frame = Math.Max(0, (int)Math.Round(_view.FrameAt(p.X)));
        var track = Lanes().FirstOrDefault(l => p.Y >= l.Top && p.Y < l.Top + l.Track.Height + Gap).Track ?? _session.ActiveTrack;
        var cuts = (track?.Items.Where(i => !_moving.Contains(i)) ?? Array.Empty<TrackItemBase>()).SelectMany(i => new[] { i.Position, i.EndPosition }).Append(0);
        int nearest = cuts.MinBy(c => Math.Abs(c - frame));
        return Math.Abs(nearest - frame) * _view.PixelsPerFrame < 60 || track?.ItemAt(frame) is null ? nearest : frame;
    }

    private void SelectInside(Point p)
    {
        var from = new Point(_pressed.X - (_view.ScrollX - _pressedScrollX), _pressed.Y - (_view.ScrollY - _pressedScrollY));
        _marquee = new Rect(from, p);
        var inside = Lanes().SelectMany(l => l.Track.IsLocked ? Array.Empty<TrackItemBase>() : l.Track.Items.Where(i => RectOf(l.Track, l.Top, i.Position, i.Length).IntersectsWith(_marquee.Value))).ToList();
        _session.SelectMany(inside);
    }

    private void ScrollAtEdges()
    {
        double speed = _lastMouse.X > ActualWidth - 26 ? _lastMouse.X - ActualWidth + 26 : _lastMouse.X < 26 ? _lastMouse.X - 26 : 0;
        if (speed == 0 || _drag is Drag.None or Drag.Press)
            return;
        double before = _view.ScrollX;
        _view.Scroll(_view.ScrollX + Math.Clamp(speed, -60, 60) * 0.8, _view.ScrollY);
        if (_view.ScrollX != before)
            Continue(_lastMouse);
    }

    // ── Releasing ───────────────────────────────────────────────────────────

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_drag == Drag.None)
            return;
        var drag = _drag;
        var p = e.GetPosition(this);
        var modifiers = Keyboard.Modifiers;
        _drag = Drag.None;
        _scroller?.Stop();
        ReleaseMouseCapture();
        try
        {
            Finish(drag, p, modifiers);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Better to lose this change than the project.
            Log.Error("Timeline drag", ex);
            _session.Undo.Revert();
            _session.Touch();
            _session.Notify("Can't do that there.", NoticeKind.Error);
        }
        Clear();
        Hover(p);
        Redraw();
    }

    private void Finish(Drag drag, Point p, ModifierKeys modifiers)
    {
        var editor = _session.Editor;
        switch (drag)
        {
            case Drag.Press when _dragged is null:
            {
                // Clicked on nothing: move the needle there and choose the hole, if it is one.
                int frame = Math.Max(0, Snap((int)Math.Round(_view.FrameAt(p.X)), 0));
                _snapLine = null;
                _session.Select(null);
                var track = At(p).Track;
                SelectedGap = GapAt(track, (int)Math.Floor(_view.FrameAt(p.X))) is { } gap ? (track!, gap.From, gap.To) : null;
                _session.Programme.Pause();
                _session.Programme.Seek(frame);
                break;
            }
            case Drag.Press when modifiers is ModifierKeys.Control or ModifierKeys.Shift:
                _session.Toggle(_dragged!);
                break;
            case Drag.Press when _collapseOnRelease:
                _session.Select(_dragged);
                break;

            case Drag.Move:
                FinishMove(modifiers);
                break;

            case Drag.TrimStart or Drag.TrimEnd:
            {
                bool isStart = drag == Drag.TrimStart, isRipple = modifiers.HasFlag(ModifierKeys.Control);
                int edge = isStart ? _before[0].Position : _before[0].Position + _before[0].Length;
                foreach (var b in _before) b.Restore();
                if (_dragDelta == 0)
                {
                    _session.Touch();
                    break;
                }
                // With a ripple the editor takes the linked sound along by itself.
                foreach (var b in isRipple ? _before.Take(1) : _before)
                    if (isStart) editor.TrimStart(b.Item, edge + _dragDelta, isRipple);
                    else editor.TrimEnd(b.Item, edge + _dragDelta, isRipple);
                _session.CommitEdit("Trim");
                _session.Programme.Seek(_needleBefore);
                break;
            }
            case Drag.Roll:
                _session.CommitEdit("Move the cut");
                _session.Programme.Seek(_needleBefore);
                break;
            case Drag.Slip:
                _session.CommitEdit("Slip");
                break;
            case Drag.FadeIn or Drag.FadeOut:
                _session.Commit("Fade");
                break;
            case Drag.Volume:
                _session.Commit("Volume");
                break;
            case Drag.VolumeKey:
            {
                var item = (MediaTrackItem)_dragged!;
                var (track, top) = Lanes().First(l => l.Track == Project.TrackOf(item));
                var area = VolumeArea(item, RectOf(track, top, item.Position, item.Length));
                if (_keyframe is not null && (p.Y < area.Top - 40 || p.Y > area.Bottom + 40))
                    item.VolumeKeyframes.Remove(_keyframe);
                _session.Commit("Volume point");
                break;
            }
        }
    }

    private void FinishMove(ModifierKeys modifiers)
    {
        var editor = _session.Editor;
        bool isInsert = modifiers.HasFlag(ModifierKeys.Control), isCopy = modifiers.HasFlag(ModifierKeys.Alt);
        if (_moves.Count == 0 || (_dragDelta == 0 && !isInsert && _moves.All(m => m.Track == Project.TrackOf(m.Item))))
            return;

        if (_newTrackAbove || _newTrackBelow)
        {
            var home = Project.TrackOf(_dragged!)!;
            var track = Track.Create(home.Type, home.Role, home.Role == TrackRole.Picture ? "Pictures on top" : $"{home.Name} 2");
            Project.Tracks.Insert(_newTrackAbove ? 0 : Project.Tracks.Count, track);
            _moves = _moves.Select(m => m.Track is null ? (m.Item, (Track?)track, m.Position) : m).ToList();
        }
        var moves = _moves.Where(m => m.Track is not null).Select(m => (m.Item, Track: m.Track!, m.Position)).ToList();

        if (isInsert && _insertLine is { } frame)
        {
            // Out of the old place, into the new one, and nothing else changes length.
            var landing = moves.First(m => m.Item == _dragged).Track;
            var lead = _dragged!;
            var (from, to) = (lead.Position, lead.EndPosition);
            var items = isCopy ? moves.Where(m => m.Track == landing).Select(m => m.Item.Duplicate()).ToArray() : moves.Where(m => m.Track == landing).Select(m => m.Item).ToArray();
            if (!isCopy)
            {
                editor.RippleDelete(items);
                if (frame >= to) frame -= to - from;
                else if (frame > from) frame = from;
            }
            foreach (var item in items) item.LinkId = null;
            editor.Insert(landing, frame, items);
            _session.CommitEdit(isCopy ? "Copy" : "Rearrange");
            _session.SelectMany(items);
            return;
        }

        if (isCopy)
        {
            var links = new Dictionary<Guid, Guid>();
            var copies = moves.Select(m =>
            {
                var copy = m.Item.Duplicate();
                copy.Position = m.Position;
                if (copy.LinkId is { } link)
                    copy.LinkId = links.TryGetValue(link, out var other) ? other : links[link] = Guid.NewGuid();
                return (Copy: copy, m.Track);
            }).ToList();
            foreach (var (copy, track) in copies)
                editor.Overwrite(track, copy.Position, copy);
            _session.CommitEdit("Copy");
            _session.SelectMany(copies.Select(c => c.Copy));
            return;
        }

        editor.Move(moves);
        _session.CommitEdit("Move");
    }

    private void Clear()
    {
        _ghosts.Clear();
        _moves.Clear();
        _moving = new();
        _before = new();
        (_marquee, _snapLine, _insertLine, _dropTarget, _dragged, _rollLeft) = (null, null, null, null, null, null);
        _newTrackAbove = _newTrackBelow = false;
        _hint = "";
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        Cancel();
    }

    /// <summary>Leaves everything as it was before the drag. True if there was one.</summary>
    public bool Cancel()
    {
        if (_drag == Drag.None)
            return false;
        bool isChange = _drag is not (Drag.Press or Drag.Marquee or Drag.Pan or Drag.Move);
        _drag = Drag.None;
        _scroller?.Stop();
        if (isChange)
        {
            _session.Undo.Revert();
            _session.Programme.Seek(_needleBefore);
        }
        if (IsMouseCaptured)
            ReleaseMouseCapture();
        Clear();
        _session.Touch();
        Redraw();
        return true;
    }

    private (int From, int To)? GapAt(Track? track, int frame) =>
        track is { IsLocked: false } && TimelineEditor.GapsOf(track).FirstOrDefault(g => frame >= g.From && frame < g.To) is { To: > 0 } gap ? gap : null;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (modifiers.HasFlag(ModifierKeys.Control))
            _view.Zoom(_view.PixelsPerFrame * Math.Pow(1.0018, e.Delta), e.GetPosition(this).X);
        else if (modifiers.HasFlag(ModifierKeys.Alt))
        {
            foreach (var track in Project.Tracks)
                track.Height = Math.Clamp(track.Height * Math.Pow(1.0009, e.Delta), Track.MinHeight, Track.MaxHeight);
            UpdateContent();
            HeightsChanged?.Invoke();
        }
        else if (modifiers.HasFlag(ModifierKeys.Shift))
            _view.Scroll(_view.ScrollX, _view.ScrollY - e.Delta * 0.5);
        else
            _view.Scroll(_view.ScrollX - e.Delta, _view.ScrollY);
        e.Handled = true;
    }

    /// <summary>The user changed the height of the tracks with the wheel.</summary>
    public event Action? HeightsChanged;

    // ── Dropping things from the panels or from a folder ────────────────────

    private object? _payload;
    private List<TrackItemBase> _incoming = new();

    protected override void OnDragOver(DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        var p = e.GetPosition(this);
        _lastMouse = _hintAt = p;
        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
        var drag = TimelineDrag.In(e.Data);
        if (drag is null && files is null)
            return;
        if (!Equals(_payload, (object?)drag ?? files?.FirstOrDefault()))
        {
            _payload = (object?)drag ?? files?.FirstOrDefault();
            CollectSnapPoints(new HashSet<TrackItemBase>());
            _incoming = drag switch
            {
                MediaDrag media => media.Clips.Where(c => c.Status is MediaStatus.Ready or MediaStatus.Offline).Select(c => (TrackItemBase)_session.Editor.Create(c, media.From, media.To, _session.Settings.StillSeconds)).ToList(),
                GraphicDrag graphic => new List<TrackItemBase> { graphic.Create() },
                null => files!.Select(f => (TrackItemBase)(FileFormats.IsAudio(f) ? new AudioTrackItem { Length = FrameRates.ToFrames(5, Project.Fps) } : new TrackItem { Length = FrameRates.ToFrames(5, Project.Fps) })).ToList(),
                _ => new List<TrackItemBase>()
            };
        }

        _ghosts.Clear();
        _insertLine = null;
        _dropTarget = null;
        if (drag is TransitionDrag or LookDrag)
        {
            _dropTarget = drag is LookDrag ? At(p).Item as TrackItem : TransitionTarget(p);
            _hint = _dropTarget is null ? drag is LookDrag ? "Drop on a picture" : "Drop on a cut" : drag.Name;
            e.Effects = _dropTarget is null ? DragDropEffects.None : DragDropEffects.Copy;
            Redraw();
            return;
        }
        if (_incoming.Count == 0)
            return;

        bool isInsert = e.KeyStates.HasFlag(DragDropKeyStates.ControlKey);
        int total = _incoming.Where(i => i is not AudioTrackItem).Select(i => i.Length).DefaultIfEmpty(_incoming.Sum(i => i.Length)).Sum();
        int at = isInsert ? InsertionPoint(p) : Math.Max(0, Snap((int)Math.Round(_view.FrameAt(p.X)), 0, total));
        if (isInsert) _insertLine = at;
        var places = Places(p, at);
        foreach (var (item, track, position) in places)
            _ghosts.Add(new Ghost(track, position, item.Length, drag is not null ? (_incoming.Count == 1 ? drag.Name : item.DisplayName) : files!.Length == 1 ? System.IO.Path.GetFileName(files[0]) : $"{files.Length} files", track is null ? Palette.Picture : Colour(track, item)));
        _hint = isInsert ? "Insert" : drag is GraphicDrag ? drag.Name : "Ctrl: insert";
        e.Effects = DragDropEffects.Copy;
        Redraw();
    }

    /// <summary>Where each of the incoming items would go: pictures one after another, and sound likewise.</summary>
    private List<(TrackItemBase Item, Track? Track, int Position)> Places(Point p, int at)
    {
        var hovered = Lanes().FirstOrDefault(l => p.Y >= l.Top && p.Y < l.Top + l.Track.Height + Gap).Track;
        var next = new Dictionary<TimelineTrackType, int>();
        var result = new List<(TrackItemBase, Track?, int)>();
        foreach (var item in _incoming)
        {
            var type = item is AudioTrackItem ? TimelineTrackType.Audio : TimelineTrackType.Video;
            int position = next.GetValueOrDefault(type, at);
            var role = item switch { GraphicTrackItem => TrackRole.Graphics, AudioTrackItem => TrackRole.Music, _ => TrackRole.Picture };
            // A lower third dropped on the pictures still belongs with the graphics, and the other way round.
            Track? track = hovered is { IsLocked: false } && hovered.Accepts(item) && (item is AudioTrackItem || (hovered.Role == TrackRole.Graphics) == (item is GraphicTrackItem)) ? hovered
                : Project.Tracks.LastOrDefault(t => !t.IsLocked && t.Accepts(item) && t.Role == role);
            result.Add((item, track, position));
            next[type] = position + item.Length;
        }
        return result;
    }

    private TrackItemBase? TransitionTarget(Point p)
    {
        var hit = At(p);
        if (hit.Track is not { IsLocked: false } track || hit.Item is not { } item)
            return null;
        var rect = RectOf(track, hit.Top, item.Position, item.Length);
        // The nearer end of the clip under the mouse is the one that counts.
        return p.X > rect.X + rect.Width / 2 && TimelineEditor.Next(track, item) is { } next && next.Position <= item.EndPosition ? next : item;
    }

    protected override void OnDragLeave(DragEventArgs e)
    {
        _payload = null;
        Clear();
        Redraw();
    }

    protected override async void OnDrop(DragEventArgs e)
    {
        e.Handled = true;
        var p = e.GetPosition(this);
        var drag = TimelineDrag.In(e.Data);
        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
        bool isInsert = _insertLine is not null;
        var target = _dropTarget;
        int at = _ghosts.Count > 0 ? _ghosts.Min(g => g.Position) : Math.Max(0, (int)_view.FrameAt(p.X));
        var hovered = At(p);
        try
        {
            if (drag is LookDrag look && target is TrackItem picture)
            {
                look.Apply(picture);
                _session.Select(picture);
                _session.Commit(look.Name);
            }
            else if (drag is TransitionDrag transition && target is not null)
            {
                int frames = Math.Max(2, FrameRates.ToFrames(_session.Settings.TransitionSeconds, Project.Fps));
                // At the end of the last clip there is nothing to change to: it fades out.
                bool isEnd = hovered.Item == target && hovered.Track is { } track && RectOf(track, hovered.Top, target.Position, target.Length) is var r && p.X > r.X + r.Width / 2;
                if (isEnd) target.FadeOutFrame = Math.Min(frames, target.Length);
                else _session.Editor.AddTransition(target, transition.Kind, frames);
                _session.Select(target);
                _session.CommitEdit("Transition");
            }
            else if (files is not null)
            {
                var clips = _session.Library.Add(files);
                if (clips.Count == 0)
                {
                    _session.Notify("No readable media in those files.", NoticeKind.Warning);
                    return;
                }
                var spot = p;
                foreach (var clip in clips)
                    await _session.Library.WhenReadyAsync(clip);
                _incoming = clips.Where(c => c.Status == MediaStatus.Ready).Select(c => (TrackItemBase)_session.Editor.Create(c, stillSeconds: _session.Settings.StillSeconds)).ToList();
                Place(spot, at, isInsert, "Add clips");
            }
            else if (_incoming.Count > 0)
                Place(p, at, isInsert, drag is GraphicDrag ? "Add graphic" : "Add clips");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Drop on the timeline", ex);
            _session.Undo.Revert();
            _session.Touch();
            _session.Notify("Those clips don't fit there.", NoticeKind.Error);
        }
        finally
        {
            _payload = null;
            _incoming = new();
            Clear();
            Focus();
            Redraw();
        }
    }

    private void Place(Point p, int at, bool isInsert, string name)
    {
        var places = Places(p, at);
        if (places.Count == 0)
            return;
        if (places.Select(x => x.Item).OfType<TrackItem>().FirstOrDefault() is { } shot && Project.ClipOf(shot) is { } clip) ClipPlacing?.Invoke(clip);
        if (isInsert && places.All(x => x.Track == places[0].Track) && places[0].Track is { } only)
        {
            foreach (var (item, _, position) in places) item.Position = position;
            _session.Editor.Insert(only, at, places.Select(x => x.Item).ToArray());
        }
        else
            foreach (var (item, track, position) in places)
            {
                var goal = track ?? _session.Editor.TrackFor(item);
                // Graphics never erase each other: a second one goes on a track above.
                if (item is GraphicTrackItem && !goal.IsFree(position, position + item.Length))
                    goal = _session.Editor.FreeTrack(TimelineTrackType.Video, TrackRole.Graphics, position, position + item.Length);
                _session.Editor.Overwrite(goal, position, item);
            }
        _session.CommitEdit(name);
        _session.Select(places[0].Item);
        if (places.Count > 1)
            _session.SelectMany(places.Select(x => x.Item));
    }
}
