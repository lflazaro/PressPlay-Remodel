using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace PressPlay.Audio;

/// <summary>Extremes and loudness of ten milliseconds of sound.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct Peak
{
    public sbyte Min, Max;
    /// <summary>0 = silence, 255 = full scale, in steps of half a decibel.</summary>
    public byte Level;

    public readonly double Decibels => (Level - 255) / 2.0;
}

/// <summary>
/// Sound conformed to 48 kHz stereo and mapped into memory: any sample can be read at once, by any thread,
/// without loading the file.
/// </summary>
public sealed unsafe class PcmAudio : IDisposable
{
    public const int SampleRate = 48000;
    public const int PeaksPerSecond = 100;
    private const int PeakBlock = SampleRate / PeaksPerSecond;

    private readonly MemoryMappedFile? _file;
    private readonly MemoryMappedViewAccessor? _view;
    private readonly short* _data;

    /// <summary>Stereo sample pairs.</summary>
    public long Frames { get; }

    /// <summary>Second of the original file where the data starts.</summary>
    public double SourceStart { get; }
    public double Speed { get; }

    public Peak[] Peaks { get; }
    public short* Data => _data;

    public PcmAudio(string path, double sourceStart, double speed)
    {
        SourceStart = sourceStart;
        Speed = speed;
        Frames = new FileInfo(path).Length / 4;
        if (Frames > 0)
        {
            _file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
            _view = _file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            byte* pointer = null;
            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
            _data = (short*)(pointer + _view.PointerOffset);
        }
        Peaks = LoadPeaks(Path.ChangeExtension(path, ".peaks"));
    }

    /// <summary>Sample that sounds at a second of the original file.</summary>
    public double SampleAt(double sourceSeconds) => (sourceSeconds - SourceStart) / Speed * SampleRate;

    private Peak[] LoadPeaks(string path)
    {
        int count = (int)((Frames + PeakBlock - 1) / PeakBlock);
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length == (long)count * sizeof(Peak))
                return MemoryMarshal.Cast<byte, Peak>(File.ReadAllBytes(path)).ToArray();
        }
        catch (IOException)
        {
            // Calculate them again.
        }

        var peaks = new Peak[count];
        Parallel.For(0, count, i => peaks[i] = Measure((long)i * PeakBlock, Math.Min(Frames, (long)(i + 1) * PeakBlock)));
        try
        {
            File.WriteAllBytes(path, MemoryMarshal.AsBytes(peaks.AsSpan()).ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only saves time the next time.
        }
        return peaks;
    }

    private Peak Measure(long from, long to)
    {
        int min = 0, max = 0;
        long energy = 0;
        for (long i = from; i < to; i++)
        {
            int l = _data[i * 2], r = _data[i * 2 + 1], mono = (l + r) / 2;
            min = Math.Min(min, mono);
            max = Math.Max(max, mono);
            energy += Math.Max((long)l * l, (long)r * r);
        }
        double rms = to > from ? Math.Sqrt((double)energy / (to - from)) / 32768 : 0;
        return new Peak
        {
            Min = (sbyte)(min >> 8),
            Max = (sbyte)Math.Min(127, max + 255 >> 8),
            Level = (byte)Math.Clamp(255 + Math.Round(40 * Math.Log10(Math.Max(rms, 1e-9))), 0, 255)
        };
    }

    /// <summary>Lowest and highest value (-1 … 1) in a stretch of samples, for drawing.</summary>
    public (float Min, float Max) Range(double from, double to)
    {
        long a = Math.Max(0, (long)from), b = Math.Min(Frames, Math.Max(a + 1, (long)Math.Ceiling(to)));
        if (a >= Frames || b <= a)
            return (0, 0);

        if (b - a >= PeakBlock * 2)
        {
            int first = (int)(a / PeakBlock), last = Math.Min(Peaks.Length - 1, (int)((b - 1) / PeakBlock));
            int min = 0, max = 0;
            for (int i = first; i <= last; i++)
            {
                min = Math.Min(min, Peaks[i].Min);
                max = Math.Max(max, Peaks[i].Max);
            }
            return (min / 128f, max / 127f);
        }

        int lo = int.MaxValue, hi = int.MinValue;
        for (long i = a; i < b; i++)
        {
            int mono = (_data[i * 2] + _data[i * 2 + 1]) / 2;
            lo = Math.Min(lo, mono);
            hi = Math.Max(hi, mono);
        }
        return (lo / 32768f, hi / 32768f);
    }

    public void Dispose()
    {
        if (_view is null)
            return;
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _file!.Dispose();
    }
}
