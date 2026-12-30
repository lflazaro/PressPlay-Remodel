using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using PressPlay.Audio;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Tests;

public class AudioTests
{
    private const int Rate = 48000;

    private static AudioMixer Mix(Project project)
    {
        var store = new PcmStore();
        return new AudioMixer(RenderTimeline.From(project), (media, variant, from, to) => store.GetAsync(media, variant, from, to).GetAwaiter().GetResult());
    }

    private static float[] Read(AudioMixer mixer, double from, double seconds)
    {
        var buffer = new float[(int)(seconds * Rate) * 2];
        mixer.Read((long)(from * Rate), buffer);
        return buffer;
    }

    private static double Rms(float[] stereo, int channel = 0)
    {
        double sum = 0;
        for (int i = channel; i < stereo.Length; i += 2)
            sum += stereo[i] * (double)stereo[i];
        return Math.Sqrt(sum / (stereo.Length / 2));
    }

    /// <summary>Strength of one frequency.</summary>
    private static double Tone(float[] stereo, int channel, double frequency)
    {
        double re = 0, im = 0;
        int n = stereo.Length / 2;
        for (int i = 0; i < n; i++)
        {
            double a = 2 * Math.PI * frequency * i / Rate;
            re += stereo[i * 2 + channel] * Math.Cos(a);
            im += stereo[i * 2 + channel] * Math.Sin(a);
        }
        return 2 * Math.Sqrt(re * re + im * im) / n;
    }

    private static Project WithAudio(ProjectClip clip, TrackRole role = TrackRole.Sync, params AudioTrackItem[] items)
    {
        var project = new Project { Fps = 25, Mix = { IsDuckingEnabled = false } };
        project.Clips.Add(clip);
        var track = project.AddTrack(TimelineTrackType.Audio, role);
        foreach (var item in items)
        {
            item.ClipId = clip.Id;
            track.Items.Add(item);
        }
        return project;
    }

    [FfmpegFact]
    public void Channels_and_pitch_survive_the_conversion()
    {
        var clip = TestMedia.Clip(TestMedia.StereoTone());
        var item = new AudioTrackItem { Length = 100 };
        var sound = Read(Mix(WithAudio(clip, items: item)), 1, 1);
        Assert.InRange(Tone(sound, 0, 400), 0.4, 0.6);
        Assert.InRange(Tone(sound, 1, 1000), 0.4, 0.6);
        Assert.True(Tone(sound, 0, 1000) < 0.002);
        Assert.True(Tone(sound, 1, 400) < 0.002);

        foreach (var (mode, left, right) in new[] { (ChannelMode.Left, 400, 400), (ChannelMode.Right, 1000, 1000) })
        {
            item.Channels = mode;
            sound = Read(Mix(WithAudio(clip, items: item)), 1, 1);
            Assert.InRange(Tone(sound, 0, left), 0.4, 0.6);
            Assert.InRange(Tone(sound, 1, right), 0.4, 0.6);
        }
        item.Channels = ChannelMode.Mono;
        sound = Read(Mix(WithAudio(clip, items: item)), 1, 1);
        Assert.InRange(Tone(sound, 0, 400), 0.2, 0.3);
        Assert.InRange(Tone(sound, 0, 1000), 0.2, 0.3);
    }

    private static List<double> Onsets(float[] stereo)
    {
        var result = new List<double>();
        int quiet = Rate;
        for (int i = 0; i < stereo.Length / 2; i++)
        {
            if (Math.Abs(stereo[i * 2]) > 0.1)
            {
                if (quiet > Rate / 10)
                    result.Add(i / (double)Rate);
                quiet = 0;
            }
            else
            {
                quiet++;
            }
        }
        return result;
    }

    [FfmpegFact]
    public void Sound_and_picture_start_together()
    {
        // The file flashes and beeps on every whole second, and AAC adds its own delay which must be undone.
        var clip = TestMedia.Clip(TestMedia.FlashAndBeep());
        var onsets = Onsets(Read(Mix(WithAudio(clip, items: new AudioTrackItem { Length = 150 })), 0, 6));
        Assert.Equal(6, onsets.Count);
        for (int i = 0; i < 6; i++)
            Assert.InRange(onsets[i] - i, -0.002, 0.004);
    }

    [FfmpegFact]
    public void Trimming_moving_and_speed_keep_the_sync()
    {
        var clip = TestMedia.Clip(TestMedia.FlashAndBeep());
        // From second 1.6 of the file, placed at second 2: beeps at 2.4, 3.4…
        var onsets = Onsets(Read(Mix(WithAudio(clip, items: new AudioTrackItem { Position = 50, Start = 40, Length = 60 })), 0, 6));
        Assert.Equal(2, onsets.Count);
        Assert.InRange(onsets[0], 2.398, 2.404);
        Assert.InRange(onsets[1], 3.398, 3.404);

        // Twice as fast: beeps every half second.
        onsets = Onsets(Read(Mix(WithAudio(clip, items: new AudioTrackItem { Length = 75, Speed = 2 })), 0, 3));
        Assert.Equal(6, onsets.Count);
        for (int i = 0; i < 6; i++)
            Assert.InRange(onsets[i] - i * 0.5, -0.03, 0.03);
    }

