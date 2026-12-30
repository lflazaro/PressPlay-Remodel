using PressPlay.Editing;
using PressPlay.Models;

namespace PressPlay.Tests;

public sealed class TimelineEditorTests
{
    private readonly Project _project = Project.CreateDefault();
    private readonly TimelineEditor _editor;
    private Track Graphics => _project.Tracks[0];
    private Track Pictures => _project.Tracks[1];
    private Track Voice => _project.Tracks[2];
    private Track Music => _project.Tracks[3];

    public TimelineEditorTests() => _editor = new TimelineEditor(_project);

    private ProjectClip Clip(double seconds, bool sound = true)
    {
        var clip = new ProjectClip($@"C:\media\{_project.Clips.Count}.mp4") { Info = new MediaInfo { Duration = seconds, HasVideo = true, HasAudio = sound, Width = 1920, Height = 1080, Fps = 25 } };
        _project.Clips.Add(clip);
        return clip;
    }

    /// <summary>Clips with spare material at both ends, one after another.</summary>
    private TrackItem[] Pics(params int[] lengths)
    {
        var items = new List<TrackItem>();
        foreach (int length in lengths)
        {
            var item = new TrackItem { ClipId = Clip(60).Id, Start = 100, Position = Pictures.EndPosition, Length = length };
            Pictures.Items.Add(item);
            items.Add(item);
        }
        return items.ToArray();
    }

    private static T Put<T>(Track track, T item, int position, int length) where T : TrackItemBase
    {
        (item.Position, item.Length) = (position, length);
        track.Items.Add(item);
        return item;
    }

    private static string Layout(Track track) => string.Join(" ", track.InOrder().Select(i => $"{i.Position}-{i.EndPosition}"));

    private void AssertValid()
    {
        foreach (var track in _project.Tracks)
            foreach (var item in track.Items)
            {
                Assert.True(item.Position >= 0 && item.Length > 0, "position or length");
                Assert.True(item is not MediaTrackItem m || m.Start >= -0.001, "starts before its material");
                Assert.True(_editor.EndLimits(item).Max >= item.EndPosition, "ends after its material");
                for (int f = item.Position; f < item.EndPosition; f += 5)
                    Assert.True(track.Items.Count(i => i.Contains(f)) <= 2, "three clips at once");
            }
    }

    [Fact]
    public void A_clip_uses_its_marks()
    {
        var clip = Clip(20);
        (clip.MarkIn, clip.MarkOut) = (2, 5);
        var item = _editor.Create(clip);
        Assert.Equal((50, 75), ((int)item.Start, item.Length));
        Assert.Equal(500, _editor.Create(Clip(20)).Length);
    }

    [Fact]
    public void Overwrite_cuts_what_was_there()
    {
        var pics = Pics(100, 100);
        _editor.Overwrite(Pictures, 50, new TrackItem { ClipId = pics[0].ClipId, Length = 20 });
        Assert.Equal("0-50 50-70 70-100 100-200", Layout(Pictures));
        Assert.Equal(170, Pictures.InOrder().ElementAt(2).Start);

        _editor.Overwrite(Pictures, 90, new TrackItem { ClipId = pics[0].ClipId, Length = 30 });
        Assert.Equal("0-50 50-70 70-90 90-120 120-200", Layout(Pictures));
        Assert.Equal(120, pics[1].Start);
        AssertValid();
    }

    [Fact]
    public void Insert_moves_everything_that_starts_later_and_keeps_what_is_going_on()
    {
        Pics(100, 100);
        Put(Graphics, new GraphicTrackItem(), 110, 50);
        Put(Music, new AudioTrackItem(), 0, 200);
        _project.Markers.Add(new Marker { Frame = 150 });
        _project.Rundown.Add(new RundownSegment { StartFrame = 100, EndFrame = 200 });

        _editor.Insert(Pictures, 100, new TrackItem { Length = 40 });
        Assert.Equal("0-100 100-140 140-240", Layout(Pictures));
        Assert.Equal("150-200", Layout(Graphics));
        Assert.Equal("0-200", Layout(Music));
        Assert.Equal(190, _project.Markers[0].Frame);
        Assert.Equal((140, 240), (_project.Rundown[0].StartFrame, _project.Rundown[0].EndFrame));

        _editor.Insert(Pictures, 50, new TrackItem { Length = 10 });
        Assert.Equal("0-50 50-60 60-110 110-150 150-250", Layout(Pictures));
    }

