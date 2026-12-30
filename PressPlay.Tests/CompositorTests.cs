using PressPlay.Effects;
using PressPlay.Models;
using PressPlay.Rendering;
using SkiaSharp;
using System.IO;

namespace PressPlay.Tests;

public unsafe class CompositorTests
{
    private static readonly string Folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PressPlay.Tests.Stills")).FullName;

    /// <summary>A PNG painted by <paramref name="draw"/>.</summary>
    private static ProjectClip Still(string name, int width, int height, Action<SKCanvas> draw)
    {
        var path = Path.Combine(Folder, $"{name}_{Environment.ProcessId}.png");
        using (var surface = SKSurface.Create(new SKImageInfo(width, height)))
        {
            draw(surface.Canvas);
            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
        }
        return new ProjectClip(path) { Id = name, Info = new MediaInfo { IsImage = true, HasVideo = true, Width = width, Height = height, CodedWidth = width, CodedHeight = height, VideoCodec = "png" } };
    }

    private static ProjectClip Flat(string name, SKColor color, int width = 640, int height = 360) => Still(name, width, height, c => c.Clear(color));

    private static Project Empty(int width = 640, int height = 360)
    {
        var p = new Project { Width = width, Height = height, Fps = 25 };
        p.AddTrack(TimelineTrackType.Video, TrackRole.Picture);
        return p;
    }

    private static TrackItem Add(Project project, Track track, ProjectClip clip, int position = 0, int length = 100)
    {
        if (!project.Clips.Contains(clip))
            project.Clips.Add(clip);
        var item = new TrackItem { ClipId = clip.Id, IsImage = true, FileName = clip.FileName, Position = position, Length = length };
        track.Items.Add(item);
        return item;
    }

    private static PixelBuffer Render(Project project, int frame = 0, int width = 0, int height = 0, ReframeMode reframe = ReframeMode.Crop)
    {
        using var source = new FrameSource(64 << 20);
        using var compositor = new Compositor(source);
        return compositor.Render(RenderTimeline.From(project), frame, new RenderOptions { Width = width > 0 ? width : project.Width, Height = height > 0 ? height : project.Height, Reframe = reframe });
    }

    private static (int R, int G, int B) At(PixelBuffer b, double x, double y)
    {
        byte* p = b.Row(Math.Min(b.Height - 1, (int)(y * b.Height))) + Math.Min(b.Width - 1, (int)(x * b.Width)) * 4;
        Assert.Equal(255, p[3]);
        return (p[2], p[1], p[0]);
    }

    private static void Near((int R, int G, int B) expected, (int R, int G, int B) actual, int tolerance = 2) =>
        Assert.True(Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance && Math.Abs(expected.B - actual.B) <= tolerance, $"Expected {expected}, got {actual}");

    [Fact]
    public void Nothing_is_black()
    {
        using var picture = Render(Empty());
        Assert.Equal((0, 0, 0), At(picture, 0.5, 0.5));
    }

    [Fact]
    public void The_top_track_covers_the_ones_below()
    {
        var project = Empty();
        Add(project, project.Tracks[0], Flat("red", SKColors.Red));
        var top = project.AddTrack(TimelineTrackType.Video, TrackRole.Picture);
        Assert.Same(top, project.Tracks[0]);
        var blue = Add(project, top, Flat("blue", SKColors.Blue));
        using (var picture = Render(project))
            Assert.Equal((0, 0, 255), At(picture, 0.5, 0.5));

        blue.Opacity = 0.5;
        using (var picture = Render(project))
            Near((128, 0, 128), At(picture, 0.5, 0.5));

        blue.Opacity = 1;
        blue.IsEnabled = false;
        using (var picture = Render(project))
            Assert.Equal((255, 0, 0), At(picture, 0.5, 0.5));

        blue.IsEnabled = true;
        top.IsHidden = true;
        using (var picture = Render(project))
            Assert.Equal((255, 0, 0), At(picture, 0.5, 0.5));
    }

    [Fact]
    public void Vertical_media_is_never_squashed()
    {
        var project = Empty();
        var item = Add(project, project.Tracks[0], Flat("tall", SKColors.Lime, 360, 640));
        using (var picture = Render(project))
        {
            Assert.Equal((0, 255, 0), At(picture, 0.5, 0.5));
            Assert.Equal((0, 0, 0), At(picture, 0.2, 0.5));
        }
        item.FitMode = FitMode.FitBlur;
        using (var picture = Render(project))
        {
            var side = At(picture, 0.05, 0.5);
            Assert.InRange(side.G, 90, 200);
        }
        item.FitMode = FitMode.Fill;
        using (var picture = Render(project))
            Near((0, 255, 0), At(picture, 0.02, 0.5));
        item.FitMode = FitMode.Stretch;
        using (var picture = Render(project))
            Near((0, 255, 0), At(picture, 0.02, 0.5));
    }

