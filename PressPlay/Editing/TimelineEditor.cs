using PressPlay.Models;

namespace PressPlay.Editing;

/// <summary>
/// Every way of changing the cut. Each operation leaves a valid timeline: nothing starts before zero, clips
/// don't use more material than they have, locked tracks stay as they were, and on any track at most two
/// clips overlap, which is what a transition is. Undo is the caller's business.
/// </summary>
public sealed class TimelineEditor(Project project)
{
    public Project Project => project;

    /// <summary>What the last operation did beyond what was asked, to tell the user.</summary>
    public string? Remark { get; private set; }

    private IEnumerable<Track> Unlocked => project.Tracks.Where(t => !t.IsLocked);

    private static bool IsSpeech(Track track) => track.Role is TrackRole.Voice or TrackRole.Sync;

    /// <summary>Sound that carries on under the story and must never be cut in the middle.</summary>
    private static bool IsBed(Track track) => track.Role is TrackRole.Music or TrackRole.Ambience;

    private bool IsLocked(TrackItemBase item) => project.TrackOf(item) is not { IsLocked: false };

    // ── Creating items ──────────────────────────────────────────────────────

    /// <summary>An item for a file, using its in and out marks unless others are given (in seconds).</summary>
    public MediaTrackItem Create(ProjectClip clip, double? from = null, double? to = null, double stillSeconds = 4)
    {
        MediaTrackItem item = clip.ItemType == TrackItemType.Audio
            ? new AudioTrackItem { ClipId = clip.Id, FileName = clip.FileName }
            : new TrackItem { ClipId = clip.Id, FileName = clip.FileName, IsImage = clip.Info.IsImage };

        if (clip.Info.IsImage)
        {
            item.Length = Math.Max(1, FrameRates.ToFrames(stillSeconds, project.Fps));
            return item;
        }

        int total = clip.LengthInFrames(project.Fps);
        int start = Math.Clamp(FrameRates.ToFrames(from ?? clip.MarkIn ?? 0, project.Fps), 0, Math.Max(0, total - 1));
        int end = Math.Clamp(FrameRates.ToFrames(to ?? clip.MarkOut ?? clip.Info.Duration, project.Fps), start + 1, Math.Max(start + 1, total));
        item.Start = start;
        item.Length = end - start;
        return item;
    }

    /// <summary>The track where something new belongs if nobody says otherwise.</summary>
    public Track TrackFor(TrackItemBase item, TrackRole? role = null)
    {
        var wanted = role ?? item switch
        {
            TrackItem => TrackRole.Picture,
            GraphicTrackItem => TrackRole.Graphics,
            CaptionTrackItem => TrackRole.Captions,
            _ => TrackRole.Music
        };
        var type = item switch { AudioTrackItem => TimelineTrackType.Audio, CaptionTrackItem => TimelineTrackType.Caption, _ => TimelineTrackType.Video };
        // The lowest picture track is the main one.
        return Unlocked.LastOrDefault(t => t.Type == type && t.Role == wanted) ?? project.AddTrack(type, wanted);
    }

    /// <summary>A track of that role with room for the whole range; a new one if they are all busy.</summary>
    public Track FreeTrack(TimelineTrackType type, TrackRole role, int start, int end) =>
        Unlocked.LastOrDefault(t => t.Type == type && t.Role == role && t.IsFree(start, end)) ?? project.AddTrack(type, role);

    // ── Placing ─────────────────────────────────────────────────────────────

    /// <summary>Puts items on a track, starting at a frame, over whatever was there.</summary>
    public void Overwrite(Track track, int frame, params TrackItemBase[] items)
    {
        Remark = null;
        if (track.IsLocked || items.Length == 0)
            return;
        frame = Math.Max(0, frame);
        int offset = frame - items.Min(i => i.Position);
        foreach (var item in items)
        {
            item.Position += offset;
            Carve(track, item.Position, item.EndPosition);
            track.Items.Add(item);
        }
    }

    /// <summary>Opens room on every track and puts the items there.</summary>
    public void Insert(Track track, int frame, params TrackItemBase[] items)
    {
        Remark = null;
        if (track.IsLocked || items.Length == 0)
            return;
        frame = Math.Max(0, frame);
        int first = items.Min(i => i.Position), length = items.Max(i => i.EndPosition) - first;
        if (track.ItemAt(frame) is { } straddling && straddling.Position < frame)
            SplitItem(track, straddling, frame);
        Open(frame, length);
        foreach (var item in items)
        {
            item.Position += frame - first;
            track.Items.Add(item);
        }
    }

