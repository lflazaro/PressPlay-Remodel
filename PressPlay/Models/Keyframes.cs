using System.Text.Json.Serialization;

namespace PressPlay.Models;

/// <summary>
/// A value at a moment of a clip. <see cref="Frame"/> counts project frames of the clip's own material
/// (0 = first frame of the source), so animation stays glued to the picture when a clip is moved,
/// trimmed or split.
/// </summary>
public sealed class Keyframe
{
    public int Frame { get; set; }
    public double Value { get; set; }
    public KeyframeInterpolation Interpolation { get; set; }

    [JsonIgnore]
    public bool IsSelected { get; set; }

    public Keyframe() { }

    public Keyframe(int frame, double value, KeyframeInterpolation interpolation = KeyframeInterpolation.Linear)
    {
        Frame = frame;
        Value = value;
        Interpolation = interpolation;
    }

    public Keyframe Clone() => new(Frame, Value, Interpolation) { IsSelected = IsSelected };
}

/// <summary>The keyframes of one property, always sorted by frame and with one keyframe per frame.</summary>
public sealed class KeyframeCurve
{
    private List<Keyframe> _keys = new();

    public List<Keyframe> Keys
    {
        get => _keys;
        set => _keys = Normalise(value);
    }

    [JsonIgnore]
    public int Count => _keys.Count;

    public KeyframeCurve() { }

    public KeyframeCurve(IEnumerable<Keyframe> keys) => _keys = Normalise(keys);

    private static List<Keyframe> Normalise(IEnumerable<Keyframe>? keys) =>
        keys is null
            ? new List<Keyframe>()
            : keys.GroupBy(k => k.Frame).Select(g => g.Last()).OrderBy(k => k.Frame).ToList();

    public Keyframe? At(int frame) => _keys.Find(k => k.Frame == frame);

    public Keyframe Set(int frame, double value)
    {
        var existing = At(frame);
        if (existing is not null)
        {
            existing.Value = value;
            return existing;
        }

        int index = _keys.FindIndex(k => k.Frame > frame);
        var previous = index < 0 ? _keys.LastOrDefault() : index > 0 ? _keys[index - 1] : null;
        var key = new Keyframe(frame, value, previous?.Interpolation ?? KeyframeInterpolation.Smooth);
        _keys.Insert(index < 0 ? _keys.Count : index, key);
        return key;
    }

    public void Move(Keyframe key, int frame)
    {
        if (key.Frame == frame)
            return;
        _keys.RemoveAll(k => k.Frame == frame && !ReferenceEquals(k, key));
        key.Frame = frame;
        _keys.Sort((a, b) => a.Frame.CompareTo(b.Frame));
    }

    public bool Remove(Keyframe key) => _keys.Remove(key);

    /// <summary>Value at a position, or <paramref name="fallback"/> when there are no keyframes.</summary>
    public double Evaluate(double frame, double fallback)
    {
        if (_keys.Count == 0)
            return fallback;
        if (frame <= _keys[0].Frame)
            return _keys[0].Value;
        if (frame >= _keys[^1].Frame)
            return _keys[^1].Value;

        int lo = 0, hi = _keys.Count - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (_keys[mid].Frame <= frame) lo = mid;
            else hi = mid;
        }

        var a = _keys[lo];
        var b = _keys[hi];
        double t = (frame - a.Frame) / (b.Frame - a.Frame);
        return a.Interpolation switch
        {
            KeyframeInterpolation.Hold => a.Value,
            KeyframeInterpolation.Smooth => a.Value + (b.Value - a.Value) * (t * t * (3 - 2 * t)),
            _ => a.Value + (b.Value - a.Value) * t
        };
    }

    public KeyframeCurve Clone() => new() { _keys = _keys.ConvertAll(k => k.Clone()) };
}
