using System.Windows;
using System.Windows.Controls;
using PressPlay.Audio;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Themes;
using PressPlay.Timeline;

namespace PressPlay.Views;

/// <summary>Editing with the keyboard, the menus and the buttons.</summary>
public partial class MainWindow
{
    private enum SourceEdit { Insert, Overwrite, Append }

    private sealed record Copied(TrackItemBase Item, Guid Track, TimelineTrackType Type, TrackRole Role, int Offset);

    private readonly List<Copied> _clipboard = new();

    private int Playhead => _session.Programme.Position;

    // ── Moving around ───────────────────────────────────────────────────────

    private void GoTo(int frame)
    {
        var engine = _viewer.Active;
        engine.Pause();
        engine.Seek(Math.Clamp(frame, 0, Math.Max(0, engine.Timeline?.Duration ?? 0)));
        if (engine == _session.Programme)
            _timeline.Viewport.Show(engine.Position);
    }

    private void Step(int frames)
    {
        var engine = _viewer.Active;
        engine.Pause();
        engine.Seek(Math.Clamp(engine.Position + frames, 0, Math.Max(0, engine.Timeline?.Duration ?? 0)), scrub: true);
        if (engine == _session.Programme)
            _timeline.Viewport.Show(engine.Position);
    }

    private void JumpToCut(int direction)
    {
        if (_viewer.IsSourceActive && _session.SourceClip is { } clip)
        {
            // In the source, the stops are the marks and the ends.
            var stops = new List<int> { 0, _session.Source.Timeline?.Duration ?? 0 };
            if (clip.MarkIn is { } a) stops.Add(FrameRates.ToFrames(a, Project.Fps));
            if (clip.MarkOut is { } b) stops.Add(FrameRates.ToFrames(b, Project.Fps));
            int at = _session.Source.Position;
            GoTo(direction < 0 ? stops.Where(s => s < at).DefaultIfEmpty(0).Max() : stops.Where(s => s > at).DefaultIfEmpty(at).Min());
            return;
        }
        GoTo(direction < 0 ? _session.Editor.PreviousCut(Playhead) : _session.Editor.NextCut(Playhead));
    }

    private void JumpToMarker(int direction)
    {
        var frames = Project.Markers.Select(m => m.Frame).Where(f => direction > 0 ? f > Playhead : f < Playhead).ToList();
        if (frames.Count > 0)
            GoTo(direction > 0 ? frames.Min() : frames.Max());
    }

    private void ToggleLoop()
    {
        var engine = _session.Programme;
        engine.IsLooping = !engine.IsLooping;
        (engine.LoopStart, engine.LoopEnd) = (Project.MarkIn, Project.MarkOut);
    }

    private System.Windows.Threading.DispatcherTimer? _around;

