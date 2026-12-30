namespace PressPlay.Audio;

/// <summary>What a loudness meter shows. Levels in LUFS and dBTP; negative infinity means silence.</summary>
public readonly record struct LoudnessResult(double Integrated, double MaxMomentary, double MaxShortTerm, double Range, double TruePeak)
{
    public static readonly LoudnessResult Silence = new(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity, 0, double.NegativeInfinity);
    public bool IsSilent => double.IsNegativeInfinity(Integrated);
}

/// <summary>
/// Loudness as broadcasters measure it: ITU-R BS.1770-4 with the gating and time windows of EBU R 128.
/// Takes 48 kHz stereo.
/// </summary>
public sealed class LoudnessMeter
{
    /// <summary>Second-order filter, transposed direct form II.</summary>
    private struct Biquad(double b0, double b1, double b2, double a1, double a2)
    {
        private double _z1, _z2;

        public double Process(double x)
        {
            double y = b0 * x + _z1;
            _z1 = b1 * x - a1 * y + _z2;
            _z2 = b2 * x - a2 * y;
            return y;
        }
    }

    // Coefficients of the standard: a shelf for the effect of the head and a high-pass.
    private static Biquad Shelf() => new(1.53512485958697, -2.69169618940638, 1.19839281085285, -1.69065929318241, 0.73248077421585);
    private static Biquad HighPass() => new(1.0, -2.0, 1.0, -1.99004745483398, 0.99007225036621);

    private const int Hop = 4800; // 100 ms

    private Biquad _shelfL = Shelf(), _shelfR = Shelf(), _highL = HighPass(), _highR = HighPass();
    private readonly List<double> _hops = new();
    private double _energy;
    private int _inHop;
    private readonly TruePeakMeter _peak = new();

    /// <summary>Loudness of the last 400 ms.</summary>
    public double Momentary => ToLufs(Mean(_hops.Count - 4, 4));

    /// <summary>Loudness of the last three seconds.</summary>
    public double ShortTerm => ToLufs(Mean(_hops.Count - 30, 30));

    public double TruePeak => _peak.Decibels;

    public void Add(ReadOnlySpan<float> stereo)
    {
        for (int i = 0; i + 1 < stereo.Length; i += 2)
        {
            double l = _highL.Process(_shelfL.Process(stereo[i])), r = _highR.Process(_shelfR.Process(stereo[i + 1]));
            _energy += l * l + r * r;
            if (++_inHop == Hop)
            {
                _hops.Add(_energy / Hop);
                _energy = 0;
                _inHop = 0;
            }
        }
        _peak.Add(stereo);
    }

    private double Mean(int first, int count)
    {
        if (first < 0)
            return 0;
        double sum = 0;
        for (int i = first; i < first + count; i++)
            sum += _hops[i];
        return sum / count;
    }

    private static double ToLufs(double energy) => energy <= 0 ? double.NegativeInfinity : -0.691 + 10 * Math.Log10(energy);

    private static double ToEnergy(double lufs) => Math.Pow(10, (lufs + 0.691) / 10);

    public LoudnessResult Result()
    {
        var momentary = new List<double>();
        for (int i = 0; i + 4 <= _hops.Count; i++)
            momentary.Add(Mean(i, 4));
        var shortTerm = new List<double>();
        for (int i = 0; i + 30 <= _hops.Count; i++)
            shortTerm.Add(Mean(i, 30));

        // Silence doesn't count, and neither do passages much quieter than the rest.
        double integrated = Gated(momentary, -10);
        return new LoudnessResult(integrated, ToLufs(momentary.DefaultIfEmpty(0).Max()), ToLufs(shortTerm.DefaultIfEmpty(0).Max()), RangeOf(shortTerm), TruePeak);
    }

    private static double Gated(List<double> blocks, double relative)
    {
        double absolute = ToEnergy(-70);
        var loud = blocks.Where(e => e > absolute).ToList();
        if (loud.Count == 0)
            return double.NegativeInfinity;
        double threshold = ToEnergy(ToLufs(loud.Average()) + relative);
        return ToLufs(loud.Where(e => e > threshold).DefaultIfEmpty(0).Average());
    }

    /// <summary>EBU Tech 3342: distance between the 10th and the 95th percentile of the short-term loudness.</summary>
    private static double RangeOf(List<double> shortTerm)
    {
        double absolute = ToEnergy(-70);
        var loud = shortTerm.Where(e => e > absolute).ToList();
        if (loud.Count < 2)
            return 0;
        double threshold = ToEnergy(ToLufs(loud.Average()) - 20);
        var kept = loud.Where(e => e > threshold).Order().ToList();
        return kept.Count < 2 ? 0 : ToLufs(kept[(int)Math.Round((kept.Count - 1) * 0.95)]) - ToLufs(kept[(int)Math.Round((kept.Count - 1) * 0.10)]);
    }

