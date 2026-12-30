using PressPlay.Common;
using PressPlay.Editing;
using PressPlay.Effects;
using PressPlay.Models;
using PressPlay.Views.Panels;

namespace PressPlay.Tests;

/// <summary>What the program does on its own: changing the format, writing credits and names, checking a piece.</summary>
public class EditingHelpersTests
{
    private readonly Project _project = Project.CreateDefault();
    private readonly TimelineEditor _editor;
    private readonly AppSettings _settings = new();
    private static readonly DateTime Today = new(2026, 5, 4, 12, 0, 0);

    public EditingHelpersTests() => _editor = new TimelineEditor(_project);

    private ProjectClip Clip(string name, bool sound = false)
    {
        var clip = new ProjectClip($@"C:\media\{name}.mp4") { Rights = RightsStatus.Own, Info = new MediaInfo { Duration = 60, HasVideo = true, HasAudio = sound, Width = 1920, Height = 1080, Fps = 25 } };
        _project.Clips.Add(clip);
        return clip;
    }

    private TrackItem Show(ProjectClip clip, int from, int length, double start = 0)
    {
        var item = new TrackItem { ClipId = clip.Id, Position = from, Length = length, Start = start };
        _project.Tracks[1].Items.Add(item);
        return item;
    }

    private GraphicTrackItem Write(GraphicKind kind, string title, int from, int length)
    {
        var item = new GraphicTrackItem { Kind = kind, Title = title, Position = from, Length = length };
        _project.Tracks[0].Items.Add(item);
        return item;
    }

    private List<Finding> Check() => Preflight.Check(_editor, _settings, Today);

    // ── Format ──────────────────────────────────────────────────────────────

    [Fact]
    public void Another_frame_rate_keeps_every_moment_and_every_join()
    {
        var clip = Clip("a");
        var one = Show(clip, 0, 33, 10);
        var two = Show(clip, 33, 67, 50);
        (one.FadeInFrame, one.FadeOutFrame) = (5, 5);
        one.Keyframes["Opacity"] = new KeyframeCurve();
        one.Keyframes["Opacity"].Set(20, 0.5);
        two.Effects.Add(new IdentityMaskEffect { Track = new() { new(50, 0.1, 0.1, 0.2, 0.2), new(51, 0.2, 0.1, 0.2, 0.2) } });
        _project.Markers.Add(new Marker { Frame = 50 });
        _project.Rundown.Add(new RundownSegment { StartFrame = 33, EndFrame = 100 });
        (_project.MarkIn, _project.MarkOut, _project.Playhead) = (25, 75, 50);

        ProjectFormat.Change(_project, 50, 1920, 1080);
        Assert.Equal((0, 66, 20.0), (one.Position, one.Length, one.Start));
        Assert.Equal((66, 134, 100.0), (two.Position, two.Length, two.Start));
        Assert.Equal((10, 10), (one.FadeInFrame, one.FadeOutFrame));
        Assert.Equal(40, Assert.Single(one.Keyframes["Opacity"].Keys).Frame);
        Assert.Equal(new[] { 100, 102 }, two.Effects.OfType<IdentityMaskEffect>().Single().Track.Select(s => s.Frame));
        Assert.Equal((100, 66, 200), (_project.Markers[0].Frame, _project.Rundown[0].StartFrame, _project.Rundown[0].EndFrame));
        Assert.Equal((50, 150, 100, 50.0), (_project.MarkIn, _project.MarkOut, _project.Playhead, _project.Fps));

        // To a rate that isn't a multiple they still touch.
        ProjectFormat.Change(_project, 29.97, 1920, 1080);
        Assert.Equal(one.EndPosition, two.Position);
        Assert.Equal(4, FrameRates.ToSeconds(two.EndPosition, 29.97), 1);
    }

    [Fact]
    public void Another_size_moves_things_in_proportion()
    {
        var item = Show(Clip("a"), 0, 100);
        (item.TranslateX, item.TranslateY) = (192, -108);
        item.Keyframes["TranslateX"] = new KeyframeCurve();
        item.Keyframes["TranslateX"].Set(0, 960);
        ProjectFormat.Change(_project, 25, 1080, 1920);
        Assert.Equal((108, -192), (item.TranslateX, item.TranslateY));
        Assert.Equal(540, item.Keyframes["TranslateX"].Keys[0].Value);
        Assert.Equal((1080, 1920, 100), (_project.Width, _project.Height, item.Length));
    }

    // ── Graphics that write themselves ──────────────────────────────────────

