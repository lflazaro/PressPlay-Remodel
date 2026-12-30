using PressPlay.Media;
using PressPlay.Models;

namespace PressPlay.Audio;

/// <summary>Sets the volume of clips by how loud they are heard, not by their peaks.</summary>
public static class ClipLoudness
{
    /// <summary>Where speech sits in a programme before the final adjustment, in LUFS.</summary>
    public const double Target = -23;

    /// <summary>Changes the volume of each item. Returns how many had something to measure.</summary>
    public static async Task<int> MatchAsync(IEnumerable<MediaTrackItem> items, Func<MediaTrackItem, ProjectClip> clipOf, PcmStore store, double fps, double target = Target)
    {
        int changed = 0;
        foreach (var item in items)
        {
            var clip = clipOf(item);
            var sound = await store.GetAsync(MediaLibrary.Describe(clip), new AudioVariant(1, item.CleanVoice, false), 0, clip.Info.Duration);
            if (sound is null || await Task.Run(() => Measure(sound, item, clip.AudioDelay, fps)) is not { } loudness)
                continue;
            // Quiet recordings are raised only as far as the noise behind them allows.
            item.Volume = Math.Round(Math.Clamp(Math.Pow(10, (target - loudness) / 20), 0.05, 4), 3);
            item.VolumeKeyframes = new KeyframeCurve();
            changed++;
        }
        return changed;
    }

    /// <summary>Loudness of the part an item uses, or null if it is silent.</summary>
    internal static unsafe double? Measure(PcmAudio sound, MediaTrackItem item, double delay, double fps)
    {
        const int Block = 4800;
        double from = FrameRates.ToSeconds(item.Start, fps) - delay, to = FrameRates.ToSeconds(item.SourceEnd, fps) - delay;
        long first = Math.Clamp((long)sound.SampleAt(from), 0, sound.Frames), last = Math.Clamp((long)sound.SampleAt(to), first, sound.Frames);
        var meter = new LoudnessMeter();
        var buffer = new float[Block * 2];
        for (long at = first; at < last; at += Block)
        {
            int count = (int)Math.Min(Block, last - at) * 2;
            for (int i = 0; i < count; i++)
                buffer[i] = sound.Data[at * 2 + i] / 32768f;
            meter.Add(buffer.AsSpan(0, count));
        }
        GC.KeepAlive(sound);
        double result = meter.Result().Integrated;
        return double.IsFinite(result) && result > -60 ? result : null;
    }
}