    [Fact]
    public void Ripple_delete_closes_the_hole_on_every_track()
    {
        var pics = Pics(100, 100, 100);
        Put(Graphics, new GraphicTrackItem(), 120, 50);
        Put(Graphics, new GraphicTrackItem(), 210, 50);
        Put(Music, new AudioTrackItem(), 0, 300);
        _editor.RippleDelete(new[] { pics[1] });
        Assert.Equal("0-100 100-200", Layout(Pictures));
        // The name of whoever was in the clip goes with it.
        Assert.Equal("110-160", Layout(Graphics));
        Assert.Equal("0-200", Layout(Music));
    }

    [Fact]
    public void Ripple_delete_under_a_voice_over_keeps_the_rest_of_the_story_in_place()
    {
        var pics = Pics(75, 75, 100, 200);
        Put(Voice, new AudioTrackItem(), 0, 250);
        _editor.RippleDelete(new[] { pics[1] });
        // The third shot moves up under the voice; the interview that follows stays where it was.
        Assert.Equal("0-75 75-175 250-450", Layout(Pictures));
        Assert.Contains("speech", _editor.Remark);
    }

    [Fact]
    public void Ripple_delete_of_an_interview_brings_the_next_voice_over_with_its_lead()
    {
        var pics = Pics(100, 200, 100);
        Put(Voice, new AudioTrackItem(), 290, 110);
        _editor.RippleDelete(new[] { pics[1] });
        Assert.Equal("0-100 100-200", Layout(Pictures));
        Assert.Equal("90-200", Layout(Voice));
    }

    [Fact]
    public void Ripple_delete_of_graphics_moves_nothing()
    {
        Pics(100, 100);
        var name = Put(Graphics, new GraphicTrackItem(), 20, 50);
        Put(Graphics, new GraphicTrackItem(), 120, 50);
        _editor.RippleDelete(new[] { name });
        Assert.Equal("120-170", Layout(Graphics));
        Assert.Equal("0-100 100-200", Layout(Pictures));
    }

    [Fact]
    public void Locked_tracks_never_change()
    {
        var pics = Pics(100, 100);
        Put(Music, new AudioTrackItem(), 100, 100);
        Music.IsLocked = true;
        _editor.Insert(Pictures, 0, new TrackItem { Length = 25 });
        _editor.Delete(Music.Items);
        _editor.Lift(0, 500);
        Assert.Equal("100-200", Layout(Music));
        Assert.Empty(Pictures.Items);
        Pictures.IsLocked = true;
        _editor.Overwrite(Pictures, 0, new TrackItem { Length = 25 });
        Assert.Empty(Pictures.Items);
    }

    [Fact]
    public void Extract_takes_the_stretch_out_of_everything_but_music_plays_on()
    {
        Pics(100, 100);
        Put(Voice, new AudioTrackItem { Start = 0 }, 0, 200);
        Put(Music, new AudioTrackItem { Start = 0 }, 0, 200);
        _editor.Extract(80, 120);
        Assert.Equal("0-80 80-160", Layout(Pictures));
        Assert.Equal("0-80 80-160", Layout(Voice));
        Assert.Equal("0-160", Layout(Music));
        Assert.Equal(120, Voice.InOrder().Last().Start);
    }

    [Fact]
    public void Trimming_stops_at_the_neighbour_and_at_the_end_of_the_material()
    {
        var pics = Pics(100, 100);
        Assert.Equal(100, _editor.TrimEnd(pics[0], 160));
        Assert.Equal(100, _editor.TrimStart(pics[1], 40));
        Assert.Equal(130, _editor.TrimStart(pics[1], 130));
        Assert.Equal(130, pics[1].Start);
        Assert.Equal(1500, _editor.TrimEnd(pics[1], 99999) - pics[1].Position + (int)pics[1].Start);
        Assert.Equal(100, _editor.TrimStart(pics[1], -500));
        AssertValid();
    }

    [Fact]
    public void Ripple_trims_keep_the_cut_together()
    {
        var pics = Pics(100, 100, 100);
        Assert.Equal(60, _editor.TrimEnd(pics[0], 60, ripple: true));
        Assert.Equal("0-60 60-160 160-260", Layout(Pictures));
        _editor.TrimEnd(pics[0], 90, ripple: true);
        Assert.Equal("0-90 90-190 190-290", Layout(Pictures));

        // From the start: the clip stays in place and begins with a later picture.
        _editor.TrimStart(pics[1], 120, ripple: true);
        Assert.Equal("0-90 90-160 160-260", Layout(Pictures));
        Assert.Equal(130, pics[1].Start);
        _editor.TrimStart(pics[1], 70, ripple: true);
        Assert.Equal("0-90 90-180 180-280", Layout(Pictures));
        Assert.Equal(110, pics[1].Start);
        AssertValid();
    }