    /// <summary>Puts items after the last one of the track.</summary>
    public int Append(Track track, params TrackItemBase[] items)
    {
        int frame = track.EndPosition;
        Overwrite(track, frame, items);
        return frame;
    }

    /// <summary>Clears a stretch of a track, cutting the items at its edges.</summary>
    public void Carve(Track track, int start, int end, Predicate<TrackItemBase>? spare = null)
    {
        foreach (var item in track.Items.ToList())
        {
            if (!item.Overlaps(start, end) || spare?.Invoke(item) == true)
                continue;
            bool keepsLeft = item.Position < start, keepsRight = item.EndPosition > end;
            if (keepsLeft && keepsRight)
            {
                var right = SplitItem(track, item, start);
                SetStart(right, end);
            }
            else if (keepsLeft)
                SetEnd(item, start);
            else if (keepsRight)
                SetStart(item, end);
            else
                track.Items.Remove(item);
        }
    }

    // ── Making and closing room ─────────────────────────────────────────────

    /// <summary>Moves everything from a frame on to the right, on every track. What was already going on continues.</summary>
    private void Open(int frame, int length)
    {
        foreach (var track in Unlocked)
            foreach (var item in track.Items)
                if (item.Position >= frame)
                    item.Position += length;
        MapMarks(f => f >= frame ? f + length : f);
    }

    /// <summary>
    /// Takes a stretch of time out of the story. Later clips move left on every track; whatever lies over the
    /// stretch is cut to fit, except for sound that plays right through it, which ends earlier instead of
    /// jumping. If somebody is talking over it, only the pictures of that speech move, so nothing that comes
    /// afterwards loses its place.
    /// </summary>
    private void Close(int from, int to, Track origin)
    {
        int length = to - from;
        if (length <= 0)
            return;

        if (origin.Role == TrackRole.Picture)
        {
            var talking = project.Tracks.Where(t => t != origin && IsSpeech(t) && !t.IsMuted).SelectMany(t => t.Items).Where(i => i.IsEnabled && i.Overlaps(from, to)).ToList();
            int covered = talking.Sum(i => Math.Min(i.EndPosition, to) - Math.Max(i.Position, from));
            if (covered >= length * 0.4)
            {
                int limit = talking.Max(i => i.EndPosition);
                int moved = 0;
                foreach (var track in Unlocked.Where(t => t.IsVideo))
                    foreach (var item in track.Items.Where(i => i.Position >= to && i.Position < limit).ToList())
                    {
                        item.Position -= length;
                        moved++;
                    }
                Remark = moved > 0 ? "Closed up to the end of the speech." : "Gap kept: the speech runs under it.";
                return;
            }
        }

        bool isBlocked = false;
        foreach (var track in Unlocked)
        {
            if (track != origin)
                Remove(track, from, to);

            // Items on this track that stay where they are may be in the way.
            var moving = track.Items.Where(i => i.Position >= to || (track.IsAudio && i.Position >= from && i.EndPosition > to)).OrderBy(i => i.Position).ToList();
            if (moving.Count == 0)
                continue;
            int wall = track.Items.Where(i => !moving.Contains(i)).Select(i => i.EndPosition).DefaultIfEmpty(0).Max();
            int room = moving[0].Position - wall, shift = room < 0 ? length : Math.Min(length, room);
            shift = Math.Min(shift, moving[0].Position);
            isBlocked |= shift < length;
            foreach (var item in moving)
                item.Position -= shift;
        }
        MapMarks(f => f >= to ? f - length : Math.Min(f, from));
        if (isBlocked)
            Remark = "Some clips were blocked by another one.";
    }

    /// <summary>What closing a stretch does to a track other than the one that was cut.</summary>
    private void Remove(Track track, int from, int to)
    {
        int length = to - from;
        foreach (var item in track.Items.ToList())
        {
            if (!item.Overlaps(from, to))
                continue;
            bool before = item.Position < from, after = item.EndPosition > to;
            if (before && after)
                item.Length -= length;
            else if (!before && !after)
            {
                if (!IsSpeech(track))
                    track.Items.Remove(item);
            }
            else if (!track.IsAudio)
            {
                if (before) SetEnd(item, from);
                else SetStart(item, to);
            }
        }
    }

    private void MapMarks(Func<int, int> map)
    {
        foreach (var marker in project.Markers)
            marker.Frame = map(marker.Frame);
        foreach (var segment in project.Rundown)
        {
            if (segment.StartFrame is { } start) segment.StartFrame = map(start);
            if (segment.EndFrame is { } end) segment.EndFrame = map(end);
        }
        if (project.MarkIn is { } markIn) project.MarkIn = map(markIn);
        if (project.MarkOut is { } markOut) project.MarkOut = map(markOut);
    }