    public static LoudnessResult Measure(AudioMixer mixer, long from, long to, CancellationToken cancellation = default)
    {
        var meter = new LoudnessMeter();
        var buffer = new float[8192];
        for (long at = from; at < to; at += buffer.Length / 2)
        {
            cancellation.ThrowIfCancellationRequested();
            var part = buffer.AsSpan(0, (int)Math.Min(buffer.Length, (to - at) * 2));
            mixer.Read(at, part);
            meter.Add(part);
        }
        return meter.Result();
    }
}

/// <summary>
/// Highest value of the signal between samples, estimated at four times the rate. Encoders and converters
/// overshoot there even when no sample reaches full scale.
/// </summary>
public sealed class TruePeakMeter
{
    private const int Phases = 4, Taps = 12;

    /// <summary>Windowed sinc, one row per position between two samples.</summary>
    private static readonly float[][] Filters = Enumerable.Range(0, Phases).Select(phase =>
    {
        var row = new float[Taps];
        double sum = 0;
        for (int i = 0; i < Taps; i++)
        {
            double x = i - (Taps / 2 - 1) - phase / (double)Phases;
            double sinc = Math.Abs(x) < 1e-9 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
            double window = Math.Pow(Math.Cos(Math.PI * x / (Taps + 0.5)), 2);
            row[i] = (float)(sinc * window);
            sum += row[i];
        }
        return row.Select(v => (float)(v / sum)).ToArray();
    }).ToArray();

    private readonly float[] _left = new float[Taps * 2], _right = new float[Taps * 2];
    private int _at;
    private float _max;

    public double Decibels => _max <= 0 ? double.NegativeInfinity : 20 * Math.Log10(_max);

    /// <summary>Delay between a sample going in and its peak coming out.</summary>
    public const int Latency = Taps / 2;

    public void Add(ReadOnlySpan<float> stereo)
    {
        for (int i = 0; i + 1 < stereo.Length; i += 2)
            Next(stereo[i], stereo[i + 1]);
    }

    /// <summary>Peak around the sample that went in <see cref="Latency"/> steps ago.</summary>
    public float Next(float left, float right)
    {
        // The history is written twice so that it can always be read in one piece.
        _left[_at] = _left[_at + Taps] = left;
        _right[_at] = _right[_at + Taps] = right;
        _at = (_at + 1) % Taps;

        float peak = 0;
        if (Math.Abs(left) + Math.Abs(right) > 0 || _max > 0)
            foreach (var filter in Filters)
            {
                float l = 0, r = 0;
                for (int t = 0; t < Taps; t++)
                {
                    l += _left[_at + t] * filter[t];
                    r += _right[_at + t] * filter[t];
                }
                peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));
            }
        _max = Math.Max(_max, peak);
        return peak;
    }
}

/// <summary>
/// Keeps the true peak under a ceiling by turning the gain down shortly before it would be exceeded.
/// Offline only: it looks ahead.
/// </summary>
public sealed class Limiter(double ceilingDb)
{
    private const int Look = 240; // 5 ms
    private readonly float _ceiling = (float)Math.Pow(10, ceilingDb / 20);
    private readonly TruePeakMeter _meter = new();
    private readonly float[] _delay = new float[(Look + TruePeakMeter.Latency) * 2];
    // A little longer than the ramp, so the gain is still down when the delayed peak comes out.
    private readonly float[] _needed = Enumerable.Repeat(1f, Look + 8).ToArray();
    private readonly float[] _held = Enumerable.Repeat(1f, Look).ToArray();
    private int _delayAt, _neededAt, _heldAt;
    private double _sum = Look;
    private float _release = 1;

    public const int Latency = Look + TruePeakMeter.Latency;

    /// <summary>In place. The output is <see cref="Latency"/> samples late.</summary>
    public void Process(Span<float> stereo)
    {
        for (int i = 0; i + 1 < stereo.Length; i += 2)
        {
            float peak = _meter.Next(stereo[i], stereo[i + 1]);
            float needed = peak > _ceiling ? _ceiling / peak : 1;

            // The lowest gain wanted within the look-ahead, let go of slowly, then averaged into a ramp that
            // is all the way down by the time the peak arrives.
            _needed[_neededAt] = needed;
            _neededAt = (_neededAt + 1) % _needed.Length;
            float lowest = 1;
            if (needed < 1 || _release < 1 || _sum < Look - 1e-6)
                foreach (float v in _needed)
                    lowest = Math.Min(lowest, v);
            _release = Math.Min(lowest, _release + (1 - _release) * 0.0004f + 1e-7f);

            _sum += _release - _held[_heldAt];
            _held[_heldAt] = _release;
            _heldAt = (_heldAt + 1) % Look;
            float gain = Math.Min(1, (float)(_sum / Look));

            float l = _delay[_delayAt], r = _delay[_delayAt + 1];
            _delay[_delayAt] = stereo[i];
            _delay[_delayAt + 1] = stereo[i + 1];
            _delayAt = (_delayAt + 2) % _delay.Length;
            stereo[i] = l * gain;
            stereo[i + 1] = r * gain;
        }
    }
}