    [FfmpegFact]
    public void A_manual_delay_moves_the_sound()
    {
        var clip = TestMedia.Clip(TestMedia.FlashAndBeep());
        clip.AudioDelay = 0.2;
        var onsets = Onsets(Read(Mix(WithAudio(clip, items: new AudioTrackItem { Length = 100 })), 0, 4));
        Assert.InRange(onsets[0], 0.198, 0.204);
    }

    [FfmpegTheory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Processing_a_voice_does_not_shift_it(bool clean, bool disguise)
    {
        // Bursts of a harmonic-rich tone, long enough for the filters to let them through.
        var path = TestMedia.Make("bursts.wav", "-f lavfi -i aevalsrc='0.35*(sin(2*PI*180*t)+0.6*sin(2*PI*540*t)+0.4*sin(2*PI*900*t))*lt(mod(t\\,1)\\,0.4)':s=48000:d=6 -ac 2 -c:a pcm_s16le");
        var clip = TestMedia.Clip(path);
        var plain = Read(Mix(WithAudio(clip, items: new AudioTrackItem { Length = 150 })), 0, 6);
        var processed = Read(Mix(WithAudio(clip, items: new AudioTrackItem { Length = 150, CleanVoice = clean, DisguiseVoice = disguise })), 0, 6);
        Assert.InRange(Rms(processed), Rms(plain) * 0.2, Rms(plain) * 3);
        for (int second = 1; second < 6; second++)
        {
            double Energy(float[] s, double from, double to) => Rms(s[((int)(from * Rate) * 2)..((int)(to * Rate) * 2)]);
            // The middle of the burst sounds and the middle of the pause doesn't.
            Assert.True(Energy(processed, second + 0.1, second + 0.3) > 4 * Energy(processed, second + 0.6, second + 0.8), $"Second {second}");
            // Rise and fall within 60 ms of where they were.
            double peak = Energy(processed, second + 0.1, second + 0.3);
            Assert.True(Energy(processed, second - 0.12, second - 0.06) < peak * 0.5);
            Assert.True(Energy(processed, second + 0.06, second + 0.12) > peak * 0.4);
            Assert.True(Energy(processed, second + 0.48, second + 0.54) < peak * 0.6);
        }
        if (disguise)
            Assert.True(Tone(processed, 0, 180) < Tone(plain, 0, 180) * 0.35);
    }

    [FfmpegFact]
    public void Volume_automation_fades_and_mute()
    {
        var clip = TestMedia.Clip(TestMedia.StereoTone());
        double Level(AudioTrackItem item, double at) => Rms(Read(Mix(WithAudio(clip, items: item)), at, 0.05));
        double full = Level(new AudioTrackItem { Length = 100 }, 1);
        Assert.InRange(Level(new AudioTrackItem { Length = 100, Volume = 0.5 }, 1) / full, 0.49, 0.51);
        Assert.Equal(0, Level(new AudioTrackItem { Length = 100, IsMuted = true }, 1));
        Assert.Equal(0, Level(new AudioTrackItem { Length = 100, IsEnabled = false }, 1));

        var automated = new AudioTrackItem { Length = 100, Start = 10 };
        automated.VolumeKeyframes.Set(35, 1).Interpolation = KeyframeInterpolation.Linear;
        automated.VolumeKeyframes.Set(60, 0);
        Assert.InRange(Level(automated, 1.475) / full, 0.48, 0.52);
        Assert.Equal(0, Level(automated, 2.5));

        var faded = new AudioTrackItem { Length = 100, FadeInFrame = 50, FadeOutFrame = 50 };
        Assert.True(Level(faded, 0.1) < full * 0.05);
        Assert.InRange(Level(faded, 0.975) / full, 0.45, 0.55);
        Assert.InRange(Level(faded, 1.96) / full, 0.98, 1.01);
        Assert.True(Level(faded, 3.9) < full * 0.05);
    }

    [FfmpegFact]
    public void Splitting_a_clip_is_inaudible_and_cutting_does_not_click()
    {
        var clip = TestMedia.Clip(TestMedia.StereoTone());
        var whole = Read(Mix(WithAudio(clip, items: new AudioTrackItem { Length = 100 })), 0.5, 1);
        var split = Read(Mix(WithAudio(clip, items: new[] { new AudioTrackItem { Length = 25 }, new AudioTrackItem { Position = 25, Start = 25, Length = 75 } })), 0.5, 1);
        for (int i = 0; i < whole.Length; i++)
            Assert.Equal(whole[i], split[i], 5);

        // A clip that begins on a crest starts from silence anyway.
        var cut = Read(Mix(WithAudio(clip, items: new AudioTrackItem { Start = 0.0156, Length = 50 })), 0, 0.01);
        Assert.True(Math.Abs(cut[0]) < 0.001);
    }

    [FfmpegFact]
    public void Overlapping_clips_crossfade_without_a_dip()
    {
        // Two different tones, so that their energies add up.
        var clip = TestMedia.Clip(TestMedia.StereoTone());
        var a = new AudioTrackItem { Length = 75, Channels = ChannelMode.Left };
        var b = new AudioTrackItem { Position = 50, Length = 75, Channels = ChannelMode.Right };
        var mixer = Mix(WithAudio(clip, items: new[] { a, b }));
        double before = Rms(Read(mixer, 1, 0.2));
        for (double t = 2; t < 2.95; t += 0.1)
            Assert.InRange(Rms(Read(mixer, t, 0.1)) / before, 0.93, 1.07);
    }

    [FfmpegFact]
    public void Music_drops_under_the_voice_and_comes_back()
    {
        // Speech from second 4 to second 6.
        var voice = TestMedia.Clip(TestMedia.Make("speech.wav", "-f lavfi -i aevalsrc='0.4*sin(2*PI*300*t)*between(t\\,2\\,4)':s=48000:d=6 -ac 2 -c:a pcm_s16le"));
        var music = TestMedia.Clip(TestMedia.Make("music.wav", "-f lavfi -i sine=f=2000:r=48000:d=12 -ac 2 -c:a pcm_s16le"));
        var project = WithAudio(voice, TrackRole.Voice, new AudioTrackItem { Position = 50, Length = 150 });
        project.Clips.Add(music);
        project.AddTrack(TimelineTrackType.Audio, TrackRole.Music).Items.Add(new AudioTrackItem { ClipId = music.Id, Length = 300 });
        project.Mix.IsDuckingEnabled = true;
        project.Mix.DuckMusicDb = -20;

        var mixer = Mix(project);
        double Music(double at) => Tone(Read(mixer, at, 0.1), 0, 2000);
        double open = Music(1);
        // The clip is there from second 2, but nobody speaks until 4.
        Assert.InRange(Music(3) / open, 0.98, 1.02);
        Assert.InRange(Music(4.2) / open, 0.09, 0.11);
        Assert.InRange(Music(5.9) / open, 0.09, 0.11);
        Assert.InRange(Music(8.5) / open, 0.98, 1.02);

        project.Mix.IsDuckingEnabled = false;
        mixer = Mix(project);
        Assert.InRange(Music(5) / open, 0.98, 1.02);
    }

    [FfmpegFact]
    public void Mute_and_solo_apply_to_whole_tracks()
    {
        var clip = TestMedia.Clip(TestMedia.StereoTone());
        var project = WithAudio(clip, TrackRole.Voice, new AudioTrackItem { Length = 100, Channels = ChannelMode.Left });
        var other = project.AddTrack(TimelineTrackType.Audio, TrackRole.Music);
        other.Items.Add(new AudioTrackItem { ClipId = clip.Id, Length = 100, Channels = ChannelMode.Right });

        other.IsSolo = true;
        var sound = Read(Mix(project), 1, 0.5);
        Assert.True(Tone(sound, 0, 400) < 0.002 && Tone(sound, 0, 1000) > 0.4);
        other.IsSolo = false;
        other.IsMuted = true;
        sound = Read(Mix(project), 1, 0.5);
        Assert.True(Tone(sound, 0, 400) > 0.4 && Tone(sound, 0, 1000) < 0.002);
    }

    [Fact]
    public void Loudness_of_the_reference_signals()
    {
        // EBU Tech 3341, case 1: a 1 kHz stereo sine at -23 dBFS reads -23 LUFS.
        var meter = new LoudnessMeter();
        var tone = new float[Rate * 20 * 2];
        for (int i = 0; i < tone.Length / 2; i++)
            tone[i * 2] = tone[i * 2 + 1] = (float)(Math.Pow(10, -23 / 20.0) * Math.Sin(2 * Math.PI * 1000 * i / Rate));
        meter.Add(tone);
        var result = meter.Result();
        Assert.Equal(-23, result.Integrated, 1);
        Assert.Equal(-23, meter.Momentary, 1);
        Assert.Equal(-23, meter.ShortTerm, 1);
        Assert.InRange(result.TruePeak, -23.2, -22.8);
        Assert.True(result.Range < 0.1);

        Assert.True(new LoudnessMeter().Result().IsSilent);
    }

    [Fact]
    public void True_peak_sees_between_the_samples()
    {
        // A quarter of the sampling rate at 45° never has a sample on its crest: -3 dB off for a plain meter.
        var tone = new float[Rate * 2];
        for (int i = 0; i < Rate; i++)
            tone[i * 2] = (float)(0.5 * Math.Sin(Math.PI / 2 * i + Math.PI / 4));
        Assert.InRange(tone.Max(), 0.35, 0.36);
        var meter = new TruePeakMeter();
        meter.Add(tone);
        Assert.InRange(meter.Decibels, -6.5, -5.6);
    }

    [FfmpegFact]
    public async Task Agrees_with_the_meter_in_ffmpeg()
    {
        var path = TestMedia.Make("programme.wav", "-f lavfi -i anoisesrc=c=pink:r=48000:d=30:a=0.4:s=7 -f lavfi -i sine=f=330:r=48000:d=30 -filter_complex [0]volume='0.2+0.8*lt(mod(t\\,8)\\,5)':eval=frame[n];[1]volume=0.3[t];[n][t]amix=2:normalize=0,aformat=channel_layouts=stereo -c:a pcm_s16le");
        var clip = TestMedia.Clip(path);
        var mixer = Mix(WithAudio(clip, items: new AudioTrackItem { Length = 750 }));
        var ours = LoudnessMeter.Measure(mixer, 0, mixer.Duration);

        var log = (await FFmpeg.RunAsync(FFmpeg.RequireFfmpeg(), new[] { "-nostats", "-i", path, "-af", "ebur128=peak=true", "-f", "null", "-" })).Errors;
        var summary = log[log.LastIndexOf("Summary:", StringComparison.Ordinal)..];
        double Value(string name) => double.Parse(Regex.Match(summary, name + @":\s+(-?[\d.]+)").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.InRange(ours.Integrated - Value("I"), -0.15, 0.15);
        Assert.InRange(ours.Range - Value("LRA"), -0.6, 0.6);
        Assert.InRange(ours.TruePeak - Value("Peak"), -0.4, 0.4);
    }

    [Fact]
    public void The_limiter_never_lets_a_peak_through()
    {
        var random = new Random(4);
        var signal = new float[Rate * 2 * 3];
        for (int i = 0; i < signal.Length / 2; i++)
        {
            // Quiet tone with violent bursts.
            double level = (i / 9000) % 5 == 0 ? 2.5 : 0.2;
            signal[i * 2] = (float)(level * Math.Sin(i * 0.13 + random.NextDouble() * 0.2));
            signal[i * 2 + 1] = (float)(level * Math.Sin(i * 0.31));
        }
        var original = (float[])signal.Clone();
        var limiter = new Limiter(-1);
        for (int at = 0; at < signal.Length; at += 2000)
            limiter.Process(signal.AsSpan(at, Math.Min(2000, signal.Length - at)));

        var meter = new TruePeakMeter();
        meter.Add(signal);
        Assert.InRange(meter.Decibels, -1.6, -0.95);
        // Where nothing exceeds the ceiling the sound only comes out late, unchanged.
        int quiet = 9000 * 4 + 6000;
        Assert.Equal(original[quiet * 2], signal[(quiet + Limiter.Latency) * 2], 2);
    }

    [FfmpegFact]
    public void Waveforms_match_the_sound()
    {
        var clip = TestMedia.Clip(TestMedia.FlashAndBeep());
        using var store = new PcmStore();
        var media = RenderTimeline.From(WithAudio(clip)).Media[clip.Id];
        var audio = store.GetAsync(media, new AudioVariant(1, false, false), 0, 6).GetAwaiter().GetResult()!;
        Assert.InRange(audio.Range(2 * Rate, 2.04 * Rate).Max, 0.7, 0.9);
        Assert.InRange(audio.Range(2.5 * Rate, 2.6 * Rate).Max, 0, 0.02);
        Assert.InRange(audio.Range(2.001 * Rate, 2.002 * Rate).Min, -0.9, -0.6);
        Assert.True(audio.Peaks[250].Decibels < -60);
        Assert.InRange(audio.Peaks[201].Decibels, -6, -3);
    }

    [Fact]
    public void The_cache_keeps_the_newest_files()
    {
        var folder = Directory.CreateTempSubdirectory("pressplay-");
        try
        {
            for (int i = 0; i < 5; i++)
            {
                var file = Path.Combine(folder.FullName, $"{i}.pcm");
                File.WriteAllBytes(file, new byte[1000]);
                File.SetLastAccessTimeUtc(file, DateTime.UtcNow.AddDays(-i));
            }
            PcmStore.TrimCache(folder.FullName, 2500);
            Assert.Equal(new[] { "0.pcm", "1.pcm" }, folder.GetFiles().Select(f => f.Name).Order());
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
