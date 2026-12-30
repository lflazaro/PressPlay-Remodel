using System.Diagnostics;
using PressPlay.Audio;
using PressPlay.Models;
using PressPlay.Playback;
using PressPlay.Rendering;

namespace PressPlay.Tests;

/// <summary>Tests that measure time run on their own.</summary>
[CollectionDefinition("Timing", DisableParallelization = true)]
public class TimingCollection;

[Collection("Timing")]
public sealed class PlaybackTests : IDisposable
{
    private readonly FrameSource _frames = new(256L * 1024 * 1024);
    private readonly PcmStore _sound = new();
    private readonly PlaybackEngine _engine;
    private readonly List<(int Frame, int Counter, double At)> _shown = new();
    private readonly Stopwatch _clock = new();

    public PlaybackTests()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        _engine = new PlaybackEngine(_frames, _sound) { UseProxies = false };
        _engine.SetViewSize(320, 180);
        _engine.FrameReady += (picture, frame) =>
        {
            lock (_shown)
                _shown.Add((frame, TestMedia.CounterOf(picture), _clock.Elapsed.TotalSeconds));
        };
    }

    public void Dispose()
    {
        _engine.Dispose();
        _frames.Dispose();
        _sound.Dispose();
    }

    private static Project Counter(int frames = 100)
    {
        var clip = TestMedia.Clip(TestMedia.Counter("25"));
        var project = new Project { Fps = 25, Width = 320, Height = 180 };
        project.Clips.Add(clip);
        project.AddTrack(TimelineTrackType.Video, TrackRole.Picture).Items.Add(new TrackItem { ClipId = clip.Id, Length = frames });
        return project;
    }

    /// <summary>What the screen refresh does in the application.</summary>
    private void Run(double seconds, Func<bool>? until = null)
    {
        _clock.Restart();
        while (_clock.Elapsed.TotalSeconds < seconds && until?.Invoke() != true)
        {
            _engine.Tick();
            Thread.Sleep(4);
        }
    }

    /// <summary>Pauses and returns what was shown until then. The still picture that follows isn't part of it.</summary>
    private List<(int Frame, int Counter, double At)> Stop()
    {
        lock (_shown)
        {
            var shown = _shown.ToList();
            _shown.Clear();
            _engine.Pause();
            return shown;
        }
    }

    private void WaitForPicture(int frame)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 8000)
        {
            lock (_shown)
                if (_shown.Count > 0 && _shown[^1].Frame == frame)
                    return;
            Thread.Sleep(5);
        }
        Assert.Fail($"Frame {frame} never arrived");
    }

    [FfmpegFact]
    public void Plays_the_right_pictures_at_the_right_time()
    {
        _engine.SetTimeline(RenderTimeline.From(Counter()));
        WaitForPicture(0);
        _shown.Clear();
        _engine.Play();
        Run(1.6);
        Assert.InRange(_engine.Position, 32, 41);
        int dropped = _engine.DroppedFrames;
        var shown = Stop();

        Assert.True(shown.Count > 28, $"Only {shown.Count} pictures, {dropped} dropped");
        Assert.All(shown, s => Assert.Equal(s.Frame, s.Counter));
        Assert.Equal(shown.Select(s => s.Frame).Order(), shown.Select(s => s.Frame));

        // Every picture appears when it should, give or take a screen refresh.
        double start = shown[5].At - shown[5].Frame / 25.0;
        Assert.All(shown.Skip(5).Where(s => s.At > 0.4), s => Assert.InRange(s.At - s.Frame / 25.0 - start, -0.045, 0.06));
    }

    [FfmpegFact]
    public void Stops_by_itself_at_the_end_and_starts_over()
    {
        _engine.SetTimeline(RenderTimeline.From(Counter(30)));
        bool finished = false;
        _engine.Finished += () => finished = true;
        _engine.Seek(15);
        _engine.Play();
        Run(4, () => finished);
        Assert.True(finished);
        Assert.False(_engine.IsPlaying);
        Assert.Equal(30, _engine.Position);
        // The last picture stays on screen instead of going black.
        WaitForPicture(30);
        Assert.Equal(29, _shown[^1].Counter);

        _engine.Play();
        Assert.Equal(1, _engine.Rate);
        Run(0.5);
        Assert.InRange(_engine.Position, 2, 14);
    }

    [FfmpegFact]
    public void Plays_backwards()
    {
        _engine.SetTimeline(RenderTimeline.From(Counter()));
        _engine.Seek(80);
        WaitForPicture(80);
        _shown.Clear();
        _engine.Play(-1);
        Run(1.6);
        Assert.InRange(_engine.Position, 38, 58);
        var shown = Stop();
        Assert.True(shown.Count > 20, $"Only {shown.Count} pictures");
        Assert.All(shown, s => Assert.Equal(s.Frame, s.Counter));
        Assert.Equal(shown.Select(s => s.Frame).OrderDescending(), shown.Select(s => s.Frame));
    }

    [FfmpegFact]
    public void Loops_between_the_marks()
    {
        _engine.SetTimeline(RenderTimeline.From(Counter()));
        _engine.LoopStart = 20;
        _engine.LoopEnd = 40;
        _engine.IsLooping = true;
        _engine.Seek(5);
        _engine.Play();
        Run(1.6);
        var shown = Stop();
        Assert.All(shown.Skip(3), s => Assert.InRange(s.Frame, 5, 39));
        int jumps = shown.Zip(shown.Skip(1)).Count(p => p.Second.Frame < p.First.Frame && p.First.Frame > 35);
        Assert.InRange(jumps, 1, 3);
    }

    [FfmpegFact]
    public void Shuttle_goes_faster_with_every_press()
    {
        _engine.SetTimeline(RenderTimeline.From(Counter()));
        _engine.Seek(50);
        _engine.Shuttle(1);
        Assert.Equal(1, _engine.Rate);
        _engine.Shuttle(1);
        Assert.Equal(1.5, _engine.Rate);
        _engine.Shuttle(1);
        Assert.Equal(2, _engine.Rate);
        _engine.Shuttle(-1);
        Assert.Equal(1.5, _engine.Rate);
        _engine.Shuttle(-1);
        Assert.Equal(1, _engine.Rate);
        _engine.Shuttle(-1);
        Assert.Equal(-1, _engine.Rate);
        _engine.Shuttle(-1);
        Assert.Equal(-1.5, _engine.Rate);
        _engine.Pause();
        Assert.Equal(1, _engine.Rate);
    }

    [FfmpegFact]
    public void Dragging_the_playhead_ends_on_the_last_position()
    {
        _engine.SetTimeline(RenderTimeline.From(Counter()));
        for (int i = 0; i < 95; i += 3)
            _engine.Seek(i, scrub: true);
        _engine.Seek(71, scrub: true);
        WaitForPicture(71);
        Assert.Equal(71, _shown[^1].Counter);
    }

    [FfmpegFact]
    public void Edits_show_up_without_stopping()
    {
        var project = Counter();
        _engine.SetTimeline(RenderTimeline.From(project));
        _engine.Play();
        Run(0.6);
        // Slip the clip: frame n now shows picture n + 30.
        project.Tracks[0].Items[0].Start = 30;
        project.Tracks[0].Items[0].Length = 60;
        _engine.SetTimeline(RenderTimeline.From(project));
        Assert.True(_engine.IsPlaying);
        Run(0.8);
        var last = Stop()[^1];
        Assert.Equal(last.Frame + 30, last.Counter);
    }

    private static AudioMixer Mix(string path, PcmStore store, int frames)
    {
        var clip = TestMedia.Clip(path);
        var project = new Project { Fps = 25 };
        project.Clips.Add(clip);
        project.AddTrack(TimelineTrackType.Audio, TrackRole.Sync).Items.Add(new AudioTrackItem { ClipId = clip.Id, Length = frames });
        return new AudioMixer(RenderTimeline.From(project), (m, v, a, b) => store.GetAsync(m, v, a, b).GetAwaiter().GetResult());
    }

    [FfmpegTheory]
    [InlineData(2.0)]
    [InlineData(1.5)]
    [InlineData(-1.0)]
    public void Fast_and_backward_sound_keeps_its_pitch(double rate)
    {
        var mixer = Mix(TestMedia.StereoTone(), _sound, 125);
        var output = new AudioOutput(new PlaybackRun(rate > 0 ? 10 : 100, rate, 25), () => mixer);
        var samples = new float[48000 * 2];
        for (int at = 0; at < samples.Length; at += 4800)
            output.Fill(samples.AsSpan(at, 4800));

        // Counts the cycles of the 400 Hz tone on the left.
        int crossings = 0;
        double peak = 0;
        for (int i = 4800; i < samples.Length / 2 - 1; i++)
        {
            if (samples[i * 2] < 0 && samples[i * 2 + 2] >= 0) crossings++;
            peak = Math.Max(peak, Math.Abs(samples[i * 2]));
        }
        Assert.InRange(crossings / 0.9, 392, 408);
        Assert.InRange(peak, 0.35, 0.75);
    }

    [FfmpegFact]
    public void Normal_speed_is_the_mix_untouched_and_the_loop_point_is_exact()
    {
        var mixer = Mix(TestMedia.StereoTone(), _sound, 125);
        var run = new PlaybackRun(20, 1, 25, 25, 30);
        var output = new AudioOutput(run, () => mixer);
        var heard = new float[48000 * 2];
        for (int at = 0; at < heard.Length; at += 3000)
            output.Fill(heard.AsSpan(at, Math.Min(3000, heard.Length - at)));

        // 0.8 s … 1.2 s, then 1.0 s … 1.2 s again and again.
        var first = new float[19200 * 2];
        mixer.Read(38400, first);
        var again = new float[9600 * 2];
        mixer.Read(48000, again);
        for (int i = 0; i < first.Length; i++)
            Assert.Equal(first[i], heard[i], 4);
        for (int i = 0; i < again.Length; i++)
        {
            Assert.Equal(again[i], heard[first.Length + i], 4);
            Assert.Equal(again[i], heard[first.Length + again.Length + i], 4);
        }
    }

    [FfmpegFact]
    public void The_meter_works_on_a_computer_without_speakers()
    {
        // ffmpeg's tone is at 1/8 of full scale: −18 dB, and in both channels at 1 kHz also −18 LUFS.
        var clip = TestMedia.Clip(TestMedia.Make("tone18.wav", "-f lavfi -i sine=f=1000:r=48000:d=8 -af pan=stereo|c0=c0|c1=c0 -c:a pcm_s16le"));
        var project = new Project { Fps = 25, Width = 320, Height = 180 };
        project.Clips.Add(clip);
        project.AddTrack(TimelineTrackType.Audio, TrackRole.Voice).Items.Add(new AudioTrackItem { ClipId = clip.Id, Length = 200 });
        _engine.SetTimeline(RenderTimeline.From(project));
        Assert.Equal(AudioLevels.Silence, _engine.Levels);
        _engine.Play();
        Run(8, () => _engine.Levels.Loudness > -18.5);
        Assert.Equal(0.125, _engine.Levels.Left, 0.004);
        Assert.Equal(0.125, _engine.Levels.Right, 0.004);
        Assert.Equal(-18, _engine.Levels.Loudness, 0.5);
        _engine.Pause();
        Assert.Equal(AudioLevels.Silence, _engine.Levels);
    }

    [SoundCardFact]
    public void The_sound_card_clock_runs_at_real_speed()
    {
        AudioOutput.IsMuted = false;
        try
        {
            using var output = new AudioOutput(new PlaybackRun(0, 1, 25), () => null);
            output.Start();
            Thread.Sleep(300);
            var watch = Stopwatch.StartNew();
            double from = output.Heard, last = from;
            while (watch.ElapsedMilliseconds < 1000)
            {
                double now = output.Heard;
                Assert.True(now >= last);
                Assert.True(now - last < 0.08, $"Jumped {now - last:0.000} s");
                last = now;
                Thread.Sleep(5);
            }
            Assert.InRange((output.Heard - from) / watch.Elapsed.TotalSeconds, 0.95, 1.05);
        }
        finally
        {
            AudioOutput.IsMuted = true;
        }
    }
}
