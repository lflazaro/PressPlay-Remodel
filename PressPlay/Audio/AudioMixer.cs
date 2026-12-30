using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Audio;

/// <summary>
/// The sound of the programme. Any stretch can be asked for in any order and always gives the same samples,
/// so playback, scrubbing, loudness analysis and export all hear exactly the same mix. Immutable once built.
/// </summary>
public sealed unsafe class AudioMixer
{
    public const int SampleRate = PcmAudio.SampleRate;

    /// <summary>What gives way to what when several things sound at once.</summary>
    private enum Priority { Background, Clip, Voice }

    private sealed class Clip
    {
        public required PcmAudio Audio;
        public required MediaTrackItem Item;
        public required Priority Priority;
        public long Start, End;
        /// <summary>Position in <see cref="Audio"/> of the first sample.</summary>
        public double Offset;
        public float Gain;
        public int FadeIn, FadeOut;
        /// <summary>Overlap with the neighbours on the same track.</summary>
        public int CrossIn, CrossOut;
    }

    private const int Step = SampleRate / PcmAudio.PeaksPerSecond;

    /// <summary>Removes the click of a waveform that is cut in the middle. Too short to be heard as a fade.</summary>
    private const int EdgeFade = 160;

    private readonly Clip[] _clips;
    private readonly long _longest;
    private readonly float _master;
    private readonly double _samplesPerFrame;
    private readonly float[]? _duckClips;
    private readonly float[]? _duckBackground;

    public long Duration { get; }

    /// <summary>Some sound is still being prepared and plays as silence for now.</summary>
    public bool IsIncomplete { get; private set; }

    public AudioMixer(RenderTimeline timeline, Func<RenderMedia, AudioVariant, double, double, PcmAudio?> source)
    {
        _samplesPerFrame = timeline.SecondsPerFrame * SampleRate;
        _master = (float)Math.Clamp(timeline.Mix.MasterVolume, 0, 4);
        Duration = Sample(timeline.Duration);

        var clips = new List<Clip>();
        foreach (var track in timeline.Tracks)
        {
            if (!track.IsAudible || track.Type == TimelineTrackType.Caption)
                continue;
            var priority = track.Role switch
            {
                TrackRole.Voice => Priority.Voice,
                TrackRole.Music or TrackRole.Ambience => Priority.Background,
                _ => Priority.Clip
            };

            Clip? previous = null;
            MediaTrackItem? previousItem = null;
            foreach (var any in track.Items)
            {
                if (any is not MediaTrackItem { IsEnabled: true } item || (item is TrackItem { IsImage: true }))
                    continue;
                var clip = Compile(item, track, priority, timeline, source);

                // Two clips that overlap cross-fade, like their pictures do.
                if (previousItem is not null && previousItem.EndPosition > item.Position)
                {
                    int overlap = (int)(Sample(Math.Min(previousItem.EndPosition, item.EndPosition)) - Sample(item.Position));
                    if (previous is not null) previous.CrossOut = overlap;
                    if (clip is not null) clip.CrossIn = overlap;
                }
                else if (previous is not null && clip is not null && IsSeamless(previousItem!, item))
                {
                    previous.FadeOut = clip.FadeIn = 0;
                }

                if (clip is not null)
                    clips.Add(clip);
                previous = clip;
                previousItem = item;
            }
        }

        _clips = clips.OrderBy(c => c.Start).ToArray();
        _longest = _clips.Length == 0 ? 0 : _clips.Max(c => c.End - c.Start);

        if (timeline.Mix.IsDuckingEnabled)
        {
            int steps = (int)(Duration / Step) + 2;
            var voice = Activity(steps, Priority.Voice, -46);
            var speech = Activity(steps, Priority.Clip, -38);
            for (int i = 0; i < steps; i++)
                speech[i] |= voice[i];
            if (_clips.Any(c => c.Priority == Priority.Clip) && voice.Contains(true))
                _duckClips = Envelope(voice, timeline.Mix.DuckClipsDb);
            if (_clips.Any(c => c.Priority == Priority.Background) && speech.Contains(true))
                _duckBackground = Envelope(speech, timeline.Mix.DuckMusicDb);
        }
    }

    private long Sample(double frame) => (long)Math.Round(frame * _samplesPerFrame);

