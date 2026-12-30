using System.IO;
using System.IO.Compression;
using PressPlay.Common;
using PressPlay.Editing;
using PressPlay.Export;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Playback;
using PressPlay.Serialization;

namespace PressPlay.Tests;

/// <summary>The open project: what is a step, what is saved and what isn't.</summary>
public sealed class SessionTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static void With(Func<EditorSession, Task> test) => Sta.Run(async () =>
    {
        using var session = new EditorSession(new AppSettings { Autosave = false });
        session.New(session.CreateDefault());
        await test(session);
    });

    private static void With(Action<EditorSession> test) => With(session =>
    {
        test(session);
        return Task.CompletedTask;
    });

    [Fact]
    public void It_knows_what_is_not_saved_through_new_open_save_and_undo() => With(session =>
    {
        Assert.False(session.IsModified);
        session.Project.Markers.Add(new Marker { Frame = 10 });
        Assert.True(session.Commit("Marker"));
        Assert.False(session.Commit("Nothing"));
        Assert.True(session.IsModified);

        var file = _folder["Market ñ.ppproj"];
        session.Save(file);
        Assert.Equal((false, "Market ñ"), (session.IsModified, session.Title));
        session.UndoStep();
        Assert.True(session.IsModified);
        session.RedoStep();
        Assert.False(session.IsModified);

        session.New(session.CreateDefault());
        Assert.Equal((false, (string?)null, 0), (session.IsModified, session.FilePath, session.Project.Markers.Count));
        session.Project.Markers.Add(new Marker());
        session.Commit("Marker");
        Assert.True(session.IsModified);

        session.Open(file);
        Assert.Equal((false, file, 10), (session.IsModified, session.FilePath, session.Project.Markers.Single().Frame));
        session.Project.Markers.Clear();
        session.Commit("Clear");
        Assert.True(session.IsModified);
        Assert.Equal("Market ñ", RecentProjects.Load()[0].Name);
        Assert.NotEmpty(new AutosaveStore(AppPaths.Autosave).Versions(session.Project.Id));
    });

    [Fact]
    public void Typing_is_one_step_for_each_field() => With(session =>
    {
        foreach (var text in new[] { "M", "Ma", "Market" })
        {
            session.Project.Story.Headline = text;
            session.CommitSoon("Headline");
        }
        // What a text box does when it is left.
        session.FinishTyping();
        session.Project.Story.Slug = "MARKET";
        session.CommitSoon("Slug");
        session.UndoStep();
        Assert.Equal(("Market", ""), (session.Project.Story.Headline, session.Project.Story.Slug));
        session.UndoStep();
        Assert.Equal("", session.Project.Story.Headline);
        Assert.False(session.IsModified);
    });

    [Fact]
    public void Typing_ends_by_itself_after_a_pause() => With(async session =>
    {
        session.Project.Story.Headline = "Market";
        session.CommitSoon("Headline");
        Assert.False(session.IsModified);
        await Sta.Until(() => session.IsModified, "the end of the typing", 5);
    });

    [Fact]
    public void Work_can_be_recovered_after_a_crash_and_is_forgotten_when_it_is_discarded() => With(session =>
    {
        var store = new AutosaveStore(AppPaths.Autosave);
        var id = session.Project.Id;
        session.EmergencySave();
        Assert.DoesNotContain(store.FindRecoverable(), r => r.ProjectId == id);

        session.Project.Story.Headline = "Not saved";
        session.Commit("Headline");
        session.EmergencySave();
        var left = store.FindRecoverable().Single(r => r.ProjectId == id);
        session.OpenCopy(left.File, _folder["Original.ppproj"], "Original");
        Assert.Equal(("Not saved", true, _folder["Original.ppproj"]), (session.Project.Story.Headline, session.IsModified, session.FilePath));
        session.DiscardRecovery();
        Assert.DoesNotContain(store.FindRecoverable(), r => r.ProjectId == id);
    });

    [Fact]
    public void What_is_linked_is_selected_together_and_undo_does_not_leave_ghosts() => With(session =>
    {
        var clip = new ProjectClip(@"C:\media\a.mp4") { Info = new MediaInfo { Duration = 20, HasVideo = true, HasAudio = true, Width = 1920, Height = 1080, Fps = 25 } };
        session.Project.Clips.Add(clip);
        var link = Guid.NewGuid();
        var picture = new TrackItem { ClipId = clip.Id, Length = 50, LinkId = link };
        var sound = new AudioTrackItem { ClipId = clip.Id, Length = 50, LinkId = link };
        session.Project.Tracks[1].Items.Add(picture);
        session.Project.Tracks[2].Items.Add(sound);
        session.Commit("Clips");
        session.Select(picture);
        Assert.Equal((2, picture), (session.Selection.Count, session.Primary));
        session.Select(sound, withLinked: false);
        Assert.Equal(new TrackItemBase[] { sound }, session.Selection);
        session.Toggle(picture);
        Assert.Equal(2, session.Selection.Count);

        session.UndoStep();
        Assert.Null(session.Primary);
        Assert.Empty(session.Project.AllItems);
        session.RedoStep();
        Assert.Equal(2, session.Project.AllItems.Count());
    });

    [Fact]
    public void The_row_being_written_is_still_the_same_after_undoing() => With(session =>
    {
        var row = new RundownSegment { Title = "Opening" };
        session.Project.Rundown.Add(row);
        session.Commit("Row");
        session.CurrentPart = row;
        row.Title = "Other";
        session.Commit("Title");
        session.Project.Rundown.Clear();
        session.Commit("Clear");
        session.UndoStep();
        Assert.Equal(row.Id, session.CurrentPart?.Id);
        Assert.Contains(session.CurrentPart, session.Project.Rundown);
    });

    [FfmpegFact]
    public void Seeing_a_file_and_taking_a_picture_of_the_story() => With(async session =>
    {
        var clip = session.Library.Add(new[] { TestMedia.TwoColors() }).Single();
        Assert.True(await session.Library.WhenReadyAsync(clip));
        session.Project.Tracks[1].Items.Add(session.Editor.Create(clip));
        session.Project.Tracks[0].Items.Add(new GraphicTrackItem { Kind = GraphicKind.Title, Title = "Covers it", Length = 50 });
        session.Commit("Clip");
        session.Refresh();
        session.OpenSource(clip, 1);
        Assert.Equal((clip, 25, 50), (session.SourceClip, session.Source.Position, session.Source.Timeline!.Duration));
        session.CloseSource();
        Assert.Null(session.SourceClip);

        session.Programme.Seek(30);
        var whole = await session.GrabAsync(source: false);
        Assert.Equal((1920, 1080), (whole!.PixelWidth, whole.PixelHeight));
        var small = await session.GrabAsync(source: false, 480, session.Project.Tracks[0].Items[0]);
        Assert.Equal((480, 270), (small!.PixelWidth, small.PixelHeight));
        var pixels = new byte[480 * 270 * 4];
        small.CopyPixels(pixels, 480 * 4, 0);
        // Red on the left, blue on the right: the title isn't in it.
        Assert.True(pixels[(135 * 480 + 60) * 4 + 2] > 180 && pixels[(135 * 480 + 420) * 4] > 170);
    });

    // ── Handing it over ─────────────────────────────────────────────────────

    private Project Story(out string logo)
    {
        string Put(string name, string source)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_folder[name])!);
            File.Copy(source, _folder[name]);
            return _folder[name];
        }
        var project = Project.CreateDefault();
        project.Name = "Market";
        logo = _folder["brand/logo ñ.svg"];
        Directory.CreateDirectory(_folder["brand"]);
        File.WriteAllText(logo, "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 10 10'><rect width='10' height='10'/></svg>");
        project.Brand.LogoPath = logo;
        int at = 0;
        foreach (var file in new[] { Put("camera 1/C0001.mp4", TestMedia.TwoColors()), Put("camera 2/C0001.mp4", TestMedia.Counter("25")) })
        {
            var clip = TestMedia.Clip(file);
            project.Clips.Add(clip);
            project.Tracks[1].Items.Add(new TrackItem { ClipId = clip.Id, Position = at, Length = 40 });
            at += 40;
        }
        project.Clips.Add(TestMedia.Clip(Put("unused.wav", TestMedia.StereoTone())));
        project.Clips.Add(new ProjectClip(_folder["gone.mp4"]));
        project.Tracks[1].Items.Add(new TrackItem { ClipId = project.Clips[^1].Id, Position = at, Length = 10 });
        project.Tracks[0].Items.Add(new GraphicTrackItem { Kind = GraphicKind.Design, Length = 40, Design = new TitleDesign { Layers = { new TitleLayer { Kind = TitleLayerKind.Image, ImagePath = logo } } } });
        project.Rundown.Add(new RundownSegment { Title = "Opening", Script = "Hello." });
        return project;
    }

    [FfmpegTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_package_opens_anywhere_with_everything_in_it(bool isZip)
    {
        var project = Story(out _);
        var before = ProjectJson.ToBytes(project);
        var result = await ProjectPackage.WriteAsync(project, new Dictionary<string, byte[]>(), new PackageOptions { Folder = _folder["out"], Name = "Market", IsZip = isZip });
        Assert.Equal(before, ProjectJson.ToBytes(project));
        Assert.EndsWith("gone.mp4", Assert.Single(result.Missing));

        // The originals disappear.
        foreach (var name in new[] { "camera 1", "camera 2", "brand" }) Directory.Delete(_folder[name], true);
        var folder = result.Path;
        if (isZip)
        {
            ZipFile.ExtractToDirectory(result.Path, _folder["unzipped"]);
            folder = _folder["unzipped/Market"];
        }
        Assert.Equal(new[] { "Market.ppproj", "Outline.pdf", "Outline.xlsx" }, new DirectoryInfo(folder).GetFiles().Select(f => f.Name).Order());
        var back = ProjectSerializer.Load(Path.Combine(folder, "Market.ppproj")).Project;
        Assert.Equal(new[] { "C0001.mp4", "C0001 2.mp4", "gone.mp4" }, back.Clips.Select(c => c.FileName));
        Assert.Equal(new[] { false, false, true }, back.Clips.Select(c => c.IsOffline));
        Assert.Equal((1, 0.0), (back.Clips.Count(c => c.Info.Width == 320), back.Tracks[1].Items.Min(i => i.Position)));
        Assert.True(File.Exists(back.Brand.LogoPath));
        Assert.Equal(back.Brand.LogoPath, back.Tracks[0].Items.OfType<GraphicTrackItem>().Single().ImagePaths.Single());
        Assert.NotEqual(project.Id, back.Id);
    }

    [FfmpegFact]
    public async Task Stopping_a_package_leaves_nothing_and_a_second_one_has_another_name()
    {
        var project = Story(out _);
        var options = new PackageOptions { Folder = _folder["out"], Name = "Market", WithRundown = false, OnlyUsed = false };
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProjectPackage.WriteAsync(project, new Dictionary<string, byte[]>(), options, cancel: stop.Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder["out"]));
        await ProjectPackage.WriteAsync(project, new Dictionary<string, byte[]>(), options);
        var second = await ProjectPackage.WriteAsync(project, new Dictionary<string, byte[]>(), options);
        Assert.Equal("Market 2", Path.GetFileName(second.Path));
        Assert.True(File.Exists(Path.Combine(second.Path, "Media", "unused.wav")));
    }

    // ── Exporting in the background ─────────────────────────────────────────

    private static ExportJob Job(string file, string codec = "mpeg4")
    {
        var clip = TestMedia.Clip(TestMedia.Counter("25"));
        var project = new Project { Fps = 25, Width = 320, Height = 180 };
        project.Clips.Add(clip);
        project.AddTrack(TimelineTrackType.Video, TrackRole.Picture).Items.Add(new TrackItem { ClipId = clip.Id, Length = 100 });
        var delivery = new Delivery { Id = "t", Name = "T", Codec = codec, Encoder = codec, Sound = SoundVersion.None };
        return new ExportJob(new ExportRequest { Project = project, From = 0, To = 100, Encoder = "auto", Targets = new List<ExportTarget> { new(delivery, file) } });
    }

    [FfmpegFact]
    public void An_export_says_how_it_ended() => Sta.Run(async () =>
    {
        using var sound = new Audio.PcmStore();
        var good = Job(_folder["good.mp4"]);
        ExportJob? told = null;
        good.Ended += job => told = job;
        await good.RunAsync(new Exporter(sound));
        Assert.Equal((ExportState.Done, 1.0, ""), (good.State, good.Fraction, good.Error));
        Assert.Same(good, told);
        Assert.True(File.Exists(_folder["good.mp4"]));

        var bad = Job(_folder["bad.mp4"], "not_a_codec");
        await bad.RunAsync(new Exporter(sound));
        Assert.Equal(ExportState.Failed, bad.State);
        Assert.NotEqual("", bad.Error);
        Assert.NotEqual("", bad.ErrorLog);

        var stopped = Job(_folder["stopped.mp4"]);
        stopped.Cancel();
        await stopped.RunAsync(new Exporter(sound));
        Assert.Equal((ExportState.Cancelled, "Stopping"), (stopped.State, stopped.Stage));
        Assert.Equal(new[] { "good.mp4" }, Directory.EnumerateFiles(_folder.Path).Select(Path.GetFileName));
    });
}
