using System.Diagnostics;
using System.IO;
using PressPlay.Audio;
using PressPlay.Export;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Recording;
using PressPlay.Rendering;

namespace PressPlay.Tests;

/// <summary>Everything about the camera, with cameras that don't exist.</summary>
public class RecordingTests
{
    // ── What ffmpeg says about the devices ──────────────────────────────────

    [Fact]
    public void Devices_are_told_apart()
    {
        var list = DirectShowDevices.ParseDevices("""
            [dshow @ 000001] "Camera A" (video)
            [dshow @ 000001]   Alternative name "@device_pnp_\\?\usb#a"
            [dshow @ 000001] "Phone as camera" (none)
            [dshow @ 000001]   Alternative name "@device_sw_{860BB310-5D01-11D0-BD3B-00A0C911CE86}\{1}"
            [dshow @ 000001] "Capture card" (video, audio)
            [dshow @ 000001]   Alternative name "@device_pnp_card"
            [dshow @ 000001] "Micrófono (2- USB "Pro")" (audio)
            [dshow @ 000001]   Alternative name "@device_cm_{33D9A762-90C8-11D0-BD43-00A0C911CE86}\wave_1"
            [dshow @ 000001] "Something else" (none)
            [dshow @ 000001]   Alternative name "@device_sw_{0}\{2}"
            dummy: Immediate exit requested
            """);
        Assert.Equal(new[] { ("Camera A", true), ("Phone as camera", true), ("Capture card", true), ("Micrófono (2- USB \"Pro\")", false) }, list.Select(d => (d.Name, d.IsCamera)));
        Assert.Equal(@"@device_pnp_\\?\usb#a", list[0].Id);
    }

    [Fact]
    public void Older_versions_put_them_in_two_lists()
    {
        var list = DirectShowDevices.ParseDevices("[dshow @ 1] DirectShow video devices (some may be both video and audio devices)\r\n[dshow @ 1]  \"Camera A\"\r\n[dshow @ 1]     Alternative name \"@v\"\r\n[dshow @ 1] DirectShow audio devices\r\n[dshow @ 1]  \"Microphone A\"\r\n");
        Assert.Equal(new[] { new CaptureDevice("@v", "Camera A", true), new CaptureDevice("Microphone A", "Microphone A", false) }, list);
        Assert.Empty(DirectShowDevices.ParseDevices("[dshow @ 1] Could not enumerate video devices (or none found)."));
    }

    [Fact]
    public void The_best_size_is_the_largest_that_moves_well()
    {
        var modes = DirectShowDevices.ParseModes("""
            [dshow @ 1]   pixel_format=yuyv422  min s=640x480 fps=5 max s=640x480 fps=30
            [dshow @ 1]   vcodec=mjpeg  min s=640x480 fps=5 max s=640x480 fps=30.0003
            [dshow @ 1]   pixel_format=yuyv422  min s=1920x1080 fps=5 max s=1920x1080 fps=5
            [dshow @ 1]   vcodec=mjpeg  min s=1920x1080 fps=5 max s=1920x1080 fps=30
            [dshow @ 1]   vcodec=mjpeg  min s=3840x2160 fps=5 max s=3840x2160 fps=15
            [dshow @ 1]   vcodec=mjpeg  min s=16x16 fps=5 max s=16x16 fps=30
            """);
        Assert.Equal(new[] { (3840, 15.0, true), (1920, 30, true), (640, 30, false) }, modes.Select(m => (m.Width, m.Fps, m.IsCompressed)));
        Assert.Equal(1920, DirectShowDevices.BestMode(modes)!.Width);
        Assert.Null(DirectShowDevices.BestMode(Array.Empty<CameraMode>()));
        Assert.Equal(3840, DirectShowDevices.BestMode(modes.Take(1).ToList())!.Width);
    }

    [Theory]
    [InlineData("Error opening input: I/O error\nCould not run graph (sometimes caused by a device already in use by other application)", "in use")]
    [InlineData("Could not find video device with name [x]", "connected")]
    [InlineData("av_interleaved_write_frame(): No space left on device", "full")]
    public void Problems_are_told_in_plain_words(string log, string expected) => Assert.Contains(expected, CameraRecorder.Explain(log));

    // ── Recording ───────────────────────────────────────────────────────────

    /// <summary>At the start of every second, two white pictures and a beep.</summary>
    private static CaptureInput FlashAndBeep(CameraMode mode) => new(new[]
    {
        "-re", "-f", "lavfi", "-i", $"color=c=black:s={mode.Width}x{mode.Height}:r=30,geq=lum='if(lt(mod(N\\,30)\\,2)\\,235\\,16)':cb=128:cr=128",
        "-re", "-f", "lavfi", "-i", "aevalsrc=0.8*sin(2*PI*1000*t)*lt(mod(t\\,1)\\,0.05):s=48000"
    }, "0:v:0", "1:a:0");

