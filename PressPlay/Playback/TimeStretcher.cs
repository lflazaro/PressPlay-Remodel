using PressPlay.Audio;

namespace PressPlay.Playback;

/// <summary>
/// Plays the mix at another speed, forwards or backwards, keeping the pitch, so an interview can be
/// listened to at double speed and still be understood. Overlapping grains of forty milliseconds are laid
/// one after another, each moved a little to where it matches the previous one best (WSOLA).
/// </summary>
internal sealed class TimeStretcher
{
    private const int Hop = 960, Grain = Hop * 2, Search = 480, Skip = 4;

    private readonly float[] _source = new float[(Grain + Search * 2) * 2];
    private readonly float[] _expected = new float[Hop * 2];
    private readonly float[] _tail = new float[Hop * 2];
    private readonly float[] _output = new float[Hop * 2];
    private static readonly float[] Rise = Enumerable.Range(0, Hop).Select(i => (float)Math.Pow(Math.Sin(Math.PI / 2 * (i + 0.5) / Hop), 2)).ToArray();
    private int _available;
    private bool _hasTail;

    public void Reset()
    {
        _available = 0;
        _hasTail = false;
    }

    /// <param name="positionOf">Programme sample for each sample of output, counted from the beginning.</param>
    /// <param name="written">Samples of output already produced.</param>
    public void Read(AudioMixer mixer, Func<long, double> positionOf, long written, Span<float> buffer)
    {
        while (buffer.Length > 0)
        {
            if (_available == 0)
                Next(mixer, (long)positionOf(written));
            int n = Math.Min(buffer.Length, _available);
            _output.AsSpan(_output.Length - _available, n).CopyTo(buffer);
            buffer = buffer[n..];
            _available -= n;
            written += n / 2;
        }
    }

    private void Next(AudioMixer mixer, long at)
    {
        mixer.Read(at - Search, _source);
        int best = Search;
        if (_hasTail)
        {
            float bestScore = float.MinValue;
            for (int offset = 0; offset < Search * 2; offset += Skip)
            {
                float score = 0, energy = 1e-6f;
                for (int i = 0; i < Hop; i += Skip)
                {
                    float candidate = _source[(offset + i) * 2] + _source[(offset + i) * 2 + 1];
                    score += candidate * (_expected[i * 2] + _expected[i * 2 + 1]);
                    energy += candidate * candidate;
                }
                score /= MathF.Sqrt(energy);
                if (score > bestScore)
                    (bestScore, best) = (score, offset);
            }
        }

        for (int i = 0; i < Hop; i++)
            for (int c = 0; c < 2; c++)
            {
                float incoming = _source[(best + i) * 2 + c] * (_hasTail ? Rise[i] : 1);
                _output[i * 2 + c] = incoming + (_hasTail ? _tail[i * 2 + c] : 0);
                float after = _source[(best + Hop + i) * 2 + c];
                _expected[i * 2 + c] = after;
                _tail[i * 2 + c] = after * (1 - Rise[i]);
            }
        _hasTail = true;
        _available = _output.Length;
    }
}
