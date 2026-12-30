using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using PressPlay.Audio;
using PressPlay.Captions;
using PressPlay.Export;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Tests;

public sealed class ExportTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("pressplay-export-test-").FullName;
    private readonly PcmStore _sound = new();

    public void Dispose()
    {
        _sound.Dispose();
        Directory.Delete(_folder, true);
    }

    private static Delivery Preset(string id) => Delivery.Standard.Single(d => d.Id == id);

    private static Project Programme(string video, int length, int start = 0, int width = 1280, int height = 720)
    {
        var clip = TestMedia.Clip(video);
        var project = new Project { Fps = 25, Width = width, Height = height, Name = "Test" };
        project.Clips.Add(clip);
        project.AddTrack(TimelineTrackType.Video, TrackRole.Picture).Items.Add(new TrackItem { ClipId = clip.Id, Start = start, Length = length });
        return project;
    }

    private async Task<ExportResult> Export(Project project, string encoder, params Delivery[] deliveries) =>
        await new Exporter(_sound).RunAsync(new ExportRequest
        {
            Project = project,
            From = 0,
            To = project.DurationFrames,
            Encoder = encoder,
            Targets = deliveries.Select(d => new ExportTarget(d, Path.Combine(_folder, Exporter.FileNameFor(project, d)))).ToList()
        });

    private static JsonElement Probe(string file)
    {
        var result = FFmpeg.RunAsync(FFmpeg.RequireFfprobe(), new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-count_packets", file }).GetAwaiter().GetResult();
        return JsonDocument.Parse(result.Output).RootElement;
    }

    private static JsonElement Stream(JsonElement probe, string type) => probe.GetProperty("streams").EnumerateArray().First(s => s.GetProperty("codec_type").GetString() == type);
    private static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ToString() : "";
    private static double Duration(JsonElement probe) => double.Parse(Text(probe.GetProperty("format"), "duration"), CultureInfo.InvariantCulture);

    [FfmpegFact]
    public async Task Every_frame_arrives_once_and_in_order()
    {
        var project = Programme(TestMedia.Counter("25"), 80, start: 10, width: 320, height: 180);
        var delivery = new Delivery { Id = "t", Name = "Lossless", Container = "mkv", Codec = "ffv1", Encoder = "ffv1", Sound = SoundVersion.None };
        var result = await Export(project, "auto", delivery);
        var info = await MediaProbe.ProbeAsync(result.Files[0].File);
        Assert.Equal(25, info.Fps, 3);
        using var reader = new VideoReader(result.Files[0].File, info);
        for (int i = 0; i < 80; i++)
        {
            using var picture = FrameConverter.Convert(reader.Read(i / 25.0)!, info, 320, 180);
            Assert.InRange(TestMedia.CounterOf(picture), i + 9, i + 11);
        }
        Assert.Equal("80", Text(Stream(Probe(result.Files[0].File), "video"), "nb_read_packets"));
    }

    [FfmpegFact]
    public async Task Sound_and_picture_stay_together()
    {
        var result = await Export(Programme(TestMedia.FlashAndBeep(), 125, start: 13), "software", Preset("web") with { LoudnessTarget = null });
        var file = result.Files[0].File;
        var info = await MediaProbe.ProbeAsync(file);

        // Flashes and beeps every second, starting half a second in.
        var project = new Project { Fps = 25 };
        var clip = TestMedia.Clip(file);
        project.Clips.Add(clip);
        project.AddTrack(TimelineTrackType.Audio, TrackRole.Sync).Items.Add(new AudioTrackItem { ClipId = clip.Id, Length = 125 });
        var mixer = new AudioMixer(RenderTimeline.From(project), (m, v, a, b) => _sound.GetAsync(m, v, a, b).GetAwaiter().GetResult());
        using var reader = new VideoReader(file, info);
        for (int second = 0; second < 4; second++)
        {
            double at = 0.48 + second;
            using (var flash = FrameConverter.Convert(reader.Read(at)!, info, 64, 36))
                Assert.True(TestMedia.CounterOf(flash) > 80, $"No flash at {at}");
            using (var before = FrameConverter.Convert(reader.Read(at - 0.04)!, info, 64, 36))
                Assert.True(TestMedia.CounterOf(before) < 20, $"Flash too early at {at}");
            var sound = new float[4800 * 2];
            mixer.Read((long)((at - 0.05) * 48000), sound);
            int onset = Array.FindIndex(sound, v => Math.Abs(v) > 0.1) / 2;
            Assert.InRange(onset / 48000.0 - 0.05, -0.01, 0.01);
        }
    }

    [FfmpegFact]
    public async Task Television_file_has_what_a_playout_server_expects()
    {
        var project = Programme(TestMedia.FlashAndBeep(), 100, width: 1920, height: 1080);
        var file = (await Export(project, "auto", Preset("tv-xdcam"))).Files[0].File;
        Assert.EndsWith("_TV.mxf", file);
        var probe = Probe(file);
        var video = Stream(probe, "video");
        Assert.Equal("mpeg2video", Text(video, "codec_name"));
        Assert.Equal("yuv422p", Text(video, "pix_fmt"));
        Assert.Equal("4:2:2", Text(video, "profile"));
        Assert.Equal("1920", Text(video, "width"));
        Assert.Equal("1080", Text(video, "height"));
        Assert.Equal("25/1", Text(video, "r_frame_rate"));
        Assert.Contains(Text(video, "field_order"), new[] { "tt", "tb" });
        Assert.Equal("bt709", Text(video, "color_space"));
        var audio = probe.GetProperty("streams").EnumerateArray().Where(s => Text(s, "codec_type") == "audio").ToList();
        Assert.Equal(4, audio.Count);
        Assert.All(audio, a => Assert.Equal(("pcm_s24le", "1", "48000"), (Text(a, "codec_name"), Text(a, "channels"), Text(a, "sample_rate"))));
        Assert.Equal(4.0, Duration(probe), 2);
        Assert.InRange(new FileInfo(file).Length * 8 / 4.0 / 1e6, 48, 60);
    }

    [FfmpegFact]
    public async Task Several_deliveries_in_one_go()
    {
        var project = Programme(TestMedia.FlashAndBeep(), 75, width: 1920, height: 1080);
        project.Story.Slug = "FLOODS: VALENCIA";
        project.AddTrack(TimelineTrackType.Caption, TrackRole.Captions).Items.Add(new CaptionTrackItem { Position = 10, Length = 40, Text = "Hola, ¿qué tal?" });
        var deliveries = new[] { "web", "youtube", "tv-dvbt2", "vertical", "square", "review", "message", "radio", "podcast" }.Select(Preset).ToArray();
        var result = await Export(project, "auto", deliveries);
        Assert.Equal(deliveries.Length, result.Files.Count);
        var expected = new Dictionary<string, (int W, int H, string Audio)>
        {
            ["web"] = (1920, 1080, "aac"), ["youtube"] = (1920, 1080, "aac"), ["tv-dvbt2"] = (1920, 1080, "ac3"), ["vertical"] = (1080, 1920, "aac"),
            ["square"] = (1080, 1080, "aac"), ["review"] = (960, 540, "aac"), ["message"] = (1280, 720, "aac"), ["radio"] = (0, 0, "pcm_s24le"), ["podcast"] = (0, 0, "mp3")
        };
        foreach (var file in result.Files)
        {
            Assert.StartsWith("FLOODS- VALENCIA_", Path.GetFileName(file.File));
            var probe = Probe(file.File);
            var (w, h, audio) = expected[file.Delivery.Id];
            if (w > 0)
            {
                var video = Stream(probe, "video");
                Assert.Equal((w, h), (video.GetProperty("width").GetInt32(), video.GetProperty("height").GetInt32()));
                Assert.Equal("75", Text(video, "nb_read_packets"));
            }
            Assert.Equal(audio, Text(Stream(probe, "audio"), "codec_name"));
            Assert.InRange(Duration(probe), 2.95, 3.1);
        }
        Assert.Contains("Hola, ¿qué tal?", File.ReadAllText(result.Files.Single(f => f.Delivery.Id == "web").CaptionFile!));
        Assert.Empty(Directory.GetFiles(_folder, "*.part.*"));
    }

    [FfmpegTheory]
    [InlineData(-23.0, -1.0)]
    [InlineData(-14.0, -1.0)]
    public async Task Loudness_lands_on_the_target(double target, double ceiling)
    {
        var path = TestMedia.Make("programme.wav", "-f lavfi -i anoisesrc=c=pink:r=48000:d=30:a=0.4:s=7 -f lavfi -i sine=f=330:r=48000:d=30 -filter_complex [0]volume='0.2+0.8*lt(mod(t\\,8)\\,5)':eval=frame[n];[1]volume=0.3[t];[n][t]amix=2:normalize=0,aformat=channel_layouts=stereo -c:a pcm_s16le");
        var clip = TestMedia.Clip(path);
        var project = new Project { Fps = 25 };
        project.Clips.Add(clip);
        project.AddTrack(TimelineTrackType.Audio, TrackRole.Voice).Items.Add(new AudioTrackItem { ClipId = clip.Id, Length = 700 });
        var result = await Export(project, "auto", Preset("radio") with { LoudnessTarget = target, PeakCeiling = ceiling });

        // Measured by ffmpeg, not by us.
        var log = (await FFmpeg.RunAsync(FFmpeg.RequireFfmpeg(), new[] { "-nostats", "-i", result.Files[0].File, "-af", "ebur128=peak=true", "-f", "null", "-" })).Errors;
        var summary = log[log.LastIndexOf("Summary:", StringComparison.Ordinal)..];
        double Value(string name) => double.Parse(System.Text.RegularExpressions.Regex.Match(summary, name + @":\s+(-?[\d.]+)").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.InRange(Value("I"), target - 0.3, target + 0.3);
        Assert.True(Value("Peak") <= ceiling + 0.3, $"Peak {Value("Peak")}");
        Assert.InRange(result.Files[0].Loudness!.Value.Integrated, target - 0.3, target + 0.3);
    }

    [FfmpegFact]
    public async Task International_sound_leaves_the_voice_over_out()
    {
        var tones = TestMedia.Clip(TestMedia.StereoTone());
        var project = Programme(TestMedia.TwoColors(), 50);
        project.Clips.Add(tones);
        project.AddTrack(TimelineTrackType.Audio, TrackRole.Voice).Items.Add(new AudioTrackItem { ClipId = tones.Id, Length = 50, Channels = ChannelMode.Left });
        project.AddTrack(TimelineTrackType.Audio, TrackRole.Ambience).Items.Add(new AudioTrackItem { ClipId = tones.Id, Length = 50, Channels = ChannelMode.Right });
        project.Mix.IsDuckingEnabled = false;
        var file = (await Export(project, "auto", Preset("tv-xdcam") with { LoudnessTarget = null })).Files[0].File;

        async Task<double> Level(int track, int frequency)
        {
            var log = (await FFmpeg.RunAsync(FFmpeg.RequireFfmpeg(), new[] { "-nostats", "-i", file, "-map", $"0:a:{track}", "-af", $"bandpass=f={frequency}:width_type=h:w=40,bandpass=f={frequency}:width_type=h:w=40,volumedetect", "-f", "null", "-" })).Errors;
            return double.Parse(System.Text.RegularExpressions.Regex.Match(log, @"mean_volume: (-?[\d.]+)").Groups[1].Value, CultureInfo.InvariantCulture);
        }
        Assert.True(await Level(0, 400) > -20);
        Assert.True(await Level(0, 1000) > -20);
        Assert.True(await Level(2, 400) < -45);
        Assert.True(await Level(2, 1000) > -20);
    }

    [FfmpegFact]
    public async Task A_cancelled_export_leaves_nothing_behind_and_keeps_the_previous_file()
    {
        var project = Programme(TestMedia.Counter("25"), 100, width: 1920, height: 1080);
        project.Tracks[0].Items[0].Length = 100;
        var delivery = Preset("web");
        var target = Path.Combine(_folder, "old.mp4");
        File.WriteAllText(target, "previous export");
        using var cancel = new CancellationTokenSource();
        var progress = new Progress<ExportProgress>(p => { if (p.Fraction > 0.1) cancel.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new Exporter(_sound).RunAsync(
            new ExportRequest { Project = project, From = 0, To = 100, Encoder = "software", Targets = new[] { new ExportTarget(delivery with { Codec = "hevc" }, target) } }, progress, cancel.Token));
        Assert.Equal("previous export", File.ReadAllText(target));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [FfmpegFact]
    public async Task A_failure_explains_itself()
    {
        var project = Programme(TestMedia.Counter("25"), 50);
        var delivery = new Delivery { Id = "bad", Name = "Bad", ExtraArguments = "-this_option_does_not_exist 1" };
        var error = await Assert.ThrowsAsync<FFmpegException>(() => Export(project, "software", delivery));
        Assert.Contains("this_option_does_not_exist", error.Message);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [FfmpegFact]
    public async Task Any_ffmpeg_encoder_can_be_chosen()
    {
        var project = Programme(TestMedia.TwoColors(), 10, width: 320, height: 180);
        foreach (var (codec, encoder, container) in new[]
                 {
                     ("av1", "libsvtav1", "mp4"), ("vp9", "libvpx-vp9", "webm"), ("hevc", "libx265", "mp4"), ("dnxhd", "dnxhd", "mov"), ("mjpeg", "mjpeg", "avi"),
                     ("mpeg4", "libxvid", "avi"), ("prores", "prores_ks", "mov"), ("theora", "libtheora", "ogg"), ("wmv2", "wmv2", "wmv"), ("cfhd", "cfhd", "mov"), ("qtrle", "qtrle", "mov")
                 })
        {
            var delivery = new Delivery
            {
                Id = encoder, Name = encoder, Codec = codec, Encoder = encoder, Container = container, VideoMbps = codec is "dnxhd" or "prores" or "cfhd" or "qtrle" ? 0 : 6, Suffix = encoder,
                AudioCodec = container switch { "webm" => "libopus", "ogg" => "libvorbis", "wmv" => "wmav2", "avi" => "libmp3lame", _ => "aac" }
            };
            var result = await Export(project, "auto", delivery);
            var video = Stream(Probe(result.Files[0].File), "video");
            Assert.Equal(codec, Text(video, "codec_name"));
        }
    }

    [Fact]
    public void Reads_the_list_of_encoders()
    {
        const string output = "Encoders:\n V..... = Video\n A..... = Audio\n ------\n V....D h264_nvenc           NVIDIA NVENC H.264 encoder (codec h264)\n V.S..D libx264              libx264 H.264 / AVC (codec h264)\n V..... amv                  AMV Video\n A....D aac                  AAC (Advanced Audio Coding)\n";
        var list = EncoderCatalog.Parse(output);
        Assert.Equal(new[] { "h264_nvenc", "libx264", "amv" }, list.Select(e => e.Name));
        Assert.True(list[0].IsHardware);
        Assert.Equal("h264", list[1].Codec);
        Assert.Equal("amv", list[2].Codec);
        Assert.False(list[1].IsHardware);
    }

    [Fact]
    public void Messaging_copies_fit_the_limit()
    {
        var delivery = Preset("message");
        foreach (double seconds in new[] { 20.0, 90, 180, 420 })
            Assert.True(EncoderArguments.Plan(delivery, 1920, 1080, 25, seconds).Megabytes < 16);
        // A short one doesn't use more than it needs, a long one gives up pixels.
        Assert.Equal(720, EncoderArguments.Plan(delivery, 1920, 1080, 25, 20).Height);
        Assert.True(EncoderArguments.Plan(delivery, 1920, 1080, 25, 420).Height < 720);
    }

    [Fact]
    public void Options_are_split_like_in_a_terminal()
    {
        Assert.Equal(new[] { "-metadata", "title=Two words", "-x", "" }, EncoderArguments.SplitCommandLine("-metadata \"title=Two words\"   -x ''"));
        Assert.Empty(EncoderArguments.SplitCommandLine("  "));
    }
}