    // ── Removing ────────────────────────────────────────────────────────────

    public void Delete(IEnumerable<TrackItemBase> items)
    {
        Remark = null;
        foreach (var item in items.ToList())
            if (project.TrackOf(item) is { IsLocked: false } track)
                track.Items.Remove(item);
        TidyLinks();
    }

    /// <summary>Removes items and closes the hole they leave.</summary>
    public void RippleDelete(IEnumerable<TrackItemBase> items)
    {
        Remark = null;
        var removed = new List<(Track Track, int From, int To)>();
        foreach (var item in items.ToList())
        {
            if (project.TrackOf(item) is not { IsLocked: false } track)
                continue;
            track.Items.Remove(item);
            // Graphics and music are laid over the story: taking them away doesn't make it shorter.
            if (track.Role is TrackRole.Picture or TrackRole.Voice or TrackRole.Sync)
                removed.Add((track, item.Position, item.EndPosition));
        }
        TidyLinks();

        // Later holes first, so the earlier positions stay valid. Linked sound opens the same hole twice.
        var origin = removed.OrderBy(r => r.Track.Role == TrackRole.Picture ? 0 : 1).Select(r => r.Track).FirstOrDefault();
        if (origin is null)
            return;
        foreach (var (from, to) in Merge(removed.Select(r => (r.From, r.To))).AsEnumerable().Reverse())
        {
            // A transition with a clip that stays leaves a smaller hole.
            int start = from, end = to;
            foreach (var other in origin.Items)
            {
                if (other.Position < start && other.EndPosition > start) start = Math.Min(end, other.EndPosition);
                if (other.Position < end && other.EndPosition > end) end = Math.Max(start, other.Position);
            }
            if (!origin.IsFree(start, end))
                continue;
            Close(start, end, origin);
        }
    }

    private static List<(int From, int To)> Merge(IEnumerable<(int From, int To)> ranges)
    {
        var result = new List<(int From, int To)>();
        foreach (var range in ranges.OrderBy(r => r.From))
        {
            if (result.Count > 0 && range.From <= result[^1].To)
                result[^1] = (result[^1].From, Math.Max(result[^1].To, range.To));
            else
                result.Add(range);
        }
        return result;
    }

    /// <summary>Clears a stretch of every track and leaves the hole.</summary>
    public void Lift(int from, int to)
    {
        Remark = null;
        foreach (var track in Unlocked)
            Carve(track, from, to);
        TidyLinks();
    }

    /// <summary>Takes a stretch out of every track and closes the hole. Music plays on and ends earlier.</summary>
    public void Extract(int from, int to)
    {
        Remark = null;
        int length = to - from;
        if (length <= 0)
            return;
        foreach (var track in Unlocked)
        {
            foreach (var item in track.Items.Where(i => IsBed(track) && i.Position < from && i.EndPosition > to).ToList())
                item.Length -= length;
            Carve(track, from, to, i => IsBed(track) && i.Position < from);
            foreach (var item in track.Items.Where(i => i.Position >= to))
                item.Position -= length;
        }
        MapMarks(f => f >= to ? f - length : Math.Min(f, from));
        TidyLinks();
    }

    /// <summary>Closes the holes between the pictures. Returns how many there were.</summary>
    public int CloseGaps(Track track)
    {
        Remark = null;
        if (track.IsLocked)
            return 0;
        var gaps = GapsOf(track);
        string? remark = null;
        foreach (var (from, to) in gaps.AsEnumerable().Reverse())
        {
            Close(from, to, track);
            remark ??= Remark;
        }
        Remark = remark;
        return gaps.Count;
    }

    public static List<(int From, int To)> GapsOf(Track track)
    {
        var gaps = new List<(int, int)>();
        int end = 0;
        foreach (var item in track.InOrder())
        {
            if (item.Position > end)
                gaps.Add((end, item.Position));
            end = Math.Max(end, item.EndPosition);
        }
        return gaps;
    }

    /// <summary>Closes the hole at a frame of a track.</summary>
    public bool CloseGapAt(Track track, int frame)
    {
        Remark = null;
        if (track.IsLocked || GapsOf(track).FirstOrDefault(g => frame >= g.From && frame < g.To) is not { To: > 0 } gap)
            return false;
        Close(gap.From, gap.To, track);
        return true;
    }

