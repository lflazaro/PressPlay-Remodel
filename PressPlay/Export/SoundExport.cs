using System.IO;
using System.Runtime.InteropServices;
using PressPlay.Audio;

namespace PressPlay.Export;

/// <summary>Writes the mix to a WAV file, brought to the loudness the destination asks for.</summary>
internal static class SoundExport
{
    /// <summary>More than this would only bring up the noise of a nearly silent recording.</summary>
    private const double MaxBoost = 24;

    /// <param name="measured">Loudness of the untouched mix, if it is already known.</param>
    /// <returns>Loudness of what was written.</returns>
    public static LoudnessResult Write(AudioMixer mixer, long from, long to, double? target, double ceiling, string path, LoudnessResult? measured, CancellationToken cancellation)
    {
        measured ??= LoudnessMeter.Measure(mixer, from, to, cancellation);
        double gain = target is { } wanted && !measured.Value.IsSilent ? Math.Min(MaxBoost, wanted - measured.Value.Integrated) : 0;

        // The limiter takes a little loudness away. One correction is enough to land on the target.
        if (target is not null && !measured.Value.IsSilent && measured.Value.TruePeak + gain > ceiling)
        {
            var trial = Process(mixer, from, to, gain, ceiling, null, cancellation);
            gain = Math.Min(MaxBoost, gain + Math.Clamp(target.Value - trial.Integrated, 0, 3));
        }

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
        WriteHeader(stream, to - from);
        return Process(mixer, from, to, gain, ceiling, stream, cancellation);
    }

    private static LoudnessResult Process(AudioMixer mixer, long from, long to, double gainDb, double ceiling, Stream? output, CancellationToken cancellation)
    {
        var limiter = new Limiter(ceiling);
        var meter = new LoudnessMeter();
        var buffer = new float[9600 * 2];
        float gain = (float)Math.Pow(10, gainDb / 20);

        // The limiter delays the sound: read that much further and throw the start away.
        long total = to - from, written = 0, skip = Limiter.Latency;
        for (long at = from; written < total; at += buffer.Length / 2)
        {
            cancellation.ThrowIfCancellationRequested();
            mixer.Read(at, buffer);
            // Beyond the range there may be more programme, which mustn't leak in.
            long outside = at + buffer.Length / 2 - to;
            if (outside > 0)
                buffer.AsSpan((int)Math.Max(0, buffer.Length - outside * 2)).Clear();
            for (int i = 0; i < buffer.Length; i++)
                buffer[i] *= gain;
            limiter.Process(buffer);

            int start = (int)Math.Min(skip, buffer.Length / 2), count = (int)Math.Min(buffer.Length / 2 - start, total - written);
            skip -= start;
            var part = buffer.AsSpan(start * 2, count * 2);
            meter.Add(part);
            output?.Write(MemoryMarshal.AsBytes(part));
            written += count;
        }
        return meter.Result();
    }

    /// <summary>32-bit float, 48 kHz, stereo.</summary>
    private static void WriteHeader(Stream stream, long frames)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        uint size = (uint)Math.Min(uint.MaxValue - 100, frames * 8);
        writer.Write("RIFF"u8);
        writer.Write(size + 48);
        writer.Write("WAVEfmt "u8);
        writer.Write(18);
        writer.Write((short)3);
        writer.Write((short)2);
        writer.Write(AudioMixer.SampleRate);
        writer.Write(AudioMixer.SampleRate * 8);
        writer.Write((short)8);
        writer.Write((short)32);
        writer.Write((short)0);
        writer.Write("fact"u8);
        writer.Write(4);
        writer.Write((uint)Math.Min(uint.MaxValue, frames));
        writer.Write("data"u8);
        writer.Write(size);
    }
}
