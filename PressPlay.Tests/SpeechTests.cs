using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using PressPlay.Audio;
using PressPlay.Common;
using PressPlay.Editing;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Recording;
using ChannelMode = PressPlay.Models.ChannelMode;

namespace PressPlay.Tests;

public class SpeechTests
{
    /// <summary>Hiss, and over it a "voice" at 0.5–2, 3–5 and 5.3–7 s, out of 8.</summary>
    private static string Voice() => TestMedia.Make("voice.wav", "-f lavfi -i aevalsrc='0.001*(random(0)-0.5)+0.2*sin(2*PI*300*t)*(between(t\\,0.5\\,2)+between(t\\,3\\,5)+between(t\\,5.3\\,7))':s=48000:d=8 -c:a pcm_s16le");

    private static PcmAudio Sound(PcmStore store, ProjectClip clip) => store.GetAsync(MediaLibrary.Describe(clip), new AudioVariant(1, false, false), 0, clip.Info.Duration).GetAwaiter().GetResult()!;

    [FfmpegFact]
    public void Pauses_are_found_and_short_ones_left_alone()
    {
        using var store = new PcmStore();
        var clip = TestMedia.Clip(Voice());
        var item = new AudioTrackItem { ClipId = clip.Id, Position = 1000, Start = 0, Length = 200 };
        var pauses = SpeechPauses.Find(Sound(store, clip), item, 25);
        // 0–0.5 is too short to bother; 5–5.3 is how people talk. 0.14 s stay at each side of a cut.
        Assert.Equal(2, pauses.Count);
        Assert.InRange(pauses[0].From, 1000 + 53, 1000 + 55);
        Assert.InRange(pauses[0].To, 1000 + 70, 1000 + 72);
        Assert.InRange(pauses[1].From, 1000 + 178, 1000 + 180);
        Assert.Equal(1200, pauses[1].To);

        // The same clip twice as fast and starting later.
        (item.Start, item.Length, item.Speed) = (25, 80, 2);
        var fast = SpeechPauses.Find(Sound(store, clip), item, 25, longerThan: 0.3);
        Assert.InRange(fast[0].From, 1000 + 15, 1000 + 17);
    }

    [FfmpegFact]
    public void A_steady_sound_has_no_pauses()
    {
        using var store = new PcmStore();
        var clip = TestMedia.Clip(TestMedia.StereoTone());
        Assert.Empty(SpeechPauses.Find(Sound(store, clip), new AudioTrackItem { ClipId = clip.Id, Length = 125 }, 25));
    }

    [FfmpegFact]
    public async Task Clips_are_brought_to_the_same_loudness()
    {
        using var store = new PcmStore();
        var clips = new[] { TestMedia.Clip(TestMedia.StereoTone()), TestMedia.Clip(TestMedia.Make("quiet.wav", "-f lavfi -i sine=f=700:r=48000:d=4 -af volume=-24dB -c:a pcm_s16le")) };
        var items = clips.Select(c => new AudioTrackItem { ClipId = c.Id, Length = 90, Volume = 0.7 }).ToArray();
        items[0].VolumeKeyframes.Set(0, 0.2);
        Assert.Equal(2, await ClipLoudness.MatchAsync(items, i => clips.First(c => c.Id == i.ClipId), store, 25));
        Assert.Empty(items[0].VolumeKeyframes.Keys);
        foreach (var (item, clip) in items.Zip(clips))
        {
            double heard = ClipLoudness.Measure(Sound(store, clip), item, 0, 25)!.Value + Decibels.FromGain(item.Volume);
            // The quiet one can only be raised twelve decibels.
            if (item.Volume < 3.99) Assert.Equal(ClipLoudness.Target, heard, 1);
            else Assert.True(heard < ClipLoudness.Target);
        }
        var silent = TestMedia.Clip(TestMedia.Make("silent.wav", "-f lavfi -i anullsrc=r=48000:cl=stereo -t 2 -c:a pcm_s16le"));
        Assert.Null(ClipLoudness.Measure(Sound(store, silent), new AudioTrackItem { ClipId = silent.Id, Length = 50 }, 0, 25));
    }

    // ── Decibels ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("-6 dB", -6.0)]
    [InlineData("−3,5", -3.5)]
    [InlineData("+2.5db", 2.5)]
    [InlineData("0", 0.0)]
    [InlineData("−∞ dB", Decibels.Silence)]
    [InlineData("off", Decibels.Silence)]
    [InlineData("loud", null)]
    [InlineData("", null)]
    public void Volumes_are_read_as_they_are_written(string text, double? decibels) => Assert.Equal(decibels, Decibels.Parse(text));

