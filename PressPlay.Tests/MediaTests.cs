using System.IO;
using System.Windows.Media.Imaging;
using PressPlay.Audio;
using PressPlay.Common;
using PressPlay.Effects;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Tests;

public sealed class MediaTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();
    private readonly PcmStore _sound = new();
    private readonly ThumbnailService _thumbnails = new();
    private readonly ProxyService _proxies = new();
    private readonly FrameSource _frames = new(64L << 20);

    public void Dispose()
    {
        _thumbnails.Dispose();
        _proxies.Dispose();
        _sound.Dispose();
        _frames.Dispose();
        _folder.Dispose();
    }

    private MediaLibrary Library(Project project)
    {
        var library = new MediaLibrary(new AppSettings(), _sound, _thumbnails, _proxies, _frames);
        library.Attach(project);
        return library;
    }

    private string Put(string name, string source)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_folder[name])!);
        File.Copy(source, _folder[name]);
        return _folder[name];
    }

    // ── Pictures of the files ───────────────────────────────────────────────

    [FfmpegFact]
    public async Task The_picture_of_a_file_is_not_its_black_start()
    {
        var clip = TestMedia.Clip(TestMedia.Make("late.mp4", "-f lavfi -i color=black:s=320x180:r=25:d=3 -f lavfi -i testsrc=s=320x180:r=25:d=7 -filter_complex [0][1]concat,format=yuv420p -c:v libx264 -preset ultrafast"));
        var poster = await _thumbnails.PosterAsync(clip.FilePath, clip.Info);
        Assert.Equal((320, 180), (poster!.PixelWidth, poster.PixelHeight));
        Assert.True(Brightness(poster) > 40);
        var back = ThumbnailService.FromJpeg(ThumbnailService.ToJpeg(poster))!;
        Assert.Equal(Brightness(poster), Brightness(back), 4.0);
        Assert.Null(ThumbnailService.FromJpeg(new byte[] { 1, 2, 3 }));

        static double Brightness(BitmapSource picture)
        {
            var gray = new FormatConvertedBitmap(picture, System.Windows.Media.PixelFormats.Gray8, null, 0);
            var pixels = new byte[gray.PixelWidth * gray.PixelHeight];
            gray.CopyPixels(pixels, gray.PixelWidth, 0);
            return pixels.Average(p => p);
        }
    }

    [FfmpegTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_light_copy_shows_the_same_at_the_same_moments(bool isRotated)
    {
        var clip = TestMedia.Clip(isRotated ? TestMedia.Rotated() : TestMedia.Make("large.mp4", "-f lavfi -i testsrc2=s=1920x1080:r=30000/1001 -frames:v 75 -vf scale=out_color_matrix=bt709:out_range=tv,format=yuv420p -colorspace bt709 -c:v libx264 -preset ultrafast -g 75"));
        var path = await _proxies.GetAsync(clip.FilePath, clip.Info);
        Assert.Equal(path, ProxyService.Existing(clip.FilePath));
        var copy = await MediaProbe.ProbeAsync(path!);
        Assert.Equal(isRotated ? (360, 640) : (960, 540), (copy.Width, copy.Height));
        // The last picture has no length of its own.
        Assert.Equal(clip.Info.Duration, copy.Duration, 0.06);

        using var original = new VideoReader(clip.FilePath, clip.Info);
        using var light = new VideoReader(path!, copy);
        foreach (double at in new[] { 0.0, 1, 1.7 })
        {
            using var a = FrameConverter.Convert(original.Read(at)!, clip.Info, 180, 180);
            using var b = FrameConverter.Convert(light.Read(at)!, copy, 180, 180);
            Assert.True(Difference(a, b) < 6, $"{Difference(a, b):0.0} at {at} s");
        }

        static unsafe double Difference(PixelBuffer a, PixelBuffer b)
        {
            long sum = 0;
            for (int y = 0; y < a.Height; y++)
                for (int x = 0; x < a.Width * 4; x++)
                    sum += Math.Abs(a.Row(y)[x] - b.Row(y)[x]);
            return sum / (a.Width * a.Height * 3.0);
        }
    }

    // ── The media of a project ──────────────────────────────────────────────

    [FfmpegFact]
    public void Folders_are_looked_into_and_nothing_comes_in_twice() => Sta.Run(async () =>
    {
        string one = Put("day/one.mp4", TestMedia.TwoColors()), two = Put("day/interviews/two.wav", TestMedia.StereoTone());
        File.WriteAllText(_folder["day/notes.docx"], "x");
        File.WriteAllText(_folder["day/broken.mp4"], "this is not a video");
        var project = Project.CreateDefault();
        var library = Library(project);
        var clips = library.Add(new[] { _folder["day"] });
        Assert.Equal(3, project.Clips.Count);
        Assert.Equal(new[] { clips.Single(c => c.FilePath == one) }, library.Add(new[] { one.ToUpperInvariant() }));
        Assert.Equal(3, project.Clips.Count);

        Assert.True(await library.WhenReadyAsync(clips.Single(c => c.FilePath == one)));
        Assert.True(await library.WhenReadyAsync(clips.Single(c => c.FilePath == two)));
        var broken = clips.Single(c => c.FileName == "broken.mp4");
        Assert.False(await library.WhenReadyAsync(broken));
        Assert.Equal(MediaStatus.Failed, broken.Status);
        await Sta.Until(() => library.Posters.Count == 1, "the picture of the video");
    });

    [FfmpegFact]
    public void Files_that_go_and_come_back() => Sta.Run(async () =>
    {
        var file = Put("a/one.mp4", TestMedia.TwoColors());
        var other = Put("a/sound/two.wav", TestMedia.StereoTone());
        var project = Project.CreateDefault();
        var library = Library(project);
        var clips = library.Add(new[] { file, other });
        foreach (var clip in clips) Assert.True(await library.WhenReadyAsync(clip));
        await Sta.Until(() => library.Posters.Count == 1, "the picture of the video");
        int changes = 0;
        library.Changed += _ => changes++;
        await library.CheckAsync();
        Assert.Equal(0, changes);

        Directory.Move(_folder["a"], _folder["b"]);
        await library.CheckAsync();
        Assert.Equal((2, true, true), (changes, clips[0].IsOffline, clips[1].IsOffline));

        // Finding one of them is enough.
        Assert.Equal(2, library.Relink(clips[0], _folder["b/one.mp4"]));
        foreach (var clip in clips) Assert.True(await library.WhenReadyAsync(clip));
        Assert.Equal(_folder["b/sound/two.wav"], Path.GetFullPath(clips[1].FilePath));

        // Another version of the file with the same name.
        await Sta.Until(() => clips[0].Thumbnail is not null, "the picture");
        File.Copy(TestMedia.Counter("25"), _folder["b/one.mp4"], overwrite: true);
        File.SetLastWriteTimeUtc(_folder["b/one.mp4"], DateTime.UtcNow.AddMinutes(5));
        await library.CheckAsync();
        await library.WhenReadyAsync(clips[0]);
        Assert.Equal((320, 4.0), (clips[0].Info.Width, clips[0].Info.Duration));
    });

    [Fact]
    public void Removing_a_file_only_takes_away_its_own_uses()
    {
        var project = Project.CreateDefault();
        ProjectClip a = new(@"C:\media\a.mp4"), b = new(@"C:\media\b.mp4");
        project.Clips.Add(a);
        project.Clips.Add(b);
        foreach (var clip in new[] { a, b, a })
            project.Tracks[1].Items.Add(new TrackItem { ClipId = clip.Id, Length = 10, Position = project.Tracks[1].Items.Count * 10 });
        project.Tracks[0].Items.Add(new GraphicTrackItem { Length = 5 });
        var library = Library(project);
        library.CountUses();
        Assert.Equal((2, 1), (a.UseCount, b.UseCount));
        library.Remove(a);
        Assert.Equal(new[] { b }, project.Clips);
        Assert.Equal(2, project.AllItems.Count());
    }

    // ── Where files come from ───────────────────────────────────────────────

    private static readonly DateTime Now = new(2026, 5, 4, 12, 0, 0, DateTimeKind.Utc);

    private static string[] Signs(MediaInfo info) => Verification.SignsOf(info, Now).Select(s => (s.IsWarning ? "!" : "") + s.Title).ToArray();

    [Fact]
    public void What_a_file_tells_about_its_origin()
    {
        var phone = new MediaInfo { HasVideo = true, HasAudio = true, Width = 1920, Height = 1080, Device = "Phone 12", Location = "40.4168, -3.7038", CreationTimeUtc = Now.AddDays(-1), FileTimeUtc = Now.AddDays(-1) };
        Assert.Equal(new[] { "Looks like a camera original" }, Signs(phone));

        var chat = new MediaInfo { HasVideo = true, HasAudio = false, Width = 480, Height = 848, Software = "Lavf58.76", FileTimeUtc = Now };
        Assert.Equal(new[] { "!No date, place or device", "!A program wrote it, not a camera", "!It is small for a camera of today", "!It has no sound" }, Signs(chat));

        phone = phone with { Software = "Adobe Premiere Pro 2024", CreationTimeUtc = Now.AddDays(3) };
        Assert.Contains("!It has been through Adobe Premiere", Signs(phone));
        Assert.Contains("!Recorded in the future", Signs(phone));
        Assert.Contains("!Recorded after the file was written", Signs(phone with { CreationTimeUtc = Now.AddHours(-2), FileTimeUtc = Now.AddDays(-10) }));
        // “Obsidian” isn't OBS… but “OBS Studio” is.
        Assert.DoesNotContain(Signs(new MediaInfo { Software = "Jobs 2.1" }), s => s.Contains("OBS"));
        Assert.Contains(Signs(new MediaInfo { Software = "OBS Studio 30" }), s => s.Contains("OBS"));
    }

    [Fact]
    public void Coordinates_are_found_and_names_of_places_are_not_taken_for_them()
    {
        Assert.Equal((40.4168, -3.7038), Verification.CoordinatesOf("40.4168, -3.7038"));
        Assert.Null(Verification.CoordinatesOf("Madrid"));
        Assert.Null(Verification.CoordinatesOf("95.0, 200.0"));
        var clip = new ProjectClip(@"C:\media\a.mp4") { Source = "A neighbour", Rights = RightsStatus.Pending };
        var report = Verification.Report(clip, Verification.SignsOf(clip.Info, Now), "abc123", Now);
        Assert.Contains("SHA-256: abc123", report);
        Assert.Contains("Supplied by: A neighbour", report);
        Assert.Contains("! No date, place or device.", report);
    }

    // ── Masks that follow ───────────────────────────────────────────────────

    [FfmpegFact]
    public async Task A_mask_follows_what_it_covers_both_ways()
    {
        // A chequered square that crosses a grey room in three seconds.
        var clip = TestMedia.Clip(TestMedia.Make("moving.mp4", "-f lavfi -i nullsrc=s=640x360:r=25,geq=lum='120+30*sin(X/23)*cos(Y/17)':cb=128:cr=128 -f lavfi -i nullsrc=s=80x80:r=25,geq=lum='if(gt(mod(X\\,27)\\,13)+gt(mod(Y\\,33)\\,17)\\,225\\,40)':cb=110:cr=150 -filter_complex [0][1]overlay=x=80+4*n:y=120+n,format=yuv420p -frames:v 75 -c:v libx264 -preset fast"));
        static (double X, double Y) At(int frame) => ((80 + 4 * frame + 40) / 640.0, (120 + frame + 40) / 360.0);
        var (x, y) = At(37);
        double last = 0;
        var progress = new Progress<double>(p => last = Math.Max(last, p));
        var track = await MotionTracker.FollowAsync(clip.FilePath, clip.Info, new MaskSample(37, x, y, 0.14, 0.24), 0, 37, 74, 25, progress, CancellationToken.None);
        Assert.Equal((0, 74, 75), (track.First, track.Last, track.Samples.Count));
        Assert.Equal(Enumerable.Range(0, 75), track.Samples.Select(s => s.Frame));
        foreach (var sample in track.Samples)
        {
            Assert.Equal(At(sample.Frame).X, sample.X, 0.02);
            Assert.Equal(At(sample.Frame).Y, sample.Y, 0.03);
        }

        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MotionTracker.FollowAsync(clip.FilePath, clip.Info, new MaskSample(37, x, y, 0.14, 0.24), 0, 37, 74, 25, null, stop.Token));
    }

    [Fact]
    public void Moving_a_mask_by_hand_only_changes_what_is_near()
    {
        var mask = new IdentityMaskEffect();
        mask.Place(10, 0.2, 0.3, 0.1, 0.1);
        Assert.Equal((0.2, 0.3), (mask.CenterX, mask.CenterY));

        var before = Enumerable.Range(0, 100).Select(f => new MaskSample(f, 0.5, 0.5, 0.2, 0.2)).ToList();
        mask.Track = before.ToList();
        mask.Place(50, 0.7, 0.5, 0.4, 0.2, before);
        // Dragging goes on from where it was, it doesn't add up.
        mask.Place(50, 0.6, 0.5, 0.4, 0.2, before);
        Assert.Equal((0.6, 0.4), (mask.RegionAt(50).X, mask.RegionAt(50).Width));
        Assert.InRange(mask.RegionAt(56).X, 0.54, 0.56);
        Assert.Equal((0.5, 0.5), (mask.RegionAt(37).X, mask.RegionAt(63).X));
        Assert.Equal(100, mask.Track.Count);
        Assert.Equal(0.5, mask.RegionAt(-20).X);
        Assert.Equal(0.55, new IdentityMaskEffect { Track = new() { new(0, 0.5, 0, 1, 1), new(10, 0.6, 0, 1, 1) } }.RegionAt(5).X, 6);
    }
}