    /// <summary>A linked item whose partner is gone is an ordinary one again.</summary>
    private void TidyLinks()
    {
        foreach (var group in project.AllItems.Where(i => i.LinkId is not null).GroupBy(i => i.LinkId).Where(g => g.Count() == 1))
            group.First().LinkId = null;
    }

    // ── Splitting ───────────────────────────────────────────────────────────

    /// <summary>Cuts the items at a frame, together with whatever is linked to them. Returns the right-hand halves.</summary>
    public List<TrackItemBase> Split(int frame, IEnumerable<TrackItemBase> items)
    {
        Remark = null;
        var result = new List<TrackItemBase>();
        var links = new Dictionary<Guid, Guid>();
        foreach (var item in items.SelectMany(project.WithLinked).Distinct().ToList())
        {
            if (project.TrackOf(item) is not { IsLocked: false } track || frame <= item.Position || frame >= item.EndPosition)
                continue;
            var right = SplitItem(track, item, frame);
            if (item.LinkId is { } link)
            {
                if (!links.TryGetValue(link, out var other))
                    links[link] = other = Guid.NewGuid();
                right.LinkId = other;
            }
            result.Add(right);
        }
        TidyLinks();
        return result;
    }

    private static TrackItemBase SplitItem(Track track, TrackItemBase item, int frame)
    {
        var right = item.Duplicate();
        right.IsSelected = false;
        int offset = frame - item.Position;
        right.Position = frame;
        right.Length = item.EndPosition - frame;
        right.Start += offset * (item is MediaTrackItem media ? media.Speed : 1);
        right.FadeInFrame = 0;
        right.FadeOutFrame = Math.Min(right.FadeOutFrame, right.Length);
        item.Length = offset;
        item.FadeOutFrame = 0;
        item.FadeInFrame = Math.Min(item.FadeInFrame, item.Length);
        track.Items.Add(right);
        return right;
    }

    // ── Trimming ────────────────────────────────────────────────────────────

    /// <summary>First and last position the start of an item can be moved to, given its material.</summary>
    public (int Min, int Max) StartLimits(TrackItemBase item)
    {
        int max = item.EndPosition - 1;
        if (item is not MediaTrackItem { Speed: > 0 } media || item is TrackItem { IsImage: true })
            return (0, max);
        return (Math.Max(0, item.Position - (int)Math.Floor(media.Start / media.Speed + 0.0001)), max);
    }

    /// <summary>First and last position the end of an item can be moved to, given its material.</summary>
    public (int Min, int Max) EndLimits(TrackItemBase item)
    {
        int min = item.Position + 1;
        if (item is not MediaTrackItem { Speed: > 0 } media || item is TrackItem { IsImage: true } || project.ClipOf(item) is not { Info.Duration: > 0 } clip)
            return (min, int.MaxValue);
        int total = clip.LengthInFrames(project.Fps);
        return (min, Math.Max(min, item.Position + (int)Math.Floor((total - media.Start) / media.Speed + 0.0001)));
    }

    /// <summary>Moves the start without checking anything.</summary>
    private static void SetStart(TrackItemBase item, int position)
    {
        int delta = position - item.Position;
        if (item is MediaTrackItem media)
            media.Start += delta * media.Speed;
        item.Position = position;
        item.Length = Math.Max(1, item.Length - delta);
        ClampFades(item);
    }

    private static void SetEnd(TrackItemBase item, int end)
    {
        item.Length = Math.Max(1, end - item.Position);
        ClampFades(item);
    }

    private static void ClampFades(TrackItemBase item)
    {
        item.FadeInFrame = Math.Clamp(item.FadeInFrame, 0, item.Length);
        item.FadeOutFrame = Math.Clamp(item.FadeOutFrame, 0, item.Length - item.FadeInFrame);
    }

    /// <summary>
    /// Moves the start of an item, as far as its material and its neighbour allow. An existing transition gets
    /// longer or shorter. Returns the position it ended up at.
    /// </summary>
    public int TrimStart(TrackItemBase item, int position, bool ripple = false)
    {
        Remark = null;
        if (project.TrackOf(item) is not { IsLocked: false } track)
            return item.Position;
        var (min, max) = StartLimits(item);
        int old = item.Position;

        if (ripple)
        {
            // The start stays where it is on the timeline; what changes is the picture it starts with.
            var group = Together(item, atStart: true);
            min = group.Max(i => i is MediaTrackItem ? StartLimits(i).Min : Math.Max(0, StartLimits(i).Min));
            max = group.Min(i => StartLimits(i).Max);
            position = Math.Clamp(position, Math.Min(min, max), max);
            int delta = position - old;
            if (delta > 0)
            {
                foreach (var one in group)
                    SetStart(one, position);
                Close(old, position, track);
                foreach (var one in group)
                    if (one.Position == position && project.TrackOf(one)!.IsFree(old, position))
                        one.Position = old;
            }
            else if (delta < 0)
            {
                Open(item.EndPosition, -delta);
                foreach (var one in group)
                {
                    if (one is MediaTrackItem m)
                        m.Start += delta * m.Speed;
                    one.Length -= delta;
                }
            }
            return position;
        }

        if (Previous(track, item) is { } previous)
            min = Math.Max(min, previous.EndPosition > old ? TransitionFloor(track, previous, item) : previous.EndPosition);
        SetStart(item, Math.Clamp(position, Math.Min(min, old), max));
        return item.Position;
    }