    [FfmpegFact]
    public async Task What_is_recorded_is_complete_dated_and_in_sync()
    {
        using var folder = new TemporaryFolder();
        using var camera = new CameraRecorder();
        var mode = new CameraMode(640, 360, 30, "mjpeg", true);
        await camera.OpenAsync(FlashAndBeep(mode));
        await Sta.Until(() => camera.HasPicture, "the camera");
        Assert.Null(camera.Seconds);
        Assert.True(camera.TakePicture(picture => Assert.Equal(CameraRecorder.PreviewWidth * CameraRecorder.PreviewHeight * 4, picture.Length)));
        await Sta.Until(() => camera.TakePeak() > 0.5, "the beep");

        // From showing to recording without closing it, after half a second of countdown.
        await camera.RecordAsync(FlashAndBeep(mode), folder["take.mkv"], new VideoEncoder("libx264", "x264", "h264"), mode, 0.5);
        await Sta.Until(() => camera.Seconds > 3.2, "three seconds");
        var file = await camera.CloseAsync();
        Assert.False(camera.IsOpen);
        Assert.Equal(folder["take.mp4"], file);
        Assert.Equal(new[] { "take.mp4" }, Directory.EnumerateFiles(folder.Path).Select(Path.GetFileName));

        var clip = TestMedia.Clip(file!);
        Assert.Equal((640, 360, true, 48000), (clip.Info.Width, clip.Info.Height, clip.Info.HasAudio, clip.Info.AudioSampleRate));
        Assert.Equal(30, clip.Info.Fps, 0.1);
        Assert.InRange(clip.Info.Duration, 3.1, 5);
        Assert.InRange((DateTime.UtcNow - clip.Info.CreationTimeUtc!.Value).TotalSeconds, 0, 60);

        // The countdown isn't in the file: the first flash comes after half a second.
        using var reader = new VideoReader(file!, clip.Info);
        var flashes = Enumerable.Range(0, 90).Where(IsWhite).Select(i => i / 30.0).ToList();
        Assert.Equal(0.5, flashes[0], 0.05);
        using var store = new PcmStore();
        var beeps = BeepsOf(store.GetAsync(MediaLibrary.Describe(clip), new AudioVariant(1, false, false), 0, clip.Info.Duration).GetAwaiter().GetResult()!);
        foreach (double second in new[] { 0.5, 1.5, 2.5 })
        {
            double flash = flashes.First(f => f > second - 0.2), beep = beeps.First(b => b > second - 0.2);
            Assert.True(Math.Abs(flash - beep) < 1 / 30.0 + 0.005, $"flash at {flash:0.000}, beep at {beep:0.000}");
        }

        bool IsWhite(int i)
        {
            using var picture = FrameConverter.Convert(reader.Read((i + 0.5) / 30.0)!, clip.Info, 16, 16);
            return TestMedia.CounterOf(picture) > 60;
        }
        static unsafe List<double> BeepsOf(PcmAudio sound)
        {
            var beeps = new List<double>();
            for (long i = 0; i < sound.Frames; i++)
                if (Math.Abs((int)sound.Data[i * 2]) > 6000 && (beeps.Count == 0 || i / 48000.0 - beeps[^1] > 0.3)) beeps.Add(i / 48000.0);
            return beeps;
        }
    }

    [FfmpegFact]
    public async Task A_take_that_did_not_begin_leaves_no_file()
    {
        using var folder = new TemporaryFolder();
        using var camera = new CameraRecorder();
        var mode = new CameraMode(320, 180, 30, "mjpeg", true);
        await camera.RecordAsync(FlashAndBeep(mode), folder["take.mkv"], new VideoEncoder("libx264", "x264", "h264"), mode, 10);
        await Sta.Until(() => camera.HasPicture, "the camera");
        Assert.True(camera.Seconds < 0);
        Assert.Null(await camera.CloseAsync());
        Assert.Empty(Directory.EnumerateFiles(folder.Path));
        Assert.Null(await camera.CloseAsync());
    }

    [FfmpegFact]
    public async Task A_camera_that_is_not_there_says_so()
    {
        using var camera = new CameraRecorder();
        string? told = null;
        camera.Failed += reason => told = reason;
        await camera.OpenAsync(new CaptureInput(new[] { "-f", "lavfi", "-i", "nothing_of_the_sort" }, "0:v:0", ""));
        await Sta.Until(() => told is not null, "the explanation");
        Assert.NotEqual("", told);
    }
}
