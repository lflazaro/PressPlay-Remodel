using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.Wave;
using PressPlay.Audio;
using PressPlay.Common;

namespace PressPlay.Playback;

public readonly record struct AudioLevels(float Left, float Right, double Loudness)
{
    public static readonly AudioLevels Silence = new(0, 0, double.NegativeInfinity);
}

/// <summary>
/// Plays a <see cref="PlaybackRun"/> and says how much of it has been heard, which is the clock the pictures
/// follow. Without a sound card a stopwatch takes over.
/// </summary>
internal sealed class AudioOutput : IWaveProvider, IDisposable
{
    /// <summary>Levels are measured every 40 ms.</summary>
    private const int Rate = AudioMixer.SampleRate, Block = 1920 * 2;

    /// <summary>Lets automated tests run without making a noise.</summary>
    public static bool IsMuted { get; set; } = Environment.GetEnvironmentVariable("PRESSPLAY_SILENT") == "1";

    private readonly PlaybackRun _run;
    private readonly Func<AudioMixer?> _mixer;
    private readonly TimeStretcher _stretcher = new();
    private readonly LoudnessMeter _meter = new();
    private readonly Stopwatch _stopwatch = new();
    private readonly object _levelGate = new();
    private readonly object _clockGate = new();
    private readonly Queue<(double Time, AudioLevels Levels)> _levels = new();
    private readonly object _pumpGate = new();
    private readonly float[] _unheard = new float[Block];
    private WaveOutEvent? _device;
    private Timer? _pump;
    private volatile bool _isDisposed;
    private AudioLevels _shown = AudioLevels.Silence;
    private long _written;
    private double _reported, _reportedAt, _heard, _heardAt;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

    public AudioOutput(PlaybackRun run, Func<AudioMixer?> mixer, double volume = 1)
    {
        _run = run;
        _mixer = mixer;
        Volume = volume;
    }

    /// <summary>Volume of the speakers only; the programme isn't affected.</summary>
    public double Volume { get; set; }

    public void Start()
    {
        if (!IsMuted)
        {
            try
            {
                _device = new WaveOutEvent { DesiredLatency = 110, NumberOfBuffers = 3 };
                _device.PlaybackStopped += (_, e) =>
                {
                    if (e.Exception is not null) Pump();
                };
                _device.Init(this);
                _device.Play();
            }
            catch (Exception ex) when (ex is NAudio.MmException or InvalidOperationException or COMException)
            {
                Log.Warn($"No sound output: {ex.Message}");
                _device?.Dispose();
                _device = null;
            }
        }
        _stopwatch.Start();
        if (_device is null) Pump();
    }

    /// <summary>With no headphones or speakers nobody asks for the samples, but the meter still has to work.</summary>
    private void Pump()
    {
        lock (_pumpGate)
            if (!_isDisposed)
                _pump ??= new Timer(_ =>
                {
                    if (!Monitor.TryEnter(_pumpGate))
                        return;
                    try
                    {
                        while (!_isDisposed && _written < (Heard + 0.1) * Rate) Fill(_unheard);
                    }
                    finally
                    {
                        Monitor.Exit(_pumpGate);
                    }
                }, null, 0, 30);
    }

    /// <summary>Seconds of the run that have come out of the speakers.</summary>
    public double Heard
    {
        get
        {
            lock (_clockGate)
            {
                double now = _stopwatch.Elapsed.TotalSeconds;
                if (_device is { PlaybackState: not PlaybackState.Stopped } device)
                {
                    try
                    {
                        // The card reports its position in jumps; the stopwatch fills in between.
                        double position = device.GetPosition() / (double)WaveFormat.AverageBytesPerSecond;
                        if (position != _reported)
                            (_reported, _reportedAt) = (position, now);
                        _heard = Math.Max(_heard, _reported + Math.Min(now - _reportedAt, 0.04));
                        _heardAt = now;
                        return _heard;
                    }
                    catch (NAudio.MmException)
                    {
                        // Unplugged. Falls through to the stopwatch.
                    }
                }

                // No card, or it has gone: carry on from the last known position.
                _heard += now - _heardAt;
                _heardAt = now;
                return _heard;
            }
        }
    }

    public AudioLevels Levels
    {
        get
        {
            double heard = Heard;
            lock (_levelGate)
                while (_levels.Count > 0 && _levels.Peek().Time <= heard)
                    _shown = _levels.Dequeue().Levels;
            return _shown;
        }
    }

    int IWaveProvider.Read(byte[] buffer, int offset, int count)
    {
        // Under heavy load a late picture goes unnoticed; a gap in the sound doesn't.
        if (Thread.CurrentThread.Priority != ThreadPriority.Highest)
            Thread.CurrentThread.Priority = ThreadPriority.Highest;

        Fill(MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, count)));
        return count;
    }

    /// <summary>The next samples for the sound card.</summary>
    internal void Fill(Span<float> samples)
    {
        samples.Clear();
        if (_mixer() is { } mixer)
        {
            if (_run.Rate == 1)
                ReadStraight(mixer, samples);
            else
                _stretcher.Read(mixer, n => _run.FrameAt(n / (double)Rate) / _run.Fps * Rate, _written, samples);
        }

        AddLevels(_written, samples);
        _written += samples.Length / 2;

        float volume = (float)Math.Clamp(Volume, 0, 2);
        if (volume != 1)
            foreach (ref float v in samples)
                v *= volume;
        AudioMixer.SoftClip(samples);
    }

    private void ReadStraight(AudioMixer mixer, Span<float> samples)
    {
        long at = _written;
        while (samples.Length > 0)
        {
            double from = _run.FrameAt(at / (double)Rate) / _run.Fps * Rate;
            int n = samples.Length / 2;

            // Stop at the point where the loop jumps back.
            if (_run.IsLooping)
            {
                int lo = 1, hi = n;
                bool Continuous(int k) => Math.Abs(_run.FrameAt((at + k) / (double)Rate) / _run.Fps * Rate - (from + k)) < 2;
                if (!Continuous(n))
                {
                    while (lo < hi)
                    {
                        int mid = (lo + hi) / 2;
                        if (Continuous(mid)) lo = mid + 1;
                        else hi = mid;
                    }
                    n = lo;
                }
            }

            mixer.Read((long)Math.Round(from), samples[..(n * 2)]);
            samples = samples[(n * 2)..];
            at += n;
        }
    }

    private void AddLevels(long at, ReadOnlySpan<float> samples)
    {
        for (int i = 0; i < samples.Length; i += Block)
        {
            var part = samples.Slice(i, Math.Min(Block, samples.Length - i));
            float l = 0, r = 0;
            for (int k = 0; k + 1 < part.Length; k += 2)
            {
                l = Math.Max(l, Math.Abs(part[k]));
                r = Math.Max(r, Math.Abs(part[k + 1]));
            }
            _meter.Add(part);
            lock (_levelGate)
                _levels.Enqueue(((at + i / 2) / (double)Rate, new AudioLevels(l, r, _meter.ShortTerm)));
        }
    }

    public void Dispose()
    {
        _isDisposed = true;
        _pump?.Dispose();
        WaveOutEvent? device;
        lock (_clockGate)
        {
            (device, _device) = (_device, null);
            _stopwatch.Stop();
        }
        device?.Dispose();
    }
}