    /// <summary>An item and its linked sound or picture, if they begin (or end) at the same place.</summary>
    private List<TrackItemBase> Together(TrackItemBase item, bool atStart) =>
        project.WithLinked(item).Where(i => !IsLocked(i) && (atStart ? i.Position == item.Position : i.EndPosition == item.EndPosition)).Prepend(item).Distinct().ToList();

    /// <summary>The same for the end.</summary>
    public int TrimEnd(TrackItemBase item, int end, bool ripple = false)
    {
        Remark = null;
        if (project.TrackOf(item) is not { IsLocked: false } track)
            return item.EndPosition;
        var (min, max) = EndLimits(item);
        int old = item.EndPosition;

        if (ripple)
        {
            var group = Together(item, atStart: false);
            (min, max) = (group.Max(i => EndLimits(i).Min), group.Min(i => EndLimits(i).Max));
            end = Math.Clamp(end, Math.Min(min, max), max);
            if (end < old)
            {
                foreach (var one in group)
                    SetEnd(one, end);
                Close(end, old, track);
            }
            else if (end > old)
            {
                // The items themselves mustn't stop the others from moving.
                Open(old, end - old);
                foreach (var one in group)
                    one.Length = end - one.Position;
            }
            return end;
        }

        if (Next(track, item) is { } next)
            max = Math.Min(max, next.Position < old ? TransitionCeiling(track, item, next) : next.Position);
        SetEnd(item, Math.Clamp(end, min, Math.Max(max, old)));
        return item.EndPosition;
    }

    /// <summary>Moves the cut between two clips; the total length doesn't change.</summary>
    public int Roll(TrackItemBase left, TrackItemBase right, int position)
    {
        Remark = null;
        if (project.TrackOf(left) is not { IsLocked: false } track || !track.Items.Contains(right))
            return right.Position;
        int overlap = left.EndPosition - right.Position;
        var (startMin, startMax) = StartLimits(right);
        var (endMin, endMax) = EndLimits(left);
        // Neither side can grow into the transition at its other end.
        int min = Math.Max(Math.Max(startMin, endMin - overlap), Previous(track, left)?.EndPosition ?? 0);
        int max = Math.Min(Math.Min(startMax, endMax == int.MaxValue ? int.MaxValue : endMax - overlap), Next(track, right) is { } next ? next.Position - overlap : int.MaxValue);
        if (min > max)
            return right.Position;
        position = Math.Clamp(position, min, max);
        SetStart(right, position);
        SetEnd(left, position + overlap);
        return position;
    }

    /// <summary>Changes which part of the material a clip shows without moving it. Returns the frames applied.</summary>
    public int Slip(TrackItemBase item, int frames)
    {
        Remark = null;
        if (item is not MediaTrackItem { Speed: > 0 } media || item is TrackItem { IsImage: true } || IsLocked(item))
            return 0;
        double total = project.ClipOf(item) is { Info.Duration: > 0 } clip ? clip.LengthInFrames(project.Fps) : double.MaxValue;
        double start = Math.Clamp(media.Start + frames * media.Speed, 0, Math.Max(0, total - media.Length * media.Speed));
        int applied = (int)Math.Round((start - media.Start) / media.Speed);
        media.Start = start;
        foreach (var linked in project.WithLinked(item).OfType<MediaTrackItem>().Where(l => l != media && l.ClipId == media.ClipId))
            linked.Start = Math.Max(0, linked.Start + applied * media.Speed);
        return applied;
    }

    public static TrackItemBase? Previous(Track track, TrackItemBase item) =>
        track.Items.Where(i => i != item && (i.Position < item.Position || (i.Position == item.Position && i.EndPosition < item.EndPosition))).MaxBy(i => i.Position);

