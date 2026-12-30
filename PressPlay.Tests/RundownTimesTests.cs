using PressPlay.Models;

namespace PressPlay.Tests;

public class RundownTimesTests
{
    private static RundownSegment Row(SegmentKind kind, double seconds, int? from = null, int? to = null, bool isFloated = false) => new() { Kind = kind, Title = kind.ToString(), PlannedSeconds = seconds, StartFrame = from, EndFrame = to, IsFloated = isFloated };

    private static Project With(double target, params RundownSegment[] rows)
    {
        var project = new Project { Fps = 25 };
        project.Story.TargetSeconds = target;
        foreach (var row in rows) project.Rundown.Add(row);
        return project;
    }

    [Fact]
    public void What_the_presenter_reads_takes_time_on_air_but_not_in_the_piece()
    {
        var times = RundownTimes.Of(With(0, Row(SegmentKind.Intro, 15), Row(SegmentKind.VoiceOver, 20), Row(SegmentKind.Soundbite, 10)));
        Assert.Equal(new[] { (0.0, 0.0), (0, 15), (20, 35) }, times.Lines.Select(l => (l.Start, l.Airs)));
        Assert.Equal((30.0, 30.0, 0.0), (times.Planned, times.Expected, times.Placed));
        Assert.False(times.Lines[0].IsCounted);
    }

    [Fact]
    public void Blocks_add_up_what_they_hold_and_count_on_their_own()
    {
        var times = RundownTimes.Of(With(0, Row(SegmentKind.Tape, 30), Row(SegmentKind.Block, 0), Row(SegmentKind.Studio, 20), Row(SegmentKind.Tape, 100, isFloated: true), Row(SegmentKind.Tape, 60), Row(SegmentKind.Block, 0), Row(SegmentKind.Studio, 45)));
        Assert.Equal(new[] { 1, 1, 2, 3, 4, 2, 5 }, times.Lines.Select(l => l.Number));
        Assert.Equal((30.0, 80.0), (times.Lines[1].Start, times.Lines[1].Planned));
        Assert.Equal((110.0, 45.0), (times.Lines[5].Start, times.Lines[5].Planned));
        Assert.Equal(155, times.Planned);
        // What was dropped keeps its place in the outline, and no time.
        Assert.Equal((50.0, 50.0), (times.Lines[3].Start, times.Lines[4].Start));
    }

    [Fact]
    public void What_is_on_the_timeline_counts_for_what_it_really_lasts()
    {
        var project = With(60, Row(SegmentKind.VoiceOver, 20, 0, 750), Row(SegmentKind.Soundbite, 10), Row(SegmentKind.VoiceOver, 15, 750, 1000));
        var times = RundownTimes.Of(project);
        Assert.Equal((45.0, 50.0, 40.0), (times.Planned, times.Expected, times.Placed));
        Assert.Equal((-10.0, false, true), (times.Excess, times.IsOver, times.IsUnder));
        Assert.True(times.Lines[0].IsLong);
        Assert.False(times.Lines[2].IsLong);
        project.Story.TargetSeconds = 49;
        Assert.Equal((false, false), (RundownTimes.Of(project).IsOver, RundownTimes.Of(project).IsUnder));
        project.Story.TargetSeconds = 45;
        Assert.True(RundownTimes.Of(project).IsOver);
        project.Story.TargetSeconds = 0;
        Assert.Equal(0, RundownTimes.Of(project).Excess);
    }

    [Fact]
    public void A_text_without_a_length_lasts_what_it_takes_to_read()
    {
        var project = With(0, new RundownSegment { Script = string.Join(' ', Enumerable.Repeat("word", 80)) });
        project.Story.WordsPerMinute = 160;
        Assert.Equal(30, RundownTimes.Of(project).Planned);
    }

    [Fact]
    public void An_empty_outline_has_no_times()
    {
        var times = RundownTimes.Of(With(90));
        Assert.Empty(times.Lines);
        Assert.Equal((0.0, 0.0, -90.0), (times.Planned, times.Expected, times.Excess));
    }