    [Fact]
    public void Credits_go_once_over_the_shots_that_need_them()
    {
        ProjectClip agency = Clip("agency"), other = Clip("other"), own = Clip("own");
        (agency.CreditText, other.CreditText) = ("Reuters", "City archive");
        Show(agency, 0, 50);
        Show(agency, 50, 50, 500);
        Show(own, 100, 50);
        Show(other, 150, 50);
        Show(agency, 200, 50);
        Assert.Equal(new[] { (0, 100, "Reuters"), (150, 200, "City archive"), (200, 250, "Reuters") }, AutoGraphics.MissingCredits(_project));
        Assert.Equal(3, AutoGraphics.AddCredits(_editor, _settings));
        Assert.Empty(AutoGraphics.MissingCredits(_project));
        Assert.Equal(0, AutoGraphics.AddCredits(_editor, _settings));
        Assert.Equal(new[] { (0, 100, "Reuters"), (150, 50, "City archive"), (200, 50, "Reuters") }, _project.AllItems.OfType<GraphicTrackItem>().OrderBy(g => g.Position).Select(g => (g.Position, g.Length, g.Title)));
    }

    [Fact]
    public void Each_person_is_named_the_first_time_they_speak()
    {
        ProjectClip rosa = Clip("rosa"), mayor = Clip("mayor");
        (rosa.Speaker, rosa.SpeakerRole, mayor.Speaker) = ("Rosa Iglesias", "Fishmonger", "Pedro Gil");
        Show(rosa, 0, 200);
        Show(mayor, 200, 200);
        Show(rosa, 400, 200, 300);
        Write(GraphicKind.LowerThird, "PEDRO GIL", 220, 100);
        var missing = Assert.Single(AutoGraphics.MissingNames(_project));
        Assert.Equal((0, rosa), missing);

        var graphic = GraphicFactory.Create(GraphicKind.LowerThird, _project, _settings, rosa);
        Assert.Equal(("Rosa Iglesias", "Fishmonger", 125), (graphic.Title, graphic.Subtitle, graphic.Length));
    }

    // ── Looks ───────────────────────────────────────────────────────────────

    [Fact]
    public void One_look_takes_the_place_of_another()
    {
        var item = Show(Clip("a"), 0, 100);
        item.Effects.Add(new ChromaKeyEffect());
        foreach (var look in ColorLook.All)
        {
            look.ApplyTo(item);
            Assert.Equal(new[] { look.Name }, ColorLook.All.Where(l => l.IsOn(item)).Select(l => l.Name));
            Assert.Equal(look == ColorLook.All[0] ? 1 : 2, item.Effects.Count);
        }
        ColorLook.All[0].ApplyTo(item);
        Assert.IsType<ChromaKeyEffect>(Assert.Single(item.Effects));
    }

    // ── The check before airing ─────────────────────────────────────────────

    [Fact]
    public void A_clean_piece_has_nothing_to_say()
    {
        Assert.Empty(Check());
        Show(Clip("a"), 0, 500);
        Assert.Empty(Check());
    }

    [Fact]
    public void Permissions_and_embargoes()
    {
        ProjectClip a = Clip("a"), b = Clip("b"), c = Clip("c"), d = Clip("d"), e = Clip("e");
        (a.Rights, b.Rights, c.Rights, d.Rights, e.Rights) = (RightsStatus.Restricted, RightsStatus.Embargoed, RightsStatus.Embargoed, RightsStatus.Pending, RightsStatus.Unknown);
        (b.EmbargoUntil, c.EmbargoUntil) = (Today.AddHours(3), Today.AddHours(-1));
        foreach (var (clip, i) in new[] { a, b, c, d, e }.Select((x, i) => (x, i)))
            Show(clip, i * 100, 100);
        var found = Check();
        Assert.Equal(new[] { (Severity.Blocker, a), (Severity.Blocker, b), (Severity.Warning, d), (Severity.Note, e) }, found.Select(f => (f.Severity, f.Clip!)));

        // It airs later, when the embargo is over.
        _project.Story.AirDate = Today.AddDays(1);
        Assert.DoesNotContain(Check(), f => f.Clip == b);

        found.Single(f => f.Severity == Severity.Note).Fix!();
        Assert.Equal(RightsStatus.Own, e.Rights);
    }