    [Fact]
    public void Position_scale_rotation_and_crop_use_project_pixels()
    {
        var project = Empty();
        var item = Add(project, project.Tracks[0], Flat("white", SKColors.White));
        item.ScaleX = item.ScaleY = 0.5;
        item.TranslateX = 160;
        item.TranslateY = -90;
        foreach (int width in new[] { 640, 320 })
        {
            // The top right quarter, whatever the size of the preview.
            using var picture = Render(project, 0, width, width * 9 / 16);
            Near((255, 255, 255), At(picture, 0.75, 0.25));
            Near((255, 255, 255), At(picture, 0.98, 0.03));
            Near((0, 0, 0), At(picture, 0.45, 0.25));
            Near((0, 0, 0), At(picture, 0.75, 0.55));
        }

        item.TranslateX = item.TranslateY = 0;
        item.Rotation = 90;
        using (var picture = Render(project))
        {
            // 320×180 turned on its side: 180×320.
            Near((255, 255, 255), At(picture, 0.5, 0.1));
            Near((0, 0, 0), At(picture, 0.3, 0.5));
        }

        item.Rotation = 0;
        item.ScaleX = item.ScaleY = 1;
        item.CropLeft = 0.5;
        item.FitMode = FitMode.Stretch;
        item.CropLeft = 0;
        item.CropTop = 0.5;
        item.FitMode = FitMode.Fit;
        using (var picture = Render(project))
        {
            // What is left is 640×180, centred.
            Near((255, 255, 255), At(picture, 0.5, 0.5));
            Near((0, 0, 0), At(picture, 0.5, 0.1));
        }
    }

    [Fact]
    public void Flip_and_crop_take_the_right_side()
    {
        var project = Empty();
        var halves = Still("halves", 640, 360, c => { c.Clear(SKColors.Red); c.DrawRect(320, 0, 320, 360, new SKPaint { Color = SKColors.Blue }); });
        var item = Add(project, project.Tracks[0], halves);
        using (var picture = Render(project))
            Assert.Equal((255, 0, 0), At(picture, 0.2, 0.5));
        item.FlipHorizontal = true;
        using (var picture = Render(project))
            Near((0, 0, 255), At(picture, 0.2, 0.5));
        item.FlipHorizontal = false;
        item.CropLeft = 0.5;
        using (var picture = Render(project))
            Near((0, 0, 255), At(picture, 0.5, 0.5));
    }

    [Fact]
    public void Fades_start_and_end_at_the_edges_of_the_clip()
    {
        var project = Empty();
        var item = Add(project, project.Tracks[0], Flat("grey", new SKColor(200, 200, 200)), 10, 50);
        item.FadeInFrame = 9;
        item.FadeOutFrame = 9;
        int Level(int frame)
        {
            using var picture = Render(project, frame);
            return At(picture, 0.5, 0.5).R;
        }
        Assert.Equal(0, Level(9));
        Assert.InRange(Level(10), 18, 22);
        Assert.InRange(Level(14), 98, 102);
        Assert.Equal(200, Level(19));
        Assert.Equal(200, Level(50));
        Assert.InRange(Level(59), 18, 22);
        Assert.Equal(0, Level(60));

        item.FadeColor = FadeColor.White;
        Assert.InRange(Level(10), 247, 252);
        Assert.Equal(200, Level(30));
    }

    [Fact]
    public void A_dissolve_keeps_the_brightness()
    {
        // The old crossfade faded one clip out and the other in, so the middle dropped to 75 %.
        var project = Empty();
        Add(project, project.Tracks[0], Flat("a", new SKColor(200, 200, 200)), 0, 60);
        var next = Add(project, project.Tracks[0], Flat("b", new SKColor(200, 200, 200)), 40, 60);
        for (int frame = 35; frame < 65; frame += 5)
            using (var picture = Render(project, frame))
                Near((200, 200, 200), At(picture, 0.5, 0.5));

        next.ClipId = Flat("c", new SKColor(0, 100, 0)).Id;
        project.Clips.Add(Flat("c", new SKColor(0, 100, 0)));
        using (var middle = Render(project, 49))
            Near((105, 152, 105), At(middle, 0.5, 0.5), 8);
    }