    [Fact]
    public void The_timeline_fills_in_the_cells_that_nobody_has_written()
    {
        var project = new Project { Fps = 25 };
        var market = new ProjectClip(@"C:\media\Market.mp4") { Info = new MediaInfo { Duration = 100, Width = 1920, Height = 1080, Fps = 25 } };
        var rosa = new ProjectClip(@"C:\media\Rosa.mp4") { Speaker = "Rosa Iglesias", Info = market.Info };
        project.Clips.Add(market);
        project.Clips.Add(rosa);
        var graphics = new Track { Name = "Graphics", Type = TimelineTrackType.Video, Role = TrackRole.Graphics };
        var pictures = new Track { Name = "Pictures", Type = TimelineTrackType.Video, Role = TrackRole.Picture };
        project.Tracks.Add(graphics);
        project.Tracks.Add(pictures);
        pictures.Items.Add(new TrackItem { ClipId = market.Id, Position = 0, Length = 100 });
        pictures.Items.Add(new TrackItem { ClipId = rosa.Id, Position = 100, Length = 200 });
        pictures.Items.Add(new TrackItem { ClipId = market.Id, Position = 300, Length = 100 });
        graphics.Items.Add(new GraphicTrackItem { Kind = GraphicKind.LowerThird, Title = "Rosa Iglesias\nfishmonger", Position = 120, Length = 100 });
        graphics.Items.Add(new GraphicTrackItem { Kind = GraphicKind.Logo, Position = 0, Length = 400 });

        // It takes in two frames of the interview, which is not enough to be mentioned.
        var opening = new RundownSegment { StartFrame = 0, EndFrame = 102 };
        var bite = new RundownSegment { Kind = SegmentKind.Soundbite, StartFrame = 100, EndFrame = 300 };
        Assert.Equal(("Market", "", ""), (RundownFacts.PicturesOf(project, opening), RundownFacts.GraphicsOf(project, opening), RundownFacts.SpeakerOf(project, opening)));
        Assert.Equal(("Rosa", "Rosa Iglesias", "Rosa Iglesias"), (RundownFacts.PicturesOf(project, bite), RundownFacts.GraphicsOf(project, bite), RundownFacts.SpeakerOf(project, bite)));

        (bite.Pictures, bite.Graphics, bite.Speaker) = ("Interview", "Name", "Somebody else");
        Assert.Equal(("Interview", "Name", "Somebody else"), (RundownFacts.PicturesOf(project, bite), RundownFacts.GraphicsOf(project, bite), RundownFacts.SpeakerOf(project, bite)));
        Assert.Equal("", RundownFacts.PicturesOf(project, new RundownSegment()));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("Good night.", "Good night.")]
    [InlineData("The council answers next week, they say.", "…next week, they say.")]
    public void The_out_words_are_the_last_of_the_text(string script, string expected) => Assert.Equal(expected, RundownFacts.OutWordsOf(new RundownSegment { Script = script }));

    [Fact]
    public void Templates_bring_their_rows_and_their_length()
    {
        Assert.Equal(StoryTemplates.All.Count, StoryTemplates.All.Select(t => t.Id).Distinct().Count());
        foreach (var template in StoryTemplates.All)
        {
            var (a, b) = (new Project(), new Project());
            template.ApplyTo(a);
            template.ApplyTo(b);
            Assert.Equal(template.Parts.Select(p => (p.Kind, p.Title, p.PlannedSeconds)), a.Rundown.Select(p => (p.Kind, p.Title, p.PlannedSeconds)));
            // Two projects from the same template don't share rows.
            Assert.Empty(a.Rundown.Select(r => r.Id).Intersect(b.Rundown.Select(r => r.Id)));
            var times = RundownTimes.Of(a);
            Assert.False(times.IsOver || times.IsUnder, $"{template.Name}: {times.Planned} s of {times.Target} s");
        }
    }
}