    [Fact]
    public void Decibels_and_gains()
    {
        Assert.Equal(0.5012, Decibels.ToGain(-6), 4);
        Assert.Equal(0, Decibels.ToGain(-80));
        Assert.Equal(6.0206, Decibels.FromGain(2), 4);
        Assert.Equal(Decibels.Silence, Decibels.FromGain(0));
        foreach (double value in new[] { -30.5, -6, 0, 3.2 })
            Assert.Equal(value, Decibels.Parse(Decibels.Format(value)));
        Assert.Equal("−∞ dB", Decibels.Format(-70));
        Assert.Equal($"−{23:0.0} LUFS", Decibels.Lufs(-23));
    }

    // ── Recording ───────────────────────────────────────────────────────────

    private static List<double> Levels(params (double Seconds, double Decibels)[] parts) => parts.SelectMany(p => Enumerable.Repeat(p.Decibels, (int)Math.Round(p.Seconds * VoiceRecorder.LevelsPerSecond))).ToList();

    [Fact]
    public void A_recording_is_trimmed_to_the_voice_and_not_to_the_click_of_the_mouse()
    {
        var (start, end) = VoiceRecorder.FindVoice(Levels((0.3, -70), (0.04, -12), (0.66, -70), (2, -20), (0.5, -65), (1, -22), (0.9, -70), (0.03, -10), (0.17, -70)), out bool isSilent);
        Assert.False(isSilent);
        Assert.InRange(start, 0.86, 0.9);
        Assert.InRange(end, 4.7, 4.8);
    }

    [Fact]
    public void Silence_and_a_noisy_street_are_not_trimmed()
    {
        Assert.Equal((0, 4), VoiceRecorder.FindVoice(Levels((4, -75)), out bool isSilent));
        Assert.True(isSilent);
        Assert.Equal((0, 4), VoiceRecorder.FindVoice(Levels((2, -20), (2, -24)), out isSilent));
        Assert.False(isSilent);
    }

    /// <summary>Hands over a file at the speed at which a microphone would, only on the left as many interfaces do.</summary>
    private sealed class FakeMicrophone(string file) : IWaveIn
    {
        private volatile bool _isOn;
        public WaveFormat WaveFormat { get; set; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        public event EventHandler<WaveInEventArgs>? DataAvailable;
        public event EventHandler<StoppedEventArgs>? RecordingStopped;

        public void StartRecording()
        {
            _isOn = true;
            new Thread(() =>
            {
                using var reader = new AudioFileReader(file);
                var source = new MonoToStereoSampleProvider(reader);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var block = new float[960 * 2];
                for (long sent = 0; _isOn;)
                {
                    int n = source.Read(block, 0, block.Length);
                    Array.Clear(block, n, block.Length - n);
                    for (int i = 0; i < block.Length; i += 2) block[i + 1] = 0;
                    var bytes = new byte[block.Length * 4];
                    Buffer.BlockCopy(block, 0, bytes, 0, bytes.Length);
                    sent += 960;
                    while (_isOn && clock.Elapsed.TotalSeconds * 4 < sent / 48000.0) Thread.Sleep(1);
                    if (_isOn) DataAvailable?.Invoke(this, new WaveInEventArgs(bytes, bytes.Length));
                }
                RecordingStopped?.Invoke(this, new StoppedEventArgs());
            }) { IsBackground = true }.Start();
        }

        public void StopRecording() => _isOn = false;
        public void Dispose() => _isOn = false;
    }

    [FfmpegFact]
    public void A_voice_only_on_one_side_is_noticed_and_kept_whole()
    {
        using var folder = new TemporaryFolder();
        using var recorder = new VoiceRecorder(_ => new FakeMicrophone(Voice()));
        recorder.Open("");
        Assert.Null(recorder.Finish());
        var enough = new ManualResetEventSlim();
        recorder.Advanced += seconds => { if (seconds >= 7.5) enough.Set(); };
        recorder.Start(folder["take.wav"]);
        Assert.True(enough.Wait(8000));
        var voice = recorder.Finish()!;
        recorder.Close();

        Assert.Equal((ChannelMode.Left, false, false), (voice.Channels, voice.IsClipped, voice.IsSilent));
        // It may have been listening for a moment before the recording started.
        Assert.InRange(voice.VoiceStart, 0.1, 0.45);
        Assert.InRange(voice.VoiceEnd - voice.VoiceStart, 6.7, 7);
        using var reader = new WaveFileReader(voice.File);
        Assert.Equal((48000, 2, 24), (reader.WaveFormat.SampleRate, reader.WaveFormat.Channels, reader.WaveFormat.BitsPerSample));
        Assert.Equal(voice.Seconds, reader.TotalTime.TotalSeconds, 2);
    }
}
