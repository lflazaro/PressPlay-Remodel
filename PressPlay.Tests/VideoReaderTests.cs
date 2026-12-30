using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Tests;

public class VideoReaderTests
{
    private static int ReadCounter(VideoReader reader, MediaInfo info, double time)
    {
        using var picture = FrameConverter.Convert(reader.Read(time)!, info, 32, 18);
        return TestMedia.CounterOf(picture);
    }

    [FfmpegTheory]
    [InlineData("25", 25)]
    [InlineData("30", 25)]
    [InlineData("30000/1001", 25)]
    [InlineData("24000/1001", 25)]
    [InlineData("50", 25)]
    [InlineData("25", 29.97)]
    [InlineData("30", 29.97)]
    public void Shows_the_right_picture_at_every_project_frame(string sourceRate, double projectFps)
    {
        var path = TestMedia.Counter(sourceRate);
        var info = TestMedia.Clip(path).Info;
        using var reader = new VideoReader(path, info);
        int last = (int)(info.Duration * projectFps) - 1;
        for (int frame = 0; frame <= last; frame++)
        {
            double time = FrameRates.ToSeconds(frame, projectFps);
            // Within the millisecond of a cut between two pictures either one is right.
            Assert.InRange(ReadCounter(reader, info, time), (int)Math.Floor((time + 0.0002) * info.Fps), (int)Math.Floor((time + 0.0018) * info.Fps));
        }
    }

    [FfmpegFact]
    public void Jumping_around_lands_on_the_exact_picture()
    {
        var path = TestMedia.Counter("25");
        var info = TestMedia.Clip(path).Info;
        using var reader = new VideoReader(path, info);
        var random = new Random(3);
        for (int i = 0; i < 80; i++)
        {
            int frame = random.Next(100);
            Assert.Equal(frame, ReadCounter(reader, info, frame / 25.0));
        }
    }

    [FfmpegFact]
    public void Playing_backwards_works()
    {
        var path = TestMedia.Counter("25");
        var info = TestMedia.Clip(path).Info;
        using var reader = new VideoReader(path, info);
        for (int frame = 99; frame >= 0; frame -= 3)
            Assert.Equal(frame, ReadCounter(reader, info, frame / 25.0));
    }

    [FfmpegFact]
    public void Past_the_end_the_last_picture_stays()
    {
        var path = TestMedia.Counter("25");
        var info = TestMedia.Clip(path).Info;
        using (var reader = new VideoReader(path, info))
        {
            Assert.Equal(99, ReadCounter(reader, info, 99 / 25.0));
            Assert.Equal(99, ReadCounter(reader, info, 5));
            Assert.Equal(99, ReadCounter(reader, info, 60));
            Assert.Equal(10, ReadCounter(reader, info, 10 / 25.0));
        }
        using (var reader = new VideoReader(path, info))
            Assert.Equal(99, ReadCounter(reader, info, 1000));
    }

    [FfmpegFact]
    public void Variable_frame_rates_follow_the_timestamps()
    {
        var path = TestMedia.VariableRate();
        var info = TestMedia.Clip(path).Info;
        Assert.True(info.IsVariableFrameRate);
        using var reader = new VideoReader(path, info);
        foreach (int n in Enumerable.Range(0, 90).Concat(new[] { 12, 80, 31, 45, 3 }))
        {
            int shown = n < 25 ? n : n < 27 ? 24 : n / 3 * 3;
            Assert.Equal(shown, ReadCounter(reader, info, n / 25.0));
        }
    }

    [FfmpegFact]
    public unsafe void Phone_video_is_turned_upright()
    {
        var info = TestMedia.Clip(TestMedia.Rotated()).Info;
        Assert.Equal((360, 640), (info.Width, info.Height));
        Assert.Contains(info.Rotation, new[] { 90, 270 });

        // Whatever ffmpeg itself shows is the reference.
        var reference = TestMedia.Make("rotated.png", $"-i \"{TestMedia.Rotated()}\" -frames:v 1");
        using var expected = StillImages.Load(reference);
        Assert.Equal((360, 640), (expected.Width, expected.Height));
        using var reader = new VideoReader(TestMedia.Rotated(), info);
        using var actual = FrameConverter.Convert(reader.Read(0)!, info, 360, 640);
        foreach (int y in new[] { 100, 540 })
        {
            byte* e = expected.Row(y) + 180 * 4, a = actual.Row(y) + 180 * 4;
            Assert.Equal(e[2] > e[0], a[2] > a[0]);
        }
        Assert.NotEqual(actual.Row(100)[180 * 4 + 2] > 128, actual.Row(540)[180 * 4 + 2] > 128);
    }

    [FfmpegFact]
    public unsafe void High_definition_colours_are_right()
    {
        var info = TestMedia.Clip(TestMedia.TwoColors()).Info;
        Assert.Equal("bt709", info.ColorMatrix);
        using var reader = new VideoReader(TestMedia.TwoColors(), info);
        using var picture = FrameConverter.Convert(reader.Read(0)!, info, 640, 360);
        byte* red = picture.Row(180) + 100 * 4, blue = picture.Row(180) + 500 * 4;
        // 0xC8102E and 0x1040C0, in BGR. OpenCV alone gives (41,0,181) for the red. It also clips colours this
        // saturated before they can be corrected, hence the tolerance; ordinary ones are exact to ±2.
        Assert.InRange(red[2], 0xC8 - 8, 0xC8 + 8);
        Assert.InRange(red[1], 0x10 - 8, 0x10 + 8);
        Assert.InRange(red[0], 0x2E - 8, 0x2E + 8);
        Assert.InRange(blue[2], 0x10 - 8, 0x10 + 8);
        Assert.InRange(blue[1], 0x40 - 8, 0x40 + 8);
        Assert.InRange(blue[0], 0xC0 - 8, 0xC0 + 8);
    }

    [FfmpegFact]
    public void Paths_in_any_alphabet_can_be_read()
    {
        var folder = System.IO.Directory.CreateTempSubdirectory("pressplay-");
        try
        {
            var path = System.IO.Path.Combine(folder.FullName, "Entrevista ñ 漢字 Київ 🎥.mp4");
            System.IO.File.Copy(TestMedia.Counter("25"), path);
            var info = TestMedia.Clip(path).Info;
            using var reader = new VideoReader(path, info);
            Assert.Equal(30, ReadCounter(reader, info, 30 / 25.0));
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