    [Fact]
    public void Rolling_moves_the_cut_only()
    {
        var pics = Pics(100, 100);
        Assert.Equal(130, _editor.Roll(pics[0], pics[1], 130));
        Assert.Equal("0-130 130-200", Layout(Pictures));
        Assert.Equal(130, pics[1].Start);
        // The second clip only has 100 frames before the ones it was showing.
        _editor.Roll(pics[0], pics[1], -50);
        Assert.Equal("0-1 1-200", Layout(Pictures));
        AssertValid();
    }

    [Fact]
    public void Slipping_shows_another_part_without_going_past_the_ends()
    {
        var pic = Pics(100)[0];
        Assert.Equal(40, _editor.Slip(pic, 40));
        Assert.Equal((140, 0, 100), ((int)pic.Start, pic.Position, pic.Length));
        _editor.Slip(pic, 99999);
        Assert.Equal(1400, pic.Start);
        _editor.Slip(pic, -99999);
        Assert.Equal(0, pic.Start);
    }

    [Fact]
    public void Dropping_a_clip_a_little_over_its_neighbour_dissolves()
    {
        var pics = Pics(100, 100, 100);
        _editor.Move(new[] { ((TrackItemBase)pics[1], Pictures, 88) });
        Assert.Equal("0-100 88-188 200-300", Layout(Pictures));
        Assert.Equal(12, TimelineEditor.TransitionLength(Pictures, pics[1]));

        // Well inside it, it replaces it.
        _editor.Move(new[] { ((TrackItemBase)pics[1], Pictures, 20) });
        Assert.Equal("0-20 20-120 200-300", Layout(Pictures));

        _editor.Move(new[] { ((TrackItemBase)pics[1], Pictures, 110) }, alwaysOverwrite: true);
        Assert.Equal("0-20 110-210 210-300", Layout(Pictures));
        AssertValid();
    }

    [Fact]
    public void Several_items_move_together_and_never_before_the_start()
    {
        var pics = Pics(50, 50, 50);
        var name = Put(Graphics, new GraphicTrackItem(), 60, 20);
        _editor.Move(new[] { ((TrackItemBase)pics[1], Pictures, -30), (name, Graphics, -20) });
        Assert.Equal(0, pics[1].Position);
        Assert.Equal(10, name.Position);
        Assert.Equal("0-50 100-150", Layout(Pictures));
    }

    [Fact]
    public void A_transition_uses_the_spare_material_of_both_clips()
    {
        var pics = Pics(100, 100);
        Assert.True(_editor.AddTransition(pics[1], TransitionKind.Dissolve, 20));
        Assert.Equal("0-110 90-200", Layout(Pictures));
        Assert.Equal(90, pics[1].Start);
        Assert.Null(_editor.Remark);

        // Asking again changes its length; removing it restores the cut.
        _editor.AddTransition(pics[1], TransitionKind.Wipe, 10);
        Assert.Equal("0-105 95-200", Layout(Pictures));
        _editor.RemoveTransition(pics[1]);
        Assert.Equal("0-100 100-200", Layout(Pictures));
        Assert.Equal(100, pics[1].Start);
    }

    [Fact]
    public void Without_spare_material_the_clips_come_closer()
    {
        var first = new TrackItem { ClipId = Clip(4).Id, Length = 100 };
        var second = new TrackItem { ClipId = Clip(4).Id, Length = 100, Position = 100 };
        Pictures.Items.Add(first);
        Pictures.Items.Add(second);
        Put(Graphics, new GraphicTrackItem(), 150, 25);
        _editor.AddTransition(second, TransitionKind.Dissolve, 10);
        Assert.Equal("0-100 90-190", Layout(Pictures));
        Assert.Equal("140-165", Layout(Graphics));
        Assert.NotNull(_editor.Remark);
        AssertValid();
    }

    [Fact]
    public void The_first_clip_fades_in()
    {
        var pics = Pics(100);
        _editor.AddTransition(pics[0], TransitionKind.Dissolve, 12);
        Assert.Equal((12, 0), (pics[0].FadeInFrame, pics[0].FadeOutFrame));
    }

    [Fact]
    public void Splitting_keeps_the_pair_of_picture_and_sound()
    {
        var pic = Pics(100)[0];
        (pic.FadeInFrame, pic.FadeOutFrame) = (10, 10);
        var sound = _editor.DetachAudio(pic)!;
        Assert.True(pic.IsMuted);
        Assert.Equal(pic.LinkId, sound.LinkId);

        var right = _editor.Split(40, new[] { pic });
        Assert.Equal(2, right.Count);
        Assert.Equal("0-40 40-100", Layout(Pictures));
        Assert.Single(right.Select(r => r.LinkId).Distinct());
        Assert.NotEqual(pic.LinkId, right[0].LinkId);
        Assert.Equal((10, 0, 0, 10), (pic.FadeInFrame, pic.FadeOutFrame, right[0].FadeInFrame, right[0].FadeOutFrame));
        Assert.Equal(140, right[0].Start);
        Assert.Empty(_editor.Split(40, new[] { pic }));
    }