    [Fact]
    public void Transitions_between_overlapping_clips()
    {
        var project = Empty();
        Add(project, project.Tracks[0], Flat("red", SKColors.Red), 0, 60);
        var next = Add(project, project.Tracks[0], Flat("blue", SKColors.Blue), 40, 60);

        next.Transition = TransitionKind.WhiteFlash;
        using (var picture = Render(project, 49))
            Assert.True(At(picture, 0.5, 0.5).G > 225);
        next.Transition = TransitionKind.DipToBlack;
        using (var picture = Render(project, 49))
            Assert.True(At(picture, 0.5, 0.5).R < 30);
        next.Transition = TransitionKind.Wipe;
        using (var picture = Render(project, 49))
        {
            Near((0, 0, 255), At(picture, 0.2, 0.5));
            Near((255, 0, 0), At(picture, 0.8, 0.5));
        }
        next.Transition = TransitionKind.Push;
        using (var picture = Render(project, 49))
        {
            Near((255, 0, 0), At(picture, 0.2, 0.5));
            Near((0, 0, 255), At(picture, 0.8, 0.5));
        }
        using (var picture = Render(project, 60))
            Assert.Equal((0, 0, 255), At(picture, 0.5, 0.5));
    }

    [Fact]
    public void Blending_uses_the_layer_below()
    {
        var project = Empty();
        Add(project, project.Tracks[0], Flat("mid", new SKColor(200, 100, 50)));
        var top = project.AddTrack(TimelineTrackType.Video, TrackRole.Picture);
        var item = Add(project, top, Flat("half", new SKColor(128, 128, 128)));
        item.BlendMode = BlendMode.Multiply;
        using (var picture = Render(project))
            Near((100, 50, 25), At(picture, 0.5, 0.5));
        item.BlendMode = BlendMode.Screen;
        using (var picture = Render(project))
            Near((228, 178, 153), At(picture, 0.5, 0.5));
        item.BlendMode = BlendMode.Additive;
        using (var picture = Render(project))
            Near((255, 228, 178), At(picture, 0.5, 0.5));
        item.BlendMode = BlendMode.Difference;
        using (var picture = Render(project))
            Near((72, 28, 78), At(picture, 0.5, 0.5));
    }

    [Fact]
    public void Chroma_key_shows_what_is_behind()
    {
        var project = Empty();
        Add(project, project.Tracks[0], Flat("set", new SKColor(30, 60, 160)));
        var top = project.AddTrack(TimelineTrackType.Video, TrackRole.Picture);
        var studio = Still("studio", 640, 360, c => { c.Clear(new SKColor(0, 177, 64)); c.DrawRect(220, 60, 200, 300, new SKPaint { Color = new SKColor(224, 172, 140) }); });
        var item = Add(project, top, studio);
        item.Effects.Add(new ChromaKeyEffect());
        using (var picture = Render(project))
        {
            Near((30, 60, 160), At(picture, 0.1, 0.5));
            Near((224, 172, 140), At(picture, 0.5, 0.6), 3);
        }
        item.Effect<ChromaKeyEffect>()!.IsEnabled = false;
        using (var picture = Render(project))
            Near((0, 177, 64), At(picture, 0.1, 0.5));
    }

    [Fact]
    public void Vertical_export_follows_the_point_of_interest()
    {
        var project = Empty();
        var thirds = Still("thirds", 640, 360, c =>
        {
            c.Clear(SKColors.Red);
            c.DrawRect(213, 0, 214, 360, new SKPaint { Color = SKColors.Lime });
            c.DrawRect(427, 0, 213, 360, new SKPaint { Color = SKColors.Blue });
        });
        var item = Add(project, project.Tracks[0], thirds);
        item.FocusX = 0.85;
        using (var picture = Render(project, 0, 202, 360))
            Near((0, 0, 255), At(picture, 0.5, 0.5));
        item.FocusX = 0.5;
        using (var picture = Render(project, 0, 202, 360))
            Near((0, 255, 0), At(picture, 0.5, 0.5));
        using (var picture = Render(project, 0, 202, 360, ReframeMode.Blur))
        {
            Near((255, 0, 0), At(picture, 0.1, 0.5));
            Assert.NotEqual((0, 0, 0), At(picture, 0.5, 0.05));
        }

        // Phone footage goes back to filling a phone's screen.
        var phone = Add(project, project.Tracks[0], Flat("phone", new SKColor(250, 200, 0), 360, 640), 200, 50);
        using (var picture = Render(project, 210, 202, 360))
        {
            Near((250, 200, 0), At(picture, 0.03, 0.03));
            Near((250, 200, 0), At(picture, 0.97, 0.97));
        }
        phone.ScaleX = phone.ScaleY = 3.17;
        using (var picture = Render(project, 210, 202, 360))
            Near((250, 200, 0), At(picture, 0.5, 0.5));
    }

