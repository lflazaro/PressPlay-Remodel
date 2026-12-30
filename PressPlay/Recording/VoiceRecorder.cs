using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using PressPlay.Common;
using PressPlay.Models;
using ChannelMode = PressPlay.Models.ChannelMode;

namespace PressPlay.Recording;

public sealed record Microphone(string Id, string Name, bool IsDefault);

/// <summary>What was recorded.</summary>
/// <param name="VoiceStart">Second at which somebody starts speaking.</param>
/// <param name="VoiceEnd">Second at which they finish.</param>
/// <param name="Channels">Which channel has the voice: many interfaces only record on the left one.</param>
/// <param name="IsClipped">It was too loud and the peaks are cut.</param>
public sealed record RecordedVoice(string File, double Seconds, double VoiceStart, double VoiceEnd, ChannelMode Channels, bool IsClipped, bool IsSilent);

/// <summary>
/// Records a microphone in a 24-bit WAV file. It listens from the moment it is opened, so that the level can be
/// adjusted before recording and nothing is lost at the start. Its events arrive on the thread of the driver.
/// </summary>
public sealed class VoiceRecorder : IDisposable
{
    internal const int LevelsPerSecond = 50;

    private readonly Func<string, IWaveIn> _open;
    private readonly object _gate = new();
    private readonly List<double> _loudness = new();
    private IWaveIn? _device;
    private WaveFileWriter? _writer;
    private string _file = "";
    private float _peak;
    private long _frames;
    private int _clipped, _inBlock;
    private double _blockSum, _left, _right;

    /// <param name="open">How to open a microphone; tests use one that isn't real.</param>
    public VoiceRecorder(Func<string, IWaveIn>? open = null) => _open = open ?? OpenDevice;

    /// <summary>The microphone has stopped by itself: unplugged, or forbidden by Windows.</summary>
    public event Action<string>? Failed;

    /// <summary>Another block has been recorded. The argument is the number of seconds so far.</summary>
    public event Action<double>? Advanced;

    public bool IsOpen => _device is not null;
    public bool IsRecording => _writer is not null;

