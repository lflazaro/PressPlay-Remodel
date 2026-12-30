using System.Runtime.InteropServices;
using NAudio.Wave;
using PressPlay.Audio;
using PressPlay.Common;

namespace PressPlay.Playback;

/// <summary>Short snippets of the mix heard while the playhead is dragged, to find a word by ear.</summary>
internal sealed class ScrubSound(Func<double> volume) : IWaveProvider, IDisposable
{
    private const int Snippet = AudioMixer.SampleRate * 70 / 1000, Fade = 360;

    private readonly object _gate = new();
    private readonly float[] _sound = new float[Snippet * 2];
    private int _at = Snippet;
    private long _lastPlayed;
    private WaveOutEvent? _device;
    private bool _failed;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(AudioMixer.SampleRate, 2);

    public void Play(AudioMixer mixer, long sample)
    {
        if (AudioOutput.IsMuted || _failed)
            return;
        lock (_gate)
        {
            // Let the current snippet finish: restarting on every mouse move would only buzz.
            if (_at < Snippet * 2 / 3)
                return;
            mixer.Read(sample, _sound);
            for (int i = 0; i < Fade; i++)
                for (int c = 0; c < 2; c++)
                {
                    _sound[i * 2 + c] *= i / (float)Fade;
                    _sound[(Snippet - 1 - i) * 2 + c] *= i / (float)Fade;
                }
            _at = 0;
            _lastPlayed = Environment.TickCount64;
        }

        if (_device is { PlaybackState: PlaybackState.Playing })
            return;
        try
        {
            _device?.Dispose();
            _device = new WaveOutEvent { DesiredLatency = 70, NumberOfBuffers = 3 };
            _device.Init(this);
            _device.Play();
        }
        catch (Exception ex) when (ex is NAudio.MmException or InvalidOperationException or COMException)
        {
            _failed = true;
            Log.Warn($"No sound while scrubbing: {ex.Message}");
        }
    }

    public void Silence()
    {
        lock (_gate)
            _at = Snippet;
    }

    int IWaveProvider.Read(byte[] buffer, int offset, int count)
    {
        var samples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, count));
        samples.Clear();
        lock (_gate)
        {
            // Returning nothing stops the device until the next snippet.
            if (_at >= Snippet && Environment.TickCount64 - _lastPlayed > 1500)
                return 0;
            int n = Math.Min(samples.Length / 2, Snippet - _at);
            float gain = (float)Math.Clamp(volume(), 0, 2);
            for (int i = 0; i < n * 2; i++)
                samples[i] = _sound[_at * 2 + i] * gain;
            _at += Math.Max(0, n);
        }
        AudioMixer.SoftClip(samples);
        return count;
    }

    public void Dispose() => _device?.Dispose();
}