    [Fact]
    public void Insets_stay_inside_a_vertical_frame()
    {
        var project = Empty();
        Add(project, project.Tracks[0], Flat("back", SKColors.Black));
        var top = project.AddTrack(TimelineTrackType.Video, TrackRole.Picture);
        var inset = Add(project, top, Flat("inset", SKColors.White));
        inset.ScaleX = inset.ScaleY = 0.3;
        inset.TranslateX = 210;
        inset.TranslateY = -110;
        using var picture = Render(project, 0, 202, 360);
        int white = 0;
        for (int x = 0; x < 202; x++)
            if (picture.Row((int)(360 * 0.19))[x * 4] > 200)
                white++;
        // 0.3 · 640 would be 192 px; limited to 92 % of the new width and fully visible.
        Assert.InRange(white, 100, 190);
        Assert.True(picture.Row((int)(360 * 0.19))[201 * 4] < 50);
    }

    [Fact]
    public void Missing_media_is_announced_not_hidden()
    {
        var project = Empty();
        var item = Add(project, project.Tracks[0], new ProjectClip(@"Z:\nothing.mp4") { Status = MediaStatus.Offline, Info = new MediaInfo { HasVideo = true, Width = 640, Height = 360 } });
        item.IsImage = false;
        using var picture = Render(project);
        Assert.True(At(picture, 0.02, 0.05).R > 40);
    }

    [Theory]
    [InlineData(640, 360)]
    [InlineData(360, 640)]
    [InlineData(400, 400)]
    public void Every_graphic_draws_in_every_shape(int width, int height)
    {
        var logo = Flat("logo", SKColors.Orange, 100, 40).FilePath;
        foreach (var kind in Enum.GetValues<GraphicKind>())
            foreach (var style in Enum.GetValues<GraphicStyle>())
                foreach (var animation in Enum.GetValues<GraphicAnimation>())
                {
                    var project = Empty(width, height);
                    var track = project.AddTrack(TimelineTrackType.Video, TrackRole.Graphics);
                    track.Items.Add(new GraphicTrackItem { Kind = kind, Style = style, Animation = animation, Length = 100, ImagePath = logo, Design = kind == GraphicKind.Design ? TitleTemplates.For(new BrandKit(), (double)width / height)[1].Design : null, Title = "Ana García: 42,5 %\nSegundo", Subtitle = "Portavoz del Gobierno", Kicker = "Última hora" });
                    using var source = new FrameSource(64 << 20);
                    using var compositor = new Compositor(source);
                    var timeline = RenderTimeline.From(project);
                    int lit = 0;
                    foreach (int frame in new[] { 0, 3, 50, 99 })
                        using (var picture = compositor.Render(timeline, frame, new RenderOptions { Width = width, Height = height }))
                            if (frame == 50)
                                for (int i = 0; i < width * height; i++)
                                    if ((((uint*)picture.Row(i / width))[i % width] & 0xFFFFFF) != 0)
                                        lit++;
                    Assert.True(lit > 200, $"{kind} {style} {animation} drew {lit} pixels");
                }
    }

    [Fact]
    public void Captions_sit_at_the_bottom_and_wrap()
    {
        var project = Empty();
        var track = project.AddTrack(TimelineTrackType.Caption, TrackRole.Captions);
        track.Items.Add(new CaptionTrackItem { Length = 100, Text = "La presidenta ha anunciado esta mañana un paquete de ayudas para los municipios afectados" });
        project.CaptionStyle.BoxColor = System.Windows.Media.Colors.Red;
        foreach (var style in Enum.GetValues<CaptionBackground>())
        {
            project.CaptionStyle.Background = style;
            using var picture = Render(project, 10);
            int firstRow = 0;
            while (firstRow < 360 && Enumerable.Range(0, 640).All(x => (((uint*)picture.Row(firstRow))[x] & 0xFFFFFF) == 0))
                firstRow++;
            Assert.InRange(firstRow, 250, 320);
        }
        project.CaptionStyle.IsVisible = false;
        using (var picture = Render(project, 10))
            Assert.Equal((0, 0, 0), At(picture, 0.5, 0.88));
    }

    [Theory]
    [InlineData("1.250 €", 0.5, "625 €")]
    [InlineData("42,5 %", 0, "0,0 %")]
    [InlineData("42,5 %", 1, "42,5 %")]
    [InlineData("+3", 1, "+3")]
    [InlineData("1,250,000", 0.1, "125,000")]
    [InlineData("0.75", 1, "0.75")]
    [InlineData("Nadie", 0.5, null)]
    public void Figures_count_up_in_their_own_notation(string text, double amount, string? expected) => Assert.Equal(expected, GraphicsRenderer.CountUp(text, amount));

    [Fact]
    public void Review_copies_carry_a_timecode()
    {
        var project = Empty();
        using var source = new FrameSource(64 << 20);
        using var compositor = new Compositor(source);
        using var picture = compositor.Render(RenderTimeline.From(project), 30, new RenderOptions { Width = 640, Height = 360, BurnIn = "FLOODS" });
        int lit = 0;
        for (int x = 0; x < 640; x++)
            if (picture.Row(20)[x * 4] > 128)
                lit++;
        Assert.True(lit > 10);
    }
}