    public static IReadOnlyList<Microphone> Microphones()
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            string standard = devices.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications) ? devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications).ID : "";
            return devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Select(d => new Microphone(d.ID, d.FriendlyName, d.ID == standard)).OrderByDescending(m => m.IsDefault).ToList();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            Log.Warn("Listing microphones", ex);
            return Array.Empty<Microphone>();
        }
    }

    private static IWaveIn OpenDevice(string id)
    {
        using var devices = new MMDeviceEnumerator();
        var device = id.Length > 0 ? devices.GetDevice(id) : devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
        return new WasapiCapture(device, true, 40);
    }

    /// <summary>Starts listening. Throws if the microphone can't be used.</summary>
    public void Open(string id)
    {
        Close();
        var device = _open(id);
        try
        {
            device.DataAvailable += Take;
            device.RecordingStopped += Stopped;
            device.StartRecording();
            _device = device;
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    public void Close()
    {
        if (_device is not { } device)
            return;
        _device = null;
        device.DataAvailable -= Take;
        device.RecordingStopped -= Stopped;
        Finish();
        try
        {
            device.StopRecording();
            device.Dispose();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Log.Warn("Closing the microphone", ex);
        }
    }

    public void Dispose() => Close();

    private void Stopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is null)
            return;
        Log.Warn("Microphone", e.Exception);
        Failed?.Invoke(e.Exception.Message);
    }

    /// <summary>Highest level since the last time it was asked, 0 to 1.</summary>
    public float TakePeak()
    {
        lock (_gate)
        {
            float peak = _peak;
            _peak = 0;
            return peak;
        }
    }

    public void Start(string file)
    {
        if (_device is null)
            throw new InvalidOperationException("The microphone isn't open.");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        lock (_gate)
        {
            int channels = Math.Min(2, _device.WaveFormat.Channels);
            _writer = new WaveFileWriter(file, new WaveFormat(_device.WaveFormat.SampleRate, 24, channels));
            (_file, _frames, _clipped, _inBlock, _blockSum, _left, _right) = (file, 0, 0, 0, 0, 0, 0);
            _loudness.Clear();
        }
    }

    /// <summary>Ends the recording. Null if nothing was being recorded.</summary>
    public RecordedVoice? Finish()
    {
        lock (_gate)
        {
            if (_writer is not { } writer)
                return null;
            _writer = null;
            int channels = writer.WaveFormat.Channels, rate = writer.WaveFormat.SampleRate;
            writer.Dispose();
            var (start, end) = FindVoice(_loudness, out bool isSilent);
            double seconds = (double)_frames / rate;
            var mode = channels < 2 ? ChannelMode.Stereo : _left > _right * 100 ? ChannelMode.Left : _right > _left * 100 ? ChannelMode.Right : ChannelMode.Stereo;
            return new RecordedVoice(_file, seconds, start, Math.Min(end, seconds), mode, _clipped > 12, isSilent);
        }
    }

    private void Take(object? sender, WaveInEventArgs e)
    {
        double? seconds = null;
        lock (_gate)
        {
            if (_device is null)
                return;
            var format = _device.WaveFormat;
            int size = format.BitsPerSample / 8, frame = format.BlockAlign, keep = _writer?.WaveFormat.Channels ?? 0, block = Math.Max(1, format.SampleRate / LevelsPerSecond);
            bool isFloat = format.BitsPerSample == 32 && (format.Encoding == WaveFormatEncoding.IeeeFloat || format is WaveFormatExtensible { SubFormat: var kind } && kind == NAudio.Dmo.AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
            Span<byte> sample = stackalloc byte[3];
            for (int at = 0; at + frame <= e.BytesRecorded; at += frame)
            {
                float loudest = 0;
                for (int c = 0; c < Math.Min(2, format.Channels); c++)
                {
                    float v = Read(e.Buffer, at + c * size, size, isFloat);
                    float level = Math.Abs(v);
                    loudest = Math.Max(loudest, level);
                    if (_writer is null)
                        continue;
                    if (c < keep)
                    {
                        int whole = (int)Math.Clamp(Math.Round(v * 8388607.0), -8388608, 8388607);
                        (sample[0], sample[1], sample[2]) = ((byte)whole, (byte)(whole >> 8), (byte)(whole >> 16));
                        _writer.Write(sample);
                    }
                    if (c == 0) _left += v * v;
                    else _right += v * v;
                    if (level >= 0.997f) _clipped++;
                }
                _peak = Math.Max(_peak, loudest);
                if (_writer is null)
                    continue;
                _frames++;
                _blockSum += loudest * loudest;
                if (++_inBlock == block)
                {
                    _loudness.Add(10 * Math.Log10(_blockSum / block + 1e-12));
                    (_inBlock, _blockSum) = (0, 0);
                }
            }
            if (_writer is not null) seconds = (double)_frames / format.SampleRate;
        }
        if (seconds is { } now)
            Advanced?.Invoke(now);
    }

    private static float Read(byte[] data, int at, int size, bool isFloat) => size switch
    {
        4 when isFloat => BitConverter.ToSingle(data, at),
        4 => BitConverter.ToInt32(data, at) / 2147483648f,
        3 => (data[at] << 8 | data[at + 1] << 16 | data[at + 2] << 24) / 2147483648f,
        2 => BitConverter.ToInt16(data, at) / 32768f,
        _ => (data[at] - 128) / 128f
    };

    /// <summary>From the first word to the last one, leaving out the click of the mouse at each end.</summary>
    internal static (double Start, double End) FindVoice(IReadOnlyList<double> loudness, out bool isSilent)
    {
        double whole = (double)loudness.Count / LevelsPerSecond;
        isSilent = true;
        if (loudness.Count < LevelsPerSecond / 2)
            return (0, whole);
        var sorted = loudness.Order().ToArray();
        double noise = sorted[sorted.Length / 10], voice = sorted[sorted.Length * 9 / 10];
        isSilent = voice < -58;
        if (isSilent || voice - noise < 8)
            return (0, whole);
        double threshold = noise + (voice - noise) * 0.4;
        // A word lasts at least a tenth of a second; a click doesn't.
        const int Shortest = LevelsPerSecond / 10;
        int first = -1, last = -1;
        for (int i = 0, run = 0; i < loudness.Count; i++)
        {
            run = loudness[i] > threshold ? run + 1 : 0;
            if (run < Shortest)
                continue;
            if (first < 0) first = i - run + 1;
            last = i;
        }
        return first < 0 ? (0, whole) : (Math.Max(0, (double)first / LevelsPerSecond - 0.12), Math.Min(whole, (last + 1.0) / LevelsPerSecond + 0.25));
    }
}