    [Fact]
    public void Speed_changes_the_length_and_keeps_the_material()
    {
        var pics = Pics(100, 100);
        _editor.SetSpeed(pics[0], 2, ripple: true);
        Assert.Equal("0-50 50-150", Layout(Pictures));
        Assert.Equal(200, pics[0].SourceEnd);
        _editor.SetSpeed(pics[0], 0.5, ripple: true);
        Assert.Equal("0-200 200-300", Layout(Pictures));
        AssertValid();
    }

    [Fact]
    public void A_freeze_frame_holds_the_picture_and_the_clip_goes_on()
    {
        var pics = Pics(100, 100);
        var still = _editor.FreezeFrame(pics[0], 30, 2)!;
        Assert.Equal("0-30 30-80 80-150 150-250", Layout(Pictures));
        Assert.Equal(130, still.SourceFrameAt(60));
        Assert.Equal(130, Pictures.InOrder().ElementAt(2).Start);
    }

    [Fact]
    public void Gaps_close_from_the_left()
    {
        Put(Pictures, new TrackItem(), 20, 30);
        Put(Pictures, new TrackItem(), 100, 50);
        Put(Graphics, new GraphicTrackItem(), 110, 20);
        Assert.Equal(2, _editor.CloseGaps(Pictures));
        Assert.Equal("0-30 30-80", Layout(Pictures));
        Assert.Equal("40-60", Layout(Graphics));
    }

    [Fact]
    public void Silence_can_be_cut_out_of_a_clip()
    {
        var pics = Pics(300, 50);
        int removed = _editor.CutOut(pics[0], new[] { (0, 20), (100, 130), (290, 300) });
        Assert.Equal(60, removed);
        Assert.Equal("0-80 80-240 240-290", Layout(Pictures));
        Assert.Equal(new[] { 120.0, 230.0, 100.0 }, Pictures.InOrder().Select(i => i.Start));
    }

    /// <summary>Hundreds of random operations must never leave an impossible timeline.</summary>
    [Fact]
    public void The_timeline_survives_whatever_is_done_to_it()
    {
        for (int seed = 0; seed < 25; seed++)
        {
            var random = new Random(seed);
            _project.Tracks.ToList().ForEach(t => t.Items.Clear());
            Pics(80, 120, 60, 200, 90, 45);
            Put(Voice, new AudioTrackItem { ClipId = _project.Clips[^1].Id }, 40, 180);
            Put(Music, new AudioTrackItem { ClipId = _project.Clips[^2].Id }, 0, 590);
            for (int step = 0; step < 60; step++)
            {
                var all = _project.AllItems.Where(i => i is MediaTrackItem).ToList();
                if (all.Count == 0)
                    break;
                var item = (MediaTrackItem)all[random.Next(all.Count)];
                var track = _project.TrackOf(item)!;
                int at = random.Next(0, 700), operation = random.Next(11);
                string before = Layout(track);
                switch (operation)
                {
                    case 0: _editor.TrimStart(item, at, random.Next(2) == 0); break;
                    case 1: _editor.TrimEnd(item, at, random.Next(2) == 0); break;
                    case 2: _editor.Split(item.Position + random.Next(item.Length + 1), new[] { item }); break;
                    case 3: _editor.Move(new[] { ((TrackItemBase)item, track, at) }, random.Next(2) == 0); break;
                    case 4: _editor.AddTransition(item, TransitionKind.Dissolve, random.Next(1, 40)); break;
                    case 5: _editor.RemoveTransition(item); break;
                    case 6: _editor.SetSpeed(item, random.NextDouble() * 3 + 0.1, random.Next(2) == 0); break;
                    case 7: if (TimelineEditor.Previous(track, item) is { } left) _editor.Roll(left, item, at); break;
                    case 8: _editor.Insert(Pictures, at, new TrackItem { ClipId = _project.Clips[0].Id, Length = 30 }); break;
                    case 9: _editor.Extract(at, at + random.Next(1, 60)); break;
                    case 10: if (random.Next(3) == 0) _editor.RippleDelete(new[] { item }); else _editor.CloseGaps(Pictures); break;
                }
                try { AssertValid(); }
                catch (Exception ex) { throw new Xunit.Sdk.XunitException($"seed {seed}, step {step}, operation {operation} on {item.Position}-{item.EndPosition} at {at}: {ex.Message}\nbefore: {before}\n{string.Join("\n", _project.Tracks.Select(t => t.Name + ": " + Layout(t)))}"); }
            }
        }
    }
}