    private Clip? Compile(MediaTrackItem item, RenderTrack track, Priority priority, RenderTimeline timeline, Func<RenderMedia, AudioVariant, double, double, PcmAudio?> source)
    {
        if (item.IsMuted || item.Speed <= 0 || timeline.MediaOf(item) is not { IsAvailable: true, Info.HasAudio: true } media)
            return null;

        // Clip positions count from the first picture; sound counts from the start of the file.
        double shift = media.Info.VideoStartOffset - media.AudioDelay;
        double from = item.Start * timeline.SecondsPerFrame + shift, to = item.SourceEnd * timeline.SecondsPerFrame + shift;
        var audio = source(media, AudioVariant.Of(item), from, to);
        if (audio is null)
        {
            IsIncomplete = true;
            return null;
        }

        long start = Sample(item.Position), end = Sample(item.EndPosition);
        return new Clip
        {
            Audio = audio,
            Item = item,
            Priority = priority,
            Start = start,
            End = end,
            Offset = audio.SampleAt(from),
            Gain = (float)(Math.Clamp(item.Volume, 0, 8) * Math.Clamp(track.Volume, 0, 8) / 32768),
            FadeIn = Math.Max(EdgeFade, (int)Sample(item.FadeInFrame)),
            FadeOut = Math.Max(EdgeFade, (int)Sample(item.FadeOutFrame))
        };
    }

    /// <summary>The second clip continues exactly where the first one stops, as after a split.</summary>
    private static bool IsSeamless(MediaTrackItem a, MediaTrackItem b) =>
        a.ClipId == b.ClipId && a.EndPosition == b.Position && Math.Abs(a.SourceEnd - b.Start) < 0.01 && a.Speed == b.Speed &&
        a.FadeOutFrame == 0 && b.FadeInFrame == 0 && a.CleanVoice == b.CleanVoice && a.DisguiseVoice == b.DisguiseVoice;

    // ── Ducking ─────────────────────────────────────────────────────────────

    /// <summary>Hundredths of a second in which something of a priority is really sounding, not just present.</summary>
    private bool[] Activity(int steps, Priority priority, double threshold)
    {
        var active = new bool[steps];
        foreach (var clip in _clips)
        {
            if (clip.Priority != priority || clip.Gain <= 0)
                continue;
            double level = threshold - 20 * Math.Log10(clip.Gain * 32768);
            var peaks = clip.Audio.Peaks;
            int first = (int)(clip.Start / Step), last = Math.Min(steps - 1, (int)(clip.End / Step));
            for (int i = first; i <= last; i++)
            {
                long at = (long)((clip.Offset + ((long)i * Step - clip.Start)) / Step);
                if (at >= 0 && at < peaks.Length && peaks[at].Decibels > level)
                    active[i] = true;
            }
        }
        return active;
    }

    /// <summary>
    /// Gain over time: goes down just before somebody speaks, stays down through the pauses between
    /// sentences and comes back gently.
    /// </summary>
    private static float[] Envelope(bool[] active, double decibels)
    {
        const int before = 18, hold = 90, attack = 16, release = 55;
        int n = active.Length;
        var target = new bool[n];
        int until = -1;
        for (int i = 0; i < n; i++)
        {
            // A single spike, such as a knock on the table, isn't speech.
            if (active[i] && ((i > 0 && active[i - 1]) || (i + 1 < n && active[i + 1])))
            {
                for (int k = Math.Max(until + 1, i - before); k < i; k++)
                    target[k] = true;
                until = i + hold;
            }
            if (i <= until)
                target[i] = true;
        }

        var gain = new float[n];
        double amount = 0;
        for (int i = 0; i < n; i++)
        {
            amount = Math.Clamp(amount + (target[i] ? 1.0 / attack : -1.0 / release), 0, 1);
            double smooth = amount * amount * (3 - 2 * amount);
            gain[i] = (float)Math.Pow(10, Math.Min(0, decibels) * smooth / 20);
        }
        return gain;
    }

    private static float Duck(float[]? envelope, long sample)
    {
        if (envelope is null || sample < 0)
            return 1;
        long i = sample / Step;
        if (i + 1 >= envelope.Length)
            return envelope[^1];
        float t = (sample - i * Step) / (float)Step;
        return envelope[i] + (envelope[i + 1] - envelope[i]) * t;
    }