    private void PlayAround()
    {
        _viewer.ShowStory();
        var engine = _session.Programme;
        int back = Playhead, reach = FrameRates.ToFrames(2, Project.Fps), end = Math.Min(back + reach, Project.DurationFrames);
        engine.Pause();
        engine.Seek(Math.Max(0, back - reach));
        engine.Play();
        _around?.Stop();
        var timer = _around = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) =>
        {
            if (engine.IsPlaying && engine.Position < end)
                return;
            timer.Stop();
            // Only goes back if the user hasn't taken over in the meantime.
            if (engine.IsPlaying || engine.Position >= end - 1)
            {
                engine.Pause();
                engine.Seek(back);
            }
        };
        timer.Start();
    }

    // ── What the commands act on ────────────────────────────────────────────

    /// <summary>
    /// The clips a cut at a frame affects: the selected ones that are there, or else the picture that is on
    /// screen (or whatever is on the track in use) with its sound.
    /// </summary>
    private List<TrackItemBase> TargetsAt(int frame)
    {
        bool isInside(TrackItemBase i) => frame > i.Position && frame < i.EndPosition && Project.TrackOf(i) is { IsLocked: false };
        var chosen = _session.Selection.Where(isInside).ToList();
        if (chosen.Count > 0)
            return chosen;
        var tracks = new[] { _session.ActiveTrack }.Concat(Project.Tracks.Where(t => t.Role == TrackRole.Picture)).Concat(Project.Tracks).Where(t => t is not null);
        var item = tracks.SelectMany(t => t!.Items).FirstOrDefault(isInside);
        return item is null ? new List<TrackItemBase>() : Project.WithLinked(item).Where(isInside).ToList();
    }

    private TrackItem? PictureAtPlayhead() =>
        _session.Selection.OfType<TrackItem>().FirstOrDefault(i => i.Contains(Playhead))
        ?? Project.Tracks.Where(t => t is { IsVideo: true, IsHidden: false, IsLocked: false }).Select(t => t.ItemAt(Playhead)).OfType<TrackItem>().FirstOrDefault();

    // ── Cutting ─────────────────────────────────────────────────────────────

    private void Split(bool everything)
    {
        var items = everything ? Project.Tracks.Where(t => !t.IsLocked).SelectMany(t => t.Items).ToList() : TargetsAt(Playhead);
        var halves = _session.Editor.Split(Playhead, items);
        if (halves.Count == 0)
        {
            _session.Notify("No clip at the playhead.");
            return;
        }
        _session.CommitEdit("Split");
        _session.SelectMany(halves);
    }

    private void TrimToPlayhead(bool isStart, bool ripple)
    {
        int frame = Playhead;
        var target = TargetsAt(frame).OrderBy(i => i is TrackItem ? 0 : 1).FirstOrDefault();
        if (target is null)
        {
            _session.Notify("No clip at the playhead.");
            return;
        }
        int start = target.Position;
        if (ripple)
        {
            if (isStart) _session.Editor.TrimStart(target, frame, true);
            else _session.Editor.TrimEnd(target, frame, true);
        }
        else
            foreach (var item in Project.WithLinked(target).Where(i => i == target || (isStart ? i.Position == target.Position : i.EndPosition == target.EndPosition)).ToList())
                if (isStart) _session.Editor.TrimStart(item, frame);
                else _session.Editor.TrimEnd(item, frame);
        _session.CommitEdit("Trim");
        if (ripple && isStart)
            _session.Programme.Seek(start);
    }

    private void Nudge(int frames)
    {
        var items = _session.Selection.Where(i => Project.TrackOf(i) is { IsLocked: false }).ToList();
        if (items.Count == 0 || items.Min(i => i.Position) + frames < 0)
            return;
        _session.Editor.Move(items.Select(i => (i, Project.TrackOf(i)!, i.Position + frames)).ToList());
        _session.CommitEdit("Move");
    }

    private void AddTransition(TransitionKind kind)
    {
        int frames = Math.Max(2, FrameRates.ToFrames(_settings.TransitionSeconds, Project.Fps));
        // The cut nearest to the playhead on the track in use, or the start of the selected clip.
        var track = _session.Primary is MediaTrackItem chosen ? Project.TrackOf(chosen) : _session.ActiveTrack is { Role: not TrackRole.Graphics } active && active.Items.Count > 1 ? active : Project.Tracks.LastOrDefault(t => t.Role == TrackRole.Picture && t.IsVideo);
        var item = _session.Primary as MediaTrackItem is { } selected && TimelineEditor.Previous(track!, selected) is { } before && before.EndPosition >= selected.Position ? selected
            : track?.InOrder().OfType<MediaTrackItem>().Where(i => TimelineEditor.Previous(track, i) is { } p && p.EndPosition >= i.Position).MinBy(i => Math.Abs(i.Position - Playhead));
        if (item is null)
        {
            _session.Notify("No cut to dissolve.");
            return;
        }
        if (!_session.Editor.AddTransition(item, kind, frames))
        {
            _session.Notify(_session.Editor.Remark ?? "Not enough media for a transition.", NoticeKind.Warning);
            _session.Undo.Revert();
            _session.Touch();
            return;
        }
        _session.CommitEdit("Transition");
        _session.Select(item);
    }

    private void FreezeFrame()
    {
        if (PictureAtPlayhead() is not { } item)
            return;
        var frozen = _session.Editor.FreezeFrame(item, Playhead, 2);
        _session.CommitEdit("Freeze frame");
        if (frozen is not null)
            _session.Select(frozen);
    }

    private void DetachAudio()
    {
        foreach (var item in _session.Selection.OfType<TrackItem>().ToList())
            _session.Editor.DetachAudio(item);
        _session.CommitEdit("Detach audio");
    }

    private void SetSpeed(double speed)
    {
        _session.SetSpeed(speed);
        _session.CommitEdit("Speed");
    }

    private void ToggleEnabled()
    {
        bool isOn = !(_session.Primary?.IsEnabled ?? true);
        foreach (var item in _session.Selection)
            item.IsEnabled = isOn;
        _session.Commit(isOn ? "Enable clip" : "Disable clip");
    }

    private void CloseGaps()
    {
        var track = _session.Primary is { } item ? Project.TrackOf(item) : _session.ActiveTrack ?? Project.Tracks.LastOrDefault(t => t.Role == TrackRole.Picture);
        if (track is null)
            return;
        int count = _session.Editor.CloseGaps(track);
        _session.CommitEdit("Close gaps");
        _session.Notify(count == 0 ? $"“{track.Name}” has no gaps." : count == 1 ? "1 gap closed." : $"{count} gaps closed.");
    }

    // ── Deleting ────────────────────────────────────────────────────────────

    private void Delete()
    {
        if (_session.Selection.Count == 0)
        {
            if (_timeline.Surface.SelectedGap is not null) RippleDelete();
            else if (_media.IsKeyboardFocusWithin && _media.Selected is not null) RemoveClips();
            return;
        }
        _session.Editor.Delete(_session.Selection);
        _session.Select(null);
        _session.CommitEdit("Delete");
    }

    private void RippleDelete()
    {
        if (_session.Selection.Count == 0)
        {
            if (_timeline.Surface.SelectedGap is not { } gap)
                return;
            if (!_session.Editor.CloseGapAt(gap.Track, gap.From))
                _session.Notify("Another track blocks that gap.");
            _session.CommitEdit("Close gap");
            return;
        }
        _session.Editor.RippleDelete(_session.Selection);
        _session.Select(null);
        _session.CommitEdit("Ripple delete");
    }

    private void RemoveRange(bool close)
    {
        int from = Project.MarkIn ?? 0, to = Project.MarkOut ?? Project.DurationFrames;
        if (to <= from)
            return;
        if (close) _session.Editor.Extract(from, to);
        else _session.Editor.Lift(from, to);
        (Project.MarkIn, Project.MarkOut) = (null, null);
        _session.CommitEdit("Remove in to out");
        _session.Programme.Seek(from);
    }

    // ── Copying ─────────────────────────────────────────────────────────────

    private void Copy()
    {
        var items = _session.Selection;
        if (items.Count == 0)
            return;
        int start = items.Min(i => i.Position);
        _clipboard.Clear();
        foreach (var item in items)
            if (Project.TrackOf(item) is { } track)
                _clipboard.Add(new Copied(item.Duplicate(), track.Id, track.Type, track.Role, item.Position - start));
        _commands.RefreshButtons();
    }

    private void Paste(int frame)
    {
        if (_clipboard.Count == 0)
            return;
        var pasted = new List<TrackItemBase>();
        var links = new Dictionary<Guid, Guid>();
        foreach (var copied in _clipboard)
        {
            var item = copied.Item.Duplicate();
            if (item is MediaTrackItem media && Project.FindClip(media.ClipId) is null)
                continue;
            if (item.LinkId is { } link)
                item.LinkId = links.TryGetValue(link, out var other) ? other : links[link] = Guid.NewGuid();
            int start = frame + copied.Offset;
            // On the track it came from, unless the user has chosen another of the same kind and copied only one.
            var track = _clipboard.Count == 1 && _session.ActiveTrack is { IsLocked: false } active && active.Accepts(item) ? active : Project.Tracks.FirstOrDefault(t => t.Id == copied.Track && !t.IsLocked) ?? _session.Editor.TrackFor(item, copied.Role);
            if (item is GraphicTrackItem && !track.IsFree(start, start + item.Length))
                track = _session.Editor.FreeTrack(TimelineTrackType.Video, TrackRole.Graphics, start, start + item.Length);
            _session.Editor.Overwrite(track, start, item);
            pasted.Add(item);
        }
        if (pasted.Count == 0)
        {
            _session.Notify("Those files aren't in this project.", NoticeKind.Warning);
            return;
        }
        _session.CommitEdit("Paste");
        _session.SelectMany(pasted);
        _session.Programme.Seek(pasted.Max(i => i.EndPosition));
    }

    private void Duplicate()
    {
        var items = _session.Selection;
        var before = _clipboard.ToList();
        Copy();
        Paste(items.Max(i => i.EndPosition));
        _clipboard.Clear();
        _clipboard.AddRange(before);
    }

    private void PasteLook()
    {
        var source = _clipboard[0].Item;
        int count = 0;
        foreach (var item in _session.Selection)
        {
            if (source is TrackItem from && item is TrackItem to)
            {
                to.Effects = new(from.Effects.Select(e => e.Clone()));
                (to.FitMode, to.TranslateX, to.TranslateY, to.ScaleX, to.ScaleY, to.Rotation, to.Opacity) = (from.FitMode, from.TranslateX, from.TranslateY, from.ScaleX, from.ScaleY, from.Rotation, from.Opacity);
                (to.CropLeft, to.CropTop, to.CropRight, to.CropBottom, to.FlipHorizontal, to.BlendMode) = (from.CropLeft, from.CropTop, from.CropRight, from.CropBottom, from.FlipHorizontal, from.BlendMode);
                count++;
            }
            if (source is MediaTrackItem sound && item is MediaTrackItem other)
            {
                (other.Volume, other.Channels, other.CleanVoice, other.DisguiseVoice) = (sound.Volume, sound.Channels, sound.CleanVoice, sound.DisguiseVoice);
                if (item is not TrackItem) count++;
            }
            if (source is GraphicTrackItem look && item is GraphicTrackItem graphic)
            {
                (graphic.Style, graphic.Animation, graphic.Anchor, graphic.TextScale, graphic.PrimaryColor, graphic.AccentColor, graphic.TextColor) = (look.Style, look.Animation, look.Anchor, look.TextScale, look.PrimaryColor, look.AccentColor, look.TextColor);
                (graphic.TranslateX, graphic.TranslateY, graphic.ScaleX, graphic.ScaleY) = (look.TranslateX, look.TranslateY, look.ScaleX, look.ScaleY);
                count++;
            }
        }
        if (count > 0) _session.Commit("Paste attributes");
        else _session.Notify("Different kinds of clip.");
    }

    // ── Marks ───────────────────────────────────────────────────────────────

    private void Mark(bool isStart)
    {
        if (_viewer.IsSourceActive)
        {
            if (_session.SourceClip is not { } clip)
                return;
            double at = FrameRates.ToSeconds(_session.Source.Position + (isStart ? 0 : 1), Project.Fps);
            if (isStart)
            {
                clip.MarkIn = at;
                if (clip.MarkOut <= at) clip.MarkOut = null;
            }
            else
            {
                clip.MarkOut = Math.Min(at, clip.Info.Duration > 0 ? clip.Info.Duration : at);
                if (clip.MarkIn >= at) clip.MarkIn = null;
            }
            _session.Touch();
            return;
        }
        // Mark out is the last picture included, so the limit is one frame later.
        if (isStart)
        {
            Project.MarkIn = Playhead;
            if (Project.MarkOut <= Playhead) Project.MarkOut = null;
        }
        else
        {
            Project.MarkOut = Math.Max(1, Math.Min(Playhead + 1, Math.Max(Project.DurationFrames, 1)));
            if (Project.MarkIn >= Project.MarkOut) Project.MarkIn = null;
        }
        MarksChanged();
    }

    private void MarkClip()
    {
        var items = _session.Selection.Count > 0 ? _session.Selection : PictureAtPlayhead() is { } item ? new[] { item } : Array.Empty<TrackItemBase>();
        if (items.Count == 0)
            return;
        (Project.MarkIn, Project.MarkOut) = (items.Min(i => i.Position), items.Max(i => i.EndPosition));
        MarksChanged();
    }

    private void ClearMarks()
    {
        if (_viewer.IsSourceActive && _session.SourceClip is { } clip)
            (clip.MarkIn, clip.MarkOut) = (null, null);
        else
            (Project.MarkIn, Project.MarkOut) = (null, null);
        MarksChanged();
    }

    private void MarksChanged()
    {
        if (_session.Programme.IsLooping)
            (_session.Programme.LoopStart, _session.Programme.LoopEnd) = (Project.MarkIn, Project.MarkOut);
        _session.Touch();
    }

    private void AddMarker(MarkerKind kind)
    {
        var marker = new Marker { Frame = Playhead, Kind = kind };
        Project.Markers.Add(marker);
        _session.Commit(kind == MarkerKind.FactCheck ? "Fact to verify" : "Marker");
        ShowPanel("markers");
        PanelOf<Panels.MarkersPanel>()?.Edit(marker);
    }

    // ── Sound ───────────────────────────────────────────────────────────────

    private async void TightenPauses()
    {
        int removed = 0, count = 0;
        foreach (var item in _session.Selection.OfType<MediaTrackItem>().OrderByDescending(i => i.Position).ToList())
        {
            if (Project.ClipOf(item) is not { Info.HasAudio: true, Status: MediaStatus.Ready } clip || !Project.AllItems.Contains(item))
                continue;
            var sound = await _session.Sound.GetAsync(MediaLibrary.Describe(clip), new AudioVariant(1, false, false), 0, clip.Info.Duration);
            if (sound is null)
                continue;
            var pauses = SpeechPauses.Find(sound, item, Project.Fps);
            count += pauses.Count;
            removed += _session.Editor.CutOut(item, pauses);
        }
        _session.CommitEdit("Remove pauses");
        _session.Notify(count == 0 ? "No pauses found." : $"{count} {(count == 1 ? "pause" : "pauses")} removed: {FrameRates.ToSeconds(removed, Project.Fps):0.0} seconds less.", count == 0 ? NoticeKind.Info : NoticeKind.Good);
    }

    private async void MatchLoudness()
    {
        var items = _session.Selection.OfType<MediaTrackItem>().Where(i => Project.ClipOf(i) is { Info.HasAudio: true, Status: MediaStatus.Ready }).ToList();
        int changed = await ClipLoudness.MatchAsync(items, i => Project.ClipOf(i)!, _session.Sound, Project.Fps);
        _session.Commit("Match loudness");
        _session.Notify(changed == 0 ? "Those clips are silent." : changed == 1 ? "Speech normalised." : $"{changed} clips levelled.", changed == 0 ? NoticeKind.Info : NoticeKind.Good);
    }

    // ── From the media panel to the story ───────────────────────────────────

    private ProjectClip? SourceForEdit() => _viewer.IsSourceActive && _session.SourceClip is { } open ? open : _media.Selected ?? _session.SourceClip;

    private bool HasSource() => SourceForEdit() is { Status: MediaStatus.Ready };

    private void PlaceSource(SourceEdit edit)
    {
        // Several files chosen in the panel go one after another.
        var clips = !_viewer.IsSourceActive && _media.SelectedClips.Count > 1 ? _media.SelectedClips : SourceForEdit() is { } one ? new[] { one } : Array.Empty<ProjectClip>();
        clips = clips.Where(c => c.Status == MediaStatus.Ready).ToList();
        if (clips.Count == 0)
            return;
        SuggestFormat(clips[0]);
        var items = clips.Select(c => (TrackItemBase)_session.Editor.Create(c, c.MarkIn, c.MarkOut, _settings.StillSeconds)).ToList();
        int frame = Playhead, end = frame;
        foreach (var group in items.GroupBy(i => i is AudioTrackItem))
        {
            var track = _session.ActiveTrack is { IsLocked: false } active && active.Accepts(group.First()) && active.Role != TrackRole.Graphics ? active : _session.Editor.TrackFor(group.First());
            var list = group.ToArray();
            for (int i = 1; i < list.Length; i++)
                list[i].Position = list[i - 1].EndPosition;
            switch (edit)
            {
                case SourceEdit.Append: frame = _session.Editor.Append(track, list); break;
                case SourceEdit.Insert: _session.Editor.Insert(track, frame, list); break;
                default: _session.Editor.Overwrite(track, frame, list); break;
            }
            end = Math.Max(end, list.Max(i => i.EndPosition));
        }
        _session.CommitEdit(edit switch { SourceEdit.Append => "Append", SourceEdit.Insert => "Insert", _ => "Overwrite" });
        _session.SelectMany(items);
        // Ready for the next one.
        _session.Programme.Seek(end);
        _timeline.Viewport.Show(end);
    }

    private void ReplaceClip()
    {
        if (_session.Primary is not MediaTrackItem item || _media.Selected is not { Status: MediaStatus.Ready } clip)
            return;
        if (item is AudioTrackItem == clip.Info.HasVideo && item is not AudioTrackItem || item is AudioTrackItem && !clip.Info.HasAudio)
        {
            _session.Notify("Replace sound with sound, and picture with picture.");
            return;
        }
        double start = FrameRates.ToFrames(clip.MarkIn ?? 0, Project.Fps);
        int available = clip.Info.IsImage ? int.MaxValue : (int)((clip.LengthInFrames(Project.Fps) - start) / Math.Max(0.01, item.Speed));
        (item.ClipId, item.Start) = (clip.Id, start);
        if (item is TrackItem picture) (picture.FileName, picture.IsImage) = (clip.FileName, clip.Info.IsImage);
        else if (item is AudioTrackItem audio) audio.FileName = clip.FileName;
        bool isShorter = available < item.Length;
        if (isShorter) item.Length = Math.Max(1, available);
        _session.Commit("Replace clip");
        if (isShorter)
            _session.Notify("The new file is shorter: a gap is left.", NoticeKind.Warning);
    }

    private void ShowInMedia()
    {
        if (_session.Primary is not MediaTrackItem item || Project.ClipOf(item) is not { } clip)
            return;
        ShowPanel("media");
        _media.Select(clip);
        _session.OpenSource(clip, FrameRates.ToSeconds(item.SourceFrameAt(Math.Clamp(Playhead, item.Position, item.EndPosition - 1)), Project.Fps));
    }

    // ── Tracks ──────────────────────────────────────────────────────────────

    private void AddTrack(TrackRole role, Track? next, bool isAbove = true)
    {
        var type = role is TrackRole.Picture or TrackRole.Graphics ? TimelineTrackType.Video : TimelineTrackType.Audio;
        int same = Project.Tracks.Count(t => t.Role == role);
        var track = Track.Create(type, role, same == 0 ? RundownNames.NameOf(role) : $"{RundownNames.NameOf(role)} {same + 1}");
        if (next is null)
        {
            // A new layer of pictures goes over the ones there are, and new sound at the bottom.
            int first = Project.Tracks.ToList().FindIndex(t => t.Role == role);
            Project.Tracks.Insert(type == TimelineTrackType.Audio ? Project.Tracks.Count : first >= 0 ? first : 0, track);
        }
        else
            Project.Tracks.Insert(Project.Tracks.IndexOf(next) + (isAbove ? 0 : 1), track);
        _session.ActiveTrack = track;
        _session.Commit("New track");
        _timeline.Reveal(track);
    }

    private void DeleteTrack(Track track)
    {
        if (track.Items.Count > 0 && Dialogs.Dialogs.Ask(this, $"Delete “{track.Name}”?", $"It has {track.Items.Count} {(track.Items.Count == 1 ? "clip" : "clips")}. The files stay in the project.", IconKind.Trash, "Delete track", "Cancel") != 0)
            return;
        Project.Tracks.Remove(track);
        if (_session.ActiveTrack == track) _session.ActiveTrack = null;
        _session.Select(null);
        _session.Commit("Delete track");
    }

    private void ShowTrackMenu(Track track)
    {
        MenuItem Entry(string name, IconKind icon, Action run, bool can = true)
        {
            var item = new MenuItem { Header = name, IsEnabled = can };
            Look.SetIcon(item, icon);
            item.Click += (_, _) => run();
            return item;
        }
        MenuItem Sub(string name, IconKind icon, IEnumerable<MenuItem> entries)
        {
            var item = new MenuItem { Header = name };
            Look.SetIcon(item, icon);
            foreach (var entry in entries) item.Items.Add(entry);
            return item;
        }

        var tracks = Project.Tracks;
        int index = tracks.IndexOf(track);
        var roles = track.IsAudio ? new[] { TrackRole.Voice, TrackRole.Sync, TrackRole.Ambience, TrackRole.Music } : track.IsVideo ? new[] { TrackRole.Picture, TrackRole.Graphics } : Array.Empty<TrackRole>();
        void Swap(int by)
        {
            tracks.Move(index, index + by);
            _session.Commit("Move track");
        }
        var menu = new ContextMenu();
        foreach (var entry in new object?[]
                 {
                     Entry("Select its clips", IconKind.Select, () => _session.SelectMany(track.Items), track.Items.Count > 0),
                     Entry("Close gaps", IconKind.CloseGaps, () => { _session.ActiveTrack = track; _session.Select(null); CloseGaps(); }, !track.IsLocked && track.Items.Count > 0),
                     new Separator(),
                     roles.Length > 0 ? Sub("New track above", IconKind.Plus, roles.Select(r => Entry(RundownNames.NameOf(r), RundownNames.IconOf(r), () => AddTrack(r, track)))) : null,
                     roles.Length > 0 ? Sub("New track below", IconKind.Plus, roles.Select(r => Entry(RundownNames.NameOf(r), RundownNames.IconOf(r), () => AddTrack(r, track, false)))) : null,
                     Entry("Move up", IconKind.ChevronUp, () => Swap(-1), index > 0),
                     Entry("Move down", IconKind.ChevronDown, () => Swap(1), index < tracks.Count - 1),
                     new Separator(),
                     roles.Length > 0 ? Sub("Role", RundownNames.IconOf(track.Role), roles.Select(r =>
                     {
                         var item = Entry(RundownNames.NameOf(r), RundownNames.IconOf(r), () =>
                         {
                             if (track.Name == RundownNames.NameOf(track.Role)) track.Name = RundownNames.NameOf(r);
                             track.Role = r;
                             _session.Commit("Track role");
                         });
                         item.IsChecked = track.Role == r;
                         return item;
                     })) : null,
                     Sub("Height", IconKind.ZoomFit, new[] { ("Low", 40), ("Normal", 64), ("High", 110) }.Select(h => Entry(h.Item1, IconKind.None, () =>
                     {
                         track.Height = h.Item2;
                         _timeline.Surface.UpdateContent();
                         _session.Touch();
                     }))),
                     new Separator(),
                     Entry("Delete track", IconKind.Trash, () => DeleteTrack(track), tracks.Count > 1)
                 })
            if (entry is not null)
                menu.Items.Add(entry);
        menu.IsOpen = true;
    }

    // ── Menus of the timeline ───────────────────────────────────────────────

    private void ShowTimelineMenu(TimelineSpot spot)
    {
        if (spot.Item is null)
        {
            var paste = _commands.Entry("paste", "Paste here");
            paste.InputGestureText = "";
            var hole = new MenuItem { Header = "Close gap", IsEnabled = spot.Gap is not null };
            Look.SetIcon(hole, IconKind.CloseGaps);
            hole.Click += (_, _) =>
            {
                if (!_session.Editor.CloseGapAt(spot.Track!, spot.Gap!.Value.From))
                    _session.Notify("Another track blocks that gap.");
                _session.CommitEdit("Close gap");
            };
            var menu = _commands.ContextMenu(hole, "close-gaps", "-", paste, "-", "marker", "marker-fact", "voice-over", "-", (Func<object?>)NewTrackMenu);
            // Paste goes where the mouse is, not where the playhead was.
            _session.Programme.Seek(spot.Frame);
            menu.IsOpen = true;
            return;
        }

        object[] entries = spot.Item switch
        {
            GraphicTrackItem graphic => new object[] { GraphicEntry(graphic), "cut", "copy", "paste-looks", "duplicate", "-", "split", "enable", "-", "delete" },
            CaptionTrackItem => new object[] { "cut", "copy", "duplicate", "-", "split", "-", "delete" },
            AudioTrackItem => new object[] { "cut", "copy", "paste-looks", "duplicate", "-", "split", "trim-start", "trim-end", (Func<object?>)SpeedMenu, "-", "match-loudness", "tighten", "enable", "-", "link", "unlink", "show-in-media", "replace", "-", "delete", "ripple-delete" },
            _ => new object[] { "cut", "copy", "paste-looks", "duplicate", "-", "split", "trim-start", "trim-end", "-", (Func<object?>)TransitionMenu, (Func<object?>)SpeedMenu, "freeze", "-", "detach-audio", "match-loudness", "tighten", "enable", "-", "link", "unlink", "show-in-media", "replace", "-", "delete", "ripple-delete" }
        };
        _commands.ContextMenu(entries).IsOpen = true;
    }

    private object GraphicEntry(GraphicTrackItem graphic)
    {
        var item = new MenuItem { Header = "Edit text" };
        Look.SetIcon(item, IconKind.Edit);
        item.Click += (_, _) => _inspector.FocusText();
        return item;
    }

    private object? TransitionMenu()
    {
        var menu = new MenuItem { Header = "Transition" };
        Look.SetIcon(menu, IconKind.Transition);
        if (_session.Primary is not MediaTrackItem item || Project.TrackOf(item) is not { } track || TimelineEditor.Previous(track, item) is not { } previous || previous.EndPosition < item.Position)
        {
            menu.IsEnabled = false;
            return menu;
        }
        bool has = TimelineEditor.TransitionLength(track, item) > 0;
        foreach (var kind in Enum.GetValues<TransitionKind>())
        {
            var entry = new MenuItem { Header = TransitionNames.NameOf(kind), IsChecked = has && item is TrackItem p && p.Transition == kind };
            entry.Click += (_, _) =>
            {
                if (has && item is TrackItem picture)
                {
                    picture.Transition = kind;
                    _session.Commit("Transition");
                }
                else
                    AddTransition(kind);
            };
            menu.Items.Add(entry);
        }
        menu.Items.Add(new Separator());
        var remove = new MenuItem { Header = "Straight cut", IsEnabled = has };
        remove.Click += (_, _) =>
        {
            _session.Editor.RemoveTransition(item);
            _session.CommitEdit("Remove transition");
        };
        menu.Items.Add(remove);
        return menu;
    }

    private void ShowRulerMenu(int frame, Marker? marker)
    {
        _viewer.ShowStory();
        _session.Programme.Seek(Math.Min(frame, Project.DurationFrames));
        var entries = new List<object>();
        if (marker is not null)
        {
            var edit = new MenuItem { Header = "Edit marker" };
            Look.SetIcon(edit, IconKind.Edit);
            edit.Click += (_, _) => OpenMarker(marker);
            var remove = new MenuItem { Header = "Delete marker" };
            Look.SetIcon(remove, IconKind.Trash);
            remove.Click += (_, _) =>
            {
                Project.Markers.Remove(marker);
                _session.Commit("Delete marker");
            };
            entries.AddRange(new object[] { edit, remove, "-" });
        }
        entries.AddRange(new object[] { "mark-in", "mark-out", "mark-clear", "-", "marker", "marker-fact", "-", "lift", "extract" });
        _commands.ContextMenu(entries.ToArray()).IsOpen = true;
    }

    private void OpenMarker(Marker marker)
    {
        ShowPanel("markers");
        PanelOf<Panels.MarkersPanel>()?.Edit(marker);
    }
}