    public static TrackItemBase? Next(Track track, TrackItemBase item) =>
        track.Items.Where(i => i != item && (i.Position > item.Position || (i.Position == item.Position && i.EndPosition > item.EndPosition))).MinBy(i => i.Position);

    /// <summary>A transition can't reach into the one before it.</summary>
    private static int TransitionFloor(Track track, TrackItemBase previous, TrackItemBase item) =>
        Math.Max(previous.Position + 1, Previous(track, previous) is { } earlier ? earlier.EndPosition : 0);

    private static int TransitionCeiling(Track track, TrackItemBase item, TrackItemBase next) =>
        Math.Min(next.EndPosition - 1, Next(track, next)?.Position ?? int.MaxValue);

    // ── Moving ──────────────────────────────────────────────────────────────

    /// <summary>Longest overlap, in seconds, that is understood as a transition when a clip is dropped.</summary>
    public const double LongestDroppedTransition = 2;

    /// <summary>Frames of transition that dropping an item there would make with its neighbours, or zero.</summary>
    public (int Before, int After) TransitionsAt(Track track, TrackItemBase item, int position, ICollection<TrackItemBase> moving)
    {
        var (before, _, after, _) = NeighboursAt(track, item, position, moving);
        return (before, after);
    }

    private (int Before, TrackItemBase? Left, int After, TrackItemBase? Right) NeighboursAt(Track track, TrackItemBase item, int position, ICollection<TrackItemBase> moving)
    {
        if (item is not MediaTrackItem)
            return default;
        int end = position + item.Length, longest = FrameRates.ToFrames(LongestDroppedTransition, project.Fps);
        int before = 0, after = 0;
        var others = track.Items.Where(i => i is MediaTrackItem && !moving.Contains(i)).ToList();
        int MostWith(TrackItemBase other) => Math.Min(longest, Math.Min(other.Length, item.Length) / 2);

        var left = others.Where(i => i.Position < position && i.EndPosition > position && i.EndPosition < end).MaxBy(i => i.EndPosition);
        if (left is not null)
        {
            int overlap = left.EndPosition - position;
            // The start of the neighbour may already be part of another transition.
            int free = left.EndPosition - others.Where(i => i != left && i.Position < left.Position).Select(i => i.EndPosition).Append(left.Position).Max();
            if (overlap <= MostWith(left) && overlap <= free)
                before = overlap;
        }
        var right = others.Where(i => i.EndPosition > end && i.Position < end && i.Position > position).MinBy(i => i.Position);
        if (right is not null)
        {
            int overlap = end - right.Position;
            int free = others.Where(i => i != right && i.Position > right.Position).Select(i => i.Position).Append(right.EndPosition).Min() - right.Position;
            if (overlap <= MostWith(right) && overlap <= free)
                after = overlap;
        }
        if (before + after > item.Length)
            return default;
        return (before, before > 0 ? left : null, after, after > 0 ? right : null);
    }

    /// <summary>
    /// Puts items somewhere else. Where one covers a little of its neighbour they dissolve into each other;
    /// where it covers more, it replaces what was there.
    /// </summary>
    public void Move(IReadOnlyList<(TrackItemBase Item, Track Track, int Position)> moves, bool alwaysOverwrite = false)
    {
        Remark = null;
        var valid = moves.Where(m => !IsLocked(m.Item) && !m.Track.IsLocked && m.Track.Accepts(m.Item)).ToList();
        if (valid.Count == 0)
            return;
        int correction = Math.Max(0, -valid.Min(m => m.Position));
        var moving = valid.Select(m => m.Item).ToHashSet();

        foreach (var (item, target, _) in valid)
            if (project.TrackOf(item) is { } current && current != target)
            {
                current.Items.Remove(item);
                target.Items.Add(item);
            }

        foreach (var (item, target, position) in valid)
        {
            int at = position + correction;
            var (before, left, after, right) = alwaysOverwrite ? default : NeighboursAt(target, item, at, moving);
            // Only the clips it dissolves with may share its frames.
            Carve(target, at, at + item.Length, i => moving.Contains(i) || i == left || i == right);
            Carve(target, at + before, at + item.Length - after, moving.Contains);
            item.Position = at;
        }
        TidyLinks();
    }

    // ── Transitions ─────────────────────────────────────────────────────────

