using PressPlay.Audio;
using PressPlay.Editing;
using PressPlay.Media;
using PressPlay.Models;

namespace PressPlay.Captions;

/// <summary>
/// Turns a text that is already known, such as the script of a voice-over, into captions in time with the voice.
/// There is no speech recognition: the text is spread over the moments in which somebody is speaking, and the
/// changes of caption are taken to the pauses that are nearest.
/// </summary>
public static class ScriptAligner
{
    private const double ShortestPause = 0.18, Linger = 0.25, LongestLinger = 1.5;

    /// <param name="speech">Stretches with voice, in seconds and in order.</param>
    public static List<Subtitle> Align(string text, IReadOnlyList<(double From, double To)> speech)
    {
        var result = new List<Subtitle>();
        var pieces = CaptionRules.Divide(text);
        double spoken = speech.Sum(s => s.To - s.From);
        if (pieces.Count == 0 || spoken <= 0)
            return result;

        // A pause is known by the amount of speech that goes before it.
        var pauses = new List<(double Spoken, double From, double To)>();
        double sum = 0;
        for (int i = 0; i + 1 < speech.Count; i++)
        {
            sum += speech[i].To - speech[i].From;
            if (speech[i + 1].From - speech[i].To >= ShortestPause)
                pauses.Add((sum, speech[i].To, speech[i + 1].From));
        }

        double total = pieces.Sum(WeightOf), before = 0, from = speech[0].From;
        int used = 0;
        for (int i = 0; i < pieces.Count; i++)
        {
            before += WeightOf(pieces[i]);
            double boundary = before / total * spoken, to, next;
            if (i == pieces.Count - 1)
                (to, next) = (speech[^1].To, speech[^1].To);
            else
            {
                // The end of a sentence almost always has a pause; the middle of one, only if it is very near.
                double reach = EndsSentence(pieces[i]) ? 1.3 : 0.5;
                int nearest = -1;
                for (int p = used; p < pauses.Count; p++)
                    if (Math.Abs(pauses[p].Spoken - boundary) <= reach && pauses[p].From > from + 0.5 && (nearest < 0 || Cost(p) < Cost(nearest)))
                        nearest = p;
                double Cost(int p) => Math.Abs(pauses[p].Spoken - boundary) - Math.Min(0.6, pauses[p].To - pauses[p].From) * 0.8;
                if (nearest >= 0)
                {
                    (to, next) = (pauses[nearest].From, pauses[nearest].To);
                    used = nearest + 1;
                    // What was estimated from here on starts from this certainty.
                    double left = pieces.Skip(i + 1).Sum(WeightOf), leftSpoken = spoken - pauses[nearest].Spoken;
                    if (left > 0 && leftSpoken > 0)
                    {
                        total = left * spoken / leftSpoken;
                        before = total - left;
                    }
                }
                else
                    to = next = TimeAt(speech, boundary);
            }
            // It stays a moment after the last word, longer if it needs it to be read, unless the next one is already there.
            double end = Math.Max(to + Linger, Math.Min(to + LongestLinger, from + CaptionRules.SecondsFor(pieces[i])));
            if (i < pieces.Count - 1) end = Math.Min(end, Math.Max(to, next));
            if (end > from + 0.05)
                result.Add(new Subtitle(from, end, pieces[i]));
            from = Math.Max(from, next);
        }
        return result;
    }

    /// <summary>Reading a figure takes longer than its characters suggest.</summary>
    private static double WeightOf(string text) => text.Sum(c => char.IsDigit(c) ? 3.0 : char.IsLetter(c) ? 1.0 : c is '%' or '€' or '$' ? 5.0 : 0.25);

    private static bool EndsSentence(string text) => text.TrimEnd('"', '”', '»', ' ') is { Length: > 0 } t && t[^1] is '.' or '?' or '!' or '…' or ':';

    private static double TimeAt(IReadOnlyList<(double From, double To)> speech, double spoken)
    {
        foreach (var (from, to) in speech)
        {
            if (spoken <= to - from)
                return from + spoken;
            spoken -= to - from;
        }
        return speech[^1].To;
    }

    /// <summary>
    /// When there is somebody speaking between two frames, in seconds of the timeline: the voice-over if there is
    /// one, and otherwise the sound of the interviews.
    /// </summary>
    public static async Task<List<(double From, double To)>> SpeechAsync(Project project, PcmStore store, int from, int to, IEnumerable<MediaTrackItem>? only = null)
    {
        bool IsHeard(MediaTrackItem i) => i.IsEnabled && !i.IsMuted && i.Volume > 0.001 && i.Speed > 0 && i.Overlaps(from, to) && project.ClipOf(i) is { IsOffline: false, Info.HasAudio: true };
        List<MediaTrackItem> On(Func<Track, bool> which) => project.Tracks.Where(t => !t.IsMuted && which(t)).SelectMany(t => t.Items).OfType<MediaTrackItem>().Where(IsHeard).ToList();
        var items = only?.Where(IsHeard).ToList() ?? On(t => t.Role == TrackRole.Voice);
        if (items.Count == 0) items = On(t => t.Role == TrackRole.Sync);
        if (items.Count == 0) items = On(t => t.Role == TrackRole.Picture && t.IsVideo);

        var speech = new List<(double From, double To)>();
        foreach (var item in items.OrderBy(i => i.Position))
        {
            var clip = project.ClipOf(item)!;
            double first = FrameRates.ToSeconds(item.Start, project.Fps), last = FrameRates.ToSeconds(item.SourceEnd, project.Fps);
            if (await store.GetAsync(MediaLibrary.Describe(clip), new AudioVariant(1, item.CleanVoice, false), first, last) is not { } sound)
                continue;
            var silences = await Task.Run(() => SpeechPauses.Find(sound, item, project.Fps, ShortestPause, 0.02));
            int at = Math.Max(from, item.Position), end = Math.Min(to, item.EndPosition);
            foreach (var (a, b) in silences)
            {
                Add(at, Math.Min(a, end));
                at = Math.Max(at, b);
            }
            Add(at, end);
        }
        return speech;

        void Add(int a, int b)
        {
            double begins = FrameRates.ToSeconds(a, project.Fps), ends = FrameRates.ToSeconds(b, project.Fps);
            if (speech.Count > 0) begins = Math.Max(begins, speech[^1].To);
            // Breaths and clicks aren't words.
            if (ends - begins >= 0.12)
                speech.Add((begins, ends));
        }
    }
}