    // ── Mixing ──────────────────────────────────────────────────────────────

    /// <summary>Fills a buffer of left/right pairs starting at a sample of the programme.</summary>
    public void Read(long start, Span<float> buffer)
    {
        buffer.Clear();
        int count = buffer.Length / 2;
        long end = start + count;

        // Clips are sorted by start: skip the ones that can't have reached this far.
        int lo = 0, hi = _clips.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_clips[mid].Start < start - _longest) lo = mid + 1;
            else hi = mid;
        }

        fixed (float* output = buffer)
            for (int i = lo; i < _clips.Length && _clips[i].Start < end; i++)
                if (_clips[i].End > start)
                    Add(_clips[i], start, count, output);
    }

    private void Add(Clip clip, long start, int count, float* output)
    {
        long from = Math.Max(start, clip.Start), to = Math.Min(start + count, clip.End);
        var channels = clip.Item.Channels;
        short* data = clip.Audio.Data;
        long available = clip.Audio.Frames;

        // Gains change slowly, so they are worked out every few milliseconds and interpolated.
        const int block = 240;
        long at = from;
        float gain = GainAt(clip, at);
        while (at < to)
        {
            long next = Math.Min(to, (at / block + 1) * block);
            float target = GainAt(clip, next);
            int n = (int)(next - at);
            float step = (target - gain) / n;

            long s = (long)Math.Round(clip.Offset) + (at - clip.Start);
            float* o = output + (at - start) * 2;
            float g = gain;
            for (int i = 0; i < n; i++, s++, o += 2, g += step)
            {
                if ((ulong)s >= (ulong)available)
                    continue;
                float l = data[s * 2], r = data[s * 2 + 1];
                switch (channels)
                {
                    case ChannelMode.Left: r = l; break;
                    case ChannelMode.Right: l = r; break;
                    case ChannelMode.Mono: l = r = (l + r) * 0.5f; break;
                }
                o[0] += l * g;
                o[1] += r * g;
            }

            gain = target;
            at = next;
        }
    }

    private float GainAt(Clip clip, long sample)
    {
        long into = sample - clip.Start, left = clip.End - sample;
        float gain = clip.Gain * _master;

        if (clip.CrossIn > 0)
            gain *= into < clip.CrossIn ? MathF.Sin(MathF.PI / 2 * into / clip.CrossIn) : 1;
        else if (into < clip.FadeIn)
            gain *= Curve((float)into / clip.FadeIn, clip.FadeIn);

        if (clip.CrossOut > 0)
            gain *= left < clip.CrossOut ? MathF.Sin(MathF.PI / 2 * Math.Max(0, left) / clip.CrossOut) : 1;
        else if (left < clip.FadeOut)
            gain *= Curve(Math.Max(0, (float)left) / clip.FadeOut, clip.FadeOut);

        var curve = clip.Item.VolumeKeyframes;
        if (curve.Count > 0)
        {
            double frame = clip.Item.SourceFrameAt(sample / _samplesPerFrame);
            gain *= (float)Math.Clamp(curve.Evaluate(frame, 1), 0, 8);
        }

        return clip.Priority switch
        {
            Priority.Clip => gain * Duck(_duckClips, sample),
            Priority.Background => gain * Duck(_duckBackground, sample),
            _ => gain
        };
    }

    /// <summary>A long fade follows the ear; the anti-click ones are plain ramps.</summary>
    private static float Curve(float t, int length) => length <= EdgeFade ? t : t * t * (3 - 2 * t);

    /// <summary>Gain applied to music at a moment, for tests and for drawing.</summary>
    public (float Clips, float Background) DuckingAt(long sample) => (Duck(_duckClips, sample), Duck(_duckBackground, sample));

    /// <summary>
    /// Rounds off what would clip in the speakers. The export doesn't use it; it has a proper limiter.
    /// </summary>
    public static void SoftClip(Span<float> buffer)
    {
        const float knee = 0.85f;
        for (int i = 0; i < buffer.Length; i++)
        {
            float v = buffer[i], a = Math.Abs(v);
            if (a > knee)
                buffer[i] = Math.Sign(v) * (knee + (1 - knee) * MathF.Tanh((a - knee) / (1 - knee)));
        }
    }
}