    /// <summary>
    /// Makes the change from the previous clip to this one gradual. It uses spare material on both sides of the
    /// cut if there is any; otherwise the clips move closer. Without a previous clip it becomes a fade in.
    /// </summary>
    public bool AddTransition(TrackItemBase item, TransitionKind kind, int frames)
    {
        Remark = null;
        if (project.TrackOf(item) is not { IsLocked: false } track)
            return false;
        frames = Math.Max(1, frames);
        if (item is TrackItem incoming)
            incoming.Transition = kind;

        if (item is not MediaTrackItem || Previous(track, item) is not MediaTrackItem previous || previous.EndPosition < item.Position)
        {
            item.FadeInFrame = Math.Min(frames, item.Length);
            if (item is TrackItem picture)
                picture.FadeColor = kind == TransitionKind.WhiteFlash ? FadeColor.White : FadeColor.Black;
            return true;
        }

        frames = Math.Min(frames, Math.Min(previous.Length, item.Length) / 2);
        if (frames < 1)
            return false;
        previous.FadeOutFrame = 0;
        item.FadeInFrame = 0;

        // Start from a plain cut in the middle of whatever overlap there was.
        int cut = item.Position + (previous.EndPosition - item.Position) / 2;
        SetEnd(previous, cut);
        SetStart(item, cut);

        // Other transitions of the same two clips are out of bounds.
        int roomBefore = Math.Max(0, cut - Math.Max(previous.Position + 1, Previous(track, previous)?.EndPosition ?? 0));
        int roomAfter = Math.Max(0, Math.Min(item.EndPosition - 1, Next(track, item)?.Position ?? int.MaxValue) - cut);
        int lastEnd = EndLimits(previous).Max;
        int spareAfter = Math.Clamp(lastEnd == int.MaxValue ? frames : lastEnd - cut, 0, Math.Min(frames, roomAfter));
        int spareBefore = Math.Clamp(cut - StartLimits(item).Min, 0, Math.Min(frames, roomBefore));
        int right = Math.Min(spareAfter, frames - frames / 2), left = Math.Min(spareBefore, frames - right);
        right = Math.Min(spareAfter, frames - left);
        SetEnd(previous, cut + right);
        SetStart(item, cut - left);

        int missing = Math.Min(frames - left - right, roomBefore - left);
        if (missing > 0)
        {
            // Not enough material: bring the second clip, and everything after it, closer.
            foreach (var other in Unlocked)
                foreach (var later in other.Items.Where(i => i != previous && i.Position >= item.Position && (other == track || i.Position >= cut)).ToList())
                    if (other == track || other.Items.All(i => i == later || i.Position >= later.Position || i.EndPosition <= later.Position - missing))
                        later.Position -= missing;
            MapMarks(f => f > cut ? Math.Max(cut, f - missing) : f);
            Remark = "No spare frames: the clips moved closer together.";
        }
        return true;
    }

    /// <summary>Back to a plain cut, in the middle of the transition.</summary>
    public void RemoveTransition(TrackItemBase item)
    {
        Remark = null;
        if (project.TrackOf(item) is not { IsLocked: false } track)
            return;
        if (Previous(track, item) is { } previous && previous.EndPosition > item.Position)
        {
            int cut = item.Position + (previous.EndPosition - item.Position) / 2;
            SetEnd(previous, cut);
            SetStart(item, cut);
        }
        else
            item.FadeInFrame = 0;
    }

    /// <summary>Length of the transition into an item; zero if it is a cut.</summary>
    public static int TransitionLength(Track track, TrackItemBase item) =>
        item is MediaTrackItem && Previous(track, item) is MediaTrackItem previous ? Math.Max(0, previous.EndPosition - item.Position) : 0;

    // ── Speed ───────────────────────────────────────────────────────────────

    /// <summary>Changes the speed keeping the same material, so the clip gets longer or shorter.</summary>
    public void SetSpeed(MediaTrackItem item, double speed, bool ripple)
    {
        Remark = null;
        if (IsLocked(item) || item is TrackItem { IsImage: true } || item.Speed <= 0)
            return;
        speed = Math.Clamp(speed, 0.05, 20);
        double material = item.Length * item.Speed;
        int length = Math.Max(1, (int)Math.Round(material / speed)), end = item.EndPosition;
        var track = project.TrackOf(item)!;

        if (length < item.Length)
        {
            item.Speed = speed;
            SetEnd(item, item.Position + length);
            if (ripple)
                Close(item.EndPosition, end, track);
            return;
        }

        if (ripple)
            Open(end, length - item.Length);
        else if (Next(track, item) is { } next && next.Position >= end)
            length = Math.Min(length, next.Position - item.Position);
        item.Speed = speed;
        SetEnd(item, item.Position + length);
    }

