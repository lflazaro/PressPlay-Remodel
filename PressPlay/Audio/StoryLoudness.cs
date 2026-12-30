using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Audio;

/// <summary>Loudness of the whole story, as it would be exported.</summary>
public static class StoryLoudness
{
    public static Task<LoudnessResult> MeasureAsync(Project project, PcmStore store, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        // What the story is now; it may be edited meanwhile.
        var timeline = RenderTimeline.From(project, forExport: true);
        return Task.Run(() =>
        {
            var mixer = new AudioMixer(timeline, (media, variant, from, to) => store.GetAsync(media, variant, from, to).WaitAsync(cancel).GetAwaiter().GetResult());
            var meter = new LoudnessMeter();
            var buffer = new float[AudioMixer.SampleRate / 5 * 2];
            long end = mixer.Duration;
            for (long at = 0; at < end; at += buffer.Length / 2)
            {
                cancel.ThrowIfCancellationRequested();
                var part = buffer.AsSpan(0, (int)Math.Min(buffer.Length, (end - at) * 2));
                mixer.Read(at, part);
                meter.Add(part);
                progress?.Report((double)at / end);
            }
            return meter.Result();
        }, cancel);
    }
}
