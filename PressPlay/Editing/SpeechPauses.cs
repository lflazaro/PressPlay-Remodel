using PressPlay.Audio;
using PressPlay.Models;

namespace PressPlay.Editing;

/// <summary>Finds the silences in a voice, to take the air out of an interview or a voice-over.</summary>
public static class SpeechPauses
{
    /// <summary>
    /// Silent stretches of a clip in timeline frames. The threshold adapts to each recording: halfway, in
    /// decibels, between its background noise and its voice, so it works both in a studio and on a street.
    /// </summary>
    /// <param name="longerThan">Shorter pauses are part of how people talk.</param>
    /// <param name="keep">Silence left at each side of the cut, in seconds.</param>
    public static List<(int From, int To)> Find(PcmAudio sound, MediaTrackItem item, double fps, double longerThan = 0.55, double keep = 0.14)
    {
        var result = new List<(int, int)>();
        if (item.Speed <= 0)
            return result;
        double perFrame = 1 / FrameRates.Exact(fps);
        double from = item.Start * perFrame, to = item.SourceEnd * perFrame;
        int first = PeakAt(sound, from), last = Math.Min(sound.Peaks.Length, PeakAt(sound, to));
        if (last - first < PcmAudio.PeaksPerSecond)
            return result;

        var levels = new double[last - first];
        for (int i = 0; i < levels.Length; i++)
            levels[i] = sound.Peaks[first + i].Decibels;
        var sorted = levels.Order().ToArray();
        double noise = sorted[sorted.Length / 12], voice = sorted[sorted.Length * 9 / 10];
        // Music, or somebody who never stops: there are no pauses to look for.
        if (voice - noise < 9)
            return result;
        double threshold = Math.Clamp(noise + (voice - noise) * 0.42, voice - 34, voice - 9);

        int start = -1, loud = 0;
        for (int i = 0; i <= levels.Length; i++)
        {
            bool isSilent = i < levels.Length && levels[i] < threshold;
            if (isSilent)
            {
                if (start < 0) start = i;
                loud = 0;
            }
            else if (start >= 0)
            {
                // A click of a few hundredths of a second doesn't end a pause.
                if (i < levels.Length && ++loud <= 3)
                    continue;
                int end = i - Math.Max(0, loud - 1);
                Add(start, end);
                start = -1;
                loud = 0;
            }
        }
        return result;

        void Add(int a, int b)
        {
            double begins = a / (double)PcmAudio.PeaksPerSecond / item.Speed, ends = b / (double)PcmAudio.PeaksPerSecond / item.Speed;
            if (ends - begins < longerThan)
                return;
            // The edges of the clip need no margin.
            int cutFrom = item.Position + FrameRates.ToFramesCeiling(a == 0 ? 0 : begins + keep, fps), cutTo = item.Position + FrameRates.ToFrames(ends - (b >= levels.Length ? 0 : keep), fps);
            if (cutTo - cutFrom >= 2)
                result.Add((cutFrom, Math.Min(cutTo, item.EndPosition)));
        }
    }

    private static int PeakAt(PcmAudio sound, double sourceSeconds) => Math.Clamp((int)(sound.SampleAt(sourceSeconds) / PcmAudio.SampleRate * PcmAudio.PeaksPerSecond), 0, sound.Peaks.Length);
}