    /// <summary>Holds the picture at a frame for a while and then goes on.</summary>
    public TrackItem? FreezeFrame(TrackItem item, int frame, double seconds)
    {
        Remark = null;
        if (project.TrackOf(item) is not { IsLocked: false } track || !item.Contains(frame) || item.IsImage)
            return null;
        int length = Math.Max(1, FrameRates.ToFrames(seconds, project.Fps));
        double source = item.SourceFrameAt(frame);
        if (frame > item.Position)
            Split(frame, new[] { item });
        Open(frame, length);

        var still = (TrackItem)item.Duplicate();
        still.LinkId = null;
        still.IsSelected = false;
        still.Position = frame;
        still.Length = length;
        still.Start = source;
        still.Speed = 0;
        still.FadeInFrame = still.FadeOutFrame = 0;
        still.VolumeKeyframes = new KeyframeCurve();
        track.Items.Add(still);
        return still;
    }

    // ── Sound ───────────────────────────────────────────────────────────────

    /// <summary>Puts the sound of a clip on its own track, linked to the picture, so each can be cut on its own.</summary>
    public AudioTrackItem? DetachAudio(TrackItem item)
    {
        Remark = null;
        if (IsLocked(item) || item.IsImage || item.IsFreezeFrame || item.IsMuted || project.ClipOf(item) is { Info.HasAudio: false })
            return null;
        var sound = new AudioTrackItem
        {
            ClipId = item.ClipId, FileName = item.FileName, Name = item.Name, Position = item.Position, Length = item.Length, Start = item.Start, Speed = item.Speed,
            Volume = item.Volume, Channels = item.Channels, VolumeKeyframes = item.VolumeKeyframes.Clone(), DisguiseVoice = item.DisguiseVoice, CleanVoice = item.CleanVoice,
            FadeInFrame = item.FadeInFrame, FadeOutFrame = item.FadeOutFrame, LinkId = item.LinkId ?? Guid.NewGuid()
        };
        item.LinkId = sound.LinkId;
        item.IsMuted = true;
        FreeTrack(TimelineTrackType.Audio, TrackRole.Sync, sound.Position, sound.EndPosition).Items.Add(sound);
        return sound;
    }

    public void Link(IReadOnlyCollection<TrackItemBase> items)
    {
        if (items.Count < 2)
            return;
        var link = Guid.NewGuid();
        foreach (var item in items)
            item.LinkId = link;
    }

    public void Unlink(IEnumerable<TrackItemBase> items)
    {
        foreach (var item in items.SelectMany(project.WithLinked).ToList())
            item.LinkId = null;
    }

    /// <summary>Takes silent stretches out of a clip and closes the holes. The ranges are timeline frames.</summary>
    public int CutOut(MediaTrackItem item, IReadOnlyList<(int From, int To)> ranges)
    {
        Remark = null;
        if (project.TrackOf(item) is not { IsLocked: false } track)
            return 0;
        int removed = 0;
        foreach (var (rawFrom, rawTo) in Merge(ranges).AsEnumerable().Reverse())
        {
            int from = Math.Max(rawFrom, item.Position), to = Math.Min(rawTo, item.EndPosition);
            if (to - from < 1)
                continue;
            var pieces = new List<TrackItemBase> { item };
            var after = to < item.EndPosition ? Split(to, pieces) : new List<TrackItemBase>();
            if (from > item.Position)
            {
                var silent = Split(from, pieces);
                RippleDelete(silent.Count > 0 ? silent : pieces);
            }
            else
            {
                RippleDelete(project.WithLinked(item).ToList());
                if (after.OfType<MediaTrackItem>().FirstOrDefault() is { } rest)
                    item = rest;
            }
            removed += to - from;
        }
        return removed;
    }

    // ── Finding things ──────────────────────────────────────────────────────

    /// <summary>Places where things begin or end, for snapping and for jumping from cut to cut.</summary>
    public IEnumerable<int> Edges(Func<TrackItemBase, bool>? include = null, Func<Track, bool>? tracks = null)
    {
        yield return 0;
        foreach (var track in project.Tracks)
            if (tracks?.Invoke(track) != false)
                foreach (var item in track.Items)
                    if (include?.Invoke(item) != false)
                    {
                        yield return item.Position;
                        yield return item.EndPosition;
                    }
    }

    public int NextCut(int frame) => Edges(tracks: t => !t.IsHidden && t.Type != TimelineTrackType.Caption).Where(f => f > frame).DefaultIfEmpty(project.DurationFrames).Min();
    public int PreviousCut(int frame) => Edges(tracks: t => !t.IsHidden && t.Type != TimelineTrackType.Caption).Where(f => f < frame).DefaultIfEmpty(0).Max();
}