    [Fact]
    public void A_protected_source_needs_a_mask_and_another_voice()
    {
        var clip = Clip("witness", sound: true);
        (clip.IsSensitive, clip.Speaker) = (true, "Witness");
        var item = Show(clip, 0, 300);
        Write(GraphicKind.LowerThird, "Witness", 25, 150);
        Assert.Contains(Check(), f => f is { Severity: Severity.Blocker, Title: "Identity exposed" });

        var mask = new IdentityMaskEffect();
        item.Effects.Add(mask);
        Assert.DoesNotContain(Check(), f => f.Severity == Severity.Blocker);

        // The face is only followed half of the way.
        mask.Track = Enumerable.Range(0, 150).Select(f => new MaskSample(f, 0.4, 0.4, 0.2, 0.2)).ToList();
        Assert.Contains(Check(), f => f.Title == "Mask stops tracking");
        mask.Track = Enumerable.Range(0, 300).Select(f => new MaskSample(f, 0.4, 0.4, 0.2, 0.2)).ToList();
        Assert.DoesNotContain(Check(), f => f.Title == "Mask stops tracking");

        Check().Single(f => f.Title == "Voice exposed").Fix!();
        Assert.True(item.DisguiseVoice);
        Assert.Empty(Check());
    }

    [Fact]
    public void Texts_that_nobody_wrote_or_nobody_can_read()
    {
        Show(Clip("a"), 0, 1000);
        var name = Write(GraphicKind.LowerThird, "Name Surname", 0, 100);
        Assert.Contains(Check(), f => f.Severity == Severity.Blocker && f.Item == name);
        name.Title = "Rosa Iglesias";
        Assert.Empty(Check());

        var quote = Write(GraphicKind.Quote, "Ninety years after it opened its doors the market closes and nobody knows what will become of us", 200, 50);
        var slow = Assert.Single(Check());
        Assert.StartsWith("Too short to read", slow.Title);
        slow.Fix!();
        Assert.True(quote.Length > 150);
        Assert.Empty(Check());
    }

    [Fact]
    public void The_same_name_written_in_two_ways()
    {
        Show(Clip("a"), 0, 1000);
        Write(GraphicKind.LowerThird, "José Martínez", 0, 100);
        _project.Rundown.Add(new RundownSegment { Kind = SegmentKind.Soundbite, Speaker = "Jose Martinez" });
        Assert.Contains("José Martínez", Assert.Single(Check()).Title);
        Assert.True(Preflight.IsSuspicious("Rosa Iglesias", "Rosa Iglesia"));
        Assert.True(Preflight.IsSuspicious("Ana Ruiz", "Ana Ruis"));
        Assert.False(Preflight.IsSuspicious("Ana Ruiz", "Ana Díaz"));
        Assert.False(Preflight.IsSuspicious("Pedro Gil", "Rosa Iglesias"));
    }

    [Fact]
    public void Holes_flashes_and_missing_files()
    {
        ProjectClip a = Clip("a"), b = Clip("b");
        Show(a, 50, 100);
        Show(b, 150, 2);
        Show(a, 200, 100, 300);
        Assert.Equal(new[] { (0, 50), (152, 200) }, Preflight.Holes(_project));
        Assert.Equal(new[] { "Black at the start", "Flash frame", "Black gap" }, Check().Select(f => f.Title));
        b.Status = MediaStatus.Offline;
        Assert.Contains(Check(), f => f.Severity == Severity.Blocker && f.Clip == b);

        // A title on the whole screen is a picture too.
        Write(GraphicKind.Title, "The market", 0, 50);
        Assert.Equal(new[] { (152, 200) }, Preflight.Holes(_project));
    }

    [Fact]
    public void Facts_to_verify_length_and_jump_cuts()
    {
        var clip = Clip("a");
        Show(clip, 0, 100);
        Show(clip, 100, 150, 400);
        _project.Markers.Add(new Marker { Kind = MarkerKind.FactCheck, Frame = 30, Text = "90 years?" });
        _project.Story.TargetSeconds = 5;
        var found = Check();
        Assert.Equal(new[] { "Fact not verified", "0:05 over", "Jump cut" }, found.Select(f => f.Title));
        foreach (var finding in found) finding.Fix?.Invoke();
        Assert.Equal(new[] { "0:05 over" }, Check().Select(f => f.Title));
    }

    // ── Markers ─────────────────────────────────────────────────────────────

    [Fact]
    public void Chapters_start_at_zero()
    {
        Assert.Equal("", MarkersPanel.ChaptersOf(_project));
        _project.Story.Headline = "The market closes";
        _project.Markers.Add(new Marker { Kind = MarkerKind.Chapter, Frame = 2250 });
        _project.Markers.Add(new Marker { Kind = MarkerKind.Chapter, Frame = 750, Text = "Rosa" });
        _project.Markers.Add(new Marker { Kind = MarkerKind.Note, Frame = 800, Text = "Louder" });
        Assert.Equal(new[] { "0:00 The market closes", "0:30 Rosa", "1:30 Chapter 2" }, MarkersPanel.ChaptersOf(_project).Split(Environment.NewLine));
    }
}
