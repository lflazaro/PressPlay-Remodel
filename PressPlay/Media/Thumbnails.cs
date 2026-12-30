using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PressPlay.Common;
using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Media;

/// <summary>Small pictures taken at regular intervals of a video, for the timeline and for hovering over the media bin.</summary>
public sealed class Filmstrip
{
    private readonly BitmapSource?[] _pictures;
    private int _count;

    public double Interval { get; }
    public int Width { get; }
    public int Height { get; }

    /// <summary>All the pictures are there.</summary>
    public bool IsComplete { get; internal set; }

    internal Filmstrip(double interval, int count, int width, int height)
    {
        (Interval, Width, Height) = (interval, width, height);
        _pictures = new BitmapSource?[Math.Max(1, count)];
    }

    internal int Capacity => _pictures.Length;
    internal int Count => _count;

    internal void Add(BitmapSource picture)
    {
        if (_count < _pictures.Length)
            _pictures[_count++] = picture;
    }

    internal BitmapSource? this[int index] => index >= 0 && index < _pictures.Length ? _pictures[index] : null;

    /// <summary>The picture nearest to a second of the file, or null while it is being made.</summary>
    public BitmapSource? At(double seconds)
    {
        int count = _count;
        if (count == 0)
            return null;
        return _pictures[Math.Clamp((int)Math.Round(seconds / Interval), 0, count - 1)];
    }
}

/// <summary>Makes posters and filmstrips in the background and keeps them on disk.</summary>
public sealed class ThumbnailService : IDisposable
{
    private const int StripHeight = 72, MaxPictures = 240, PosterWidth = 320;

    private readonly Dictionary<string, Filmstrip> _strips = new(StringComparer.OrdinalIgnoreCase);
    // Apart, so that one picture of a file doesn't wait for the strips of the others.
    private readonly SemaphoreSlim _posterSlots = new(2), _stripSlots = new(2);
    private readonly CancellationTokenSource _closing = new();

    /// <summary>Raised on a background thread when a strip has new pictures. The argument is the file.</summary>
    public event Action<string>? StripChanged;

    // ── Posters ─────────────────────────────────────────────────────────────

    /// <summary>One representative picture, skipping black starts.</summary>
    public async Task<BitmapSource?> PosterAsync(string path, MediaInfo info)
    {
        if (!info.HasVideo)
            return null;
        try
        {
            await _posterSlots.WaitAsync(_closing.Token).ConfigureAwait(false);
            try
            {
                return await Task.Run(() => MakePoster(path, info), _closing.Token).ConfigureAwait(false);
            }
            finally
            {
                _posterSlots.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or OpenCvSharp.OpenCVException or OpenCvSharp.OpenCvSharpException or UnauthorizedAccessException)
        {
            Log.Warn($"Thumbnail of {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    private static BitmapSource? MakePoster(string path, MediaInfo info)
    {
        int width = PosterWidth, height = Math.Max(2, (int)Math.Round(PosterWidth / Math.Clamp(info.AspectRatio, 0.2, 5) / 2) * 2);
        if (height > PosterWidth)
            (width, height) = (Math.Max(2, PosterWidth * width / height / 2 * 2), PosterWidth);

        if (info.IsImage)
        {
            using var original = StillImages.LoadOrPlaceholder(path);
            using var small = FrameConverter.Resize(original, width, height);
            return ToBitmap(small);
        }

        using var reader = new VideoReader(path, info);
        PixelBuffer? best = null;
        double bestScore = -1;
        try
        {
            foreach (double part in new[] { 0.12, 0.35, 0.6 })
            {
                if (reader.Read(Math.Min(info.Duration * part, 20 * part)) is not { } picture)
                    continue;
                var candidate = FrameConverter.Convert(picture, info, width, height);
                double score = Contrast(candidate);
                if (score > bestScore)
                {
                    best?.Dispose();
                    (best, bestScore) = (candidate, score);
                }
                else
                {
                    candidate.Dispose();
                }
                if (score > 24)
                    break;
            }
            return best is null ? null : ToBitmap(best);
        }
        finally
        {
            best?.Dispose();
        }
    }

    /// <summary>Standard deviation of the brightness: near zero for black, white or out-of-focus walls.</summary>
    private static unsafe double Contrast(PixelBuffer picture)
    {
        double sum = 0, squares = 0;
        int n = 0;
        for (int y = 0; y < picture.Height; y += 4)
        {
            byte* row = picture.Row(y);
            for (int x = 0; x < picture.Width; x += 4, n++)
            {
                double v = row[x * 4 + 1];
                sum += v;
                squares += v * v;
            }
        }
        return Math.Sqrt(Math.Max(0, squares / n - sum / n * (sum / n)));
    }

    internal static BitmapSource ToBitmap(PixelBuffer picture)
    {
        var bitmap = BitmapSource.Create(picture.Width, picture.Height, 96, 96, picture.IsOpaque ? PixelFormats.Bgr32 : PixelFormats.Pbgra32, null, picture.Pointer, (int)picture.ByteCount, picture.Stride);
        bitmap.Freeze();
        return bitmap;
    }

    public static byte[] ToJpeg(BitmapSource picture, int quality = 82)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    public static BitmapSource? FromJpeg(byte[] data)
    {
        try
        {
            var picture = BitmapFrame.Create(new MemoryStream(data), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            picture.Freeze();
            return picture;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    // ── Filmstrips ──────────────────────────────────────────────────────────

    /// <summary>The strip of a video. It may still be filling up; <see cref="StripChanged"/> tells when there is more.</summary>
    public Filmstrip? StripOf(string path, MediaInfo info)
    {
        if (!info.HasVideo || info.IsImage || info.Duration <= 0)
            return null;
        lock (_strips)
        {
            if (_strips.TryGetValue(path, out var known))
                return known;

            double interval = Math.Max(0.5, info.Duration / MaxPictures);
            int height = StripHeight, width = Math.Clamp((int)Math.Round(StripHeight * info.AspectRatio / 2) * 2, 16, 320);
            var strip = new Filmstrip(interval, (int)Math.Ceiling(info.Duration / interval), width, height);
            _strips[path] = strip;
            Task.Run(() => FillAsync(path, info, strip));
            return strip;
        }
    }

    public void Forget(string path)
    {
        lock (_strips)
            _strips.Remove(path);
    }

    private async Task FillAsync(string path, MediaInfo info, Filmstrip strip)
    {
        var cache = Path.Combine(AppPaths.ThumbnailCache, MediaProbe.CacheKey(path, "strip3") + ".strip");
        try
        {
            if (!Load(cache, strip))
            {
                await _stripSlots.WaitAsync(_closing.Token).ConfigureAwait(false);
                try
                {
                    // Every picture of these formats is complete, so jumping is cheaper than reading it all.
                    bool intraOnly = info.VideoCodec is "prores" or "dnxhd" or "mjpeg" or "dvvideo" or "rawvideo" or "cfhd" or "gif";
                    if (intraOnly || !FFmpeg.IsAvailable || !await FillWithFfmpegAsync(path, info, strip).ConfigureAwait(false))
                        FillWithReader(path, info, strip);
                }
                finally
                {
                    _stripSlots.Release();
                }
                Save(cache, strip);
            }
            strip.IsComplete = true;
            StripChanged?.Invoke(path);
        }
        catch (OperationCanceledException)
        {
            // Closing.
        }
        catch (Exception ex) when (ex is IOException or OpenCvSharp.OpenCVException or OpenCvSharp.OpenCvSharpException or UnauthorizedAccessException or FFmpegException or System.ComponentModel.Win32Exception)
        {
            Log.Warn($"Filmstrip of {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    /// <summary>Decodes key frames only, which takes seconds even for an hour of footage.</summary>
    private async Task<bool> FillWithFfmpegAsync(string path, MediaInfo info, Filmstrip strip)
    {
        var arguments = new List<string> { "-v", "error", "-nostdin" };
        // Short clips have few key frames; read them whole so the pictures aren't repeated.
        if (info.Duration > 20)
            arguments.AddRange(new[] { "-skip_frame", "nokey" });
        arguments.AddRange(new[]
        {
            "-i", path, "-map", "0:v:0", "-an", "-sn",
            "-vf", string.Create(CultureInfo.InvariantCulture, $"setpts=PTS-STARTPTS,fps=1/{strip.Interval:0.####}:round=near,scale={strip.Width}:{strip.Height}:flags=area"),
            "-frames:v", strip.Capacity.ToString(CultureInfo.InvariantCulture), "-f", "rawvideo", "-pix_fmt", "rgb565le", "pipe:1"
        });

        using var process = new Process { StartInfo = FFmpeg.StartInfo(FFmpeg.RequireFfmpeg(), arguments) };
        process.StartInfo.StandardOutputEncoding = null;
        process.ErrorDataReceived += (_, _) => { };
        process.Start();
        ChildProcesses.Track(process);
        FFmpeg.TrySetPriority(process, ProcessPriorityClass.BelowNormal);
        process.BeginErrorReadLine();
        try
        {
            var buffer = new byte[strip.Width * strip.Height * 2];
            var output = process.StandardOutput.BaseStream;
            var lastReport = Stopwatch.StartNew();
            while (await output.ReadAtLeastAsync(buffer, buffer.Length, false, _closing.Token).ConfigureAwait(false) == buffer.Length)
            {
                strip.Add(Picture(buffer, 0, strip));
                if (lastReport.ElapsedMilliseconds > 250)
                {
                    StripChanged?.Invoke(path);
                    lastReport.Restart();
                }
            }
            await process.WaitForExitAsync(_closing.Token).ConfigureAwait(false);
            return strip.Count > 0;
        }
        catch (OperationCanceledException)
        {
            FFmpeg.Kill(process);
            throw;
        }
    }

    private void FillWithReader(string path, MediaInfo info, Filmstrip strip)
    {
        using var reader = new VideoReader(path, info);
        var lastReport = Stopwatch.StartNew();
        for (int i = strip.Count; i < strip.Capacity; i++)
        {
            _closing.Token.ThrowIfCancellationRequested();
            if (reader.Read(i * strip.Interval) is not { } decoded)
                break;
            using var picture = FrameConverter.Convert(decoded, info, strip.Width, strip.Height);
            var small = new FormatConvertedBitmap(ToBitmap(picture), PixelFormats.Bgr565, null, 0);
            small.Freeze();
            strip.Add(small);
            if (lastReport.ElapsedMilliseconds > 250)
            {
                StripChanged?.Invoke(path);
                lastReport.Restart();
            }
        }
    }

    private static BitmapSource Picture(byte[] data, int offset, Filmstrip strip)
    {
        int stride = strip.Width * 2;
        var picture = BitmapSource.Create(strip.Width, strip.Height, 96, 96, PixelFormats.Bgr565, null,
            offset == 0 && data.Length == stride * strip.Height ? data : data.AsSpan(offset, stride * strip.Height).ToArray(), stride);
        picture.Freeze();
        return picture;
    }

    private static void Save(string cache, Filmstrip strip)
    {
        if (strip.Count == 0)
            return;
        int stride = strip.Width * 2;
        var pixels = new byte[stride * strip.Height * strip.Count];
        for (int i = 0; i < strip.Count; i++)
            strip[i]!.CopyPixels(pixels, stride, i * stride * strip.Height);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(strip.Count);
            writer.Write(strip.Width);
            writer.Write(strip.Height);
            using var packed = new System.IO.Compression.BrotliStream(stream, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true);
            packed.Write(pixels);
        }
        PressPlay.Serialization.ProjectSerializer.WriteAtomically(cache, stream.ToArray());
    }

    private static bool Load(string cache, Filmstrip strip)
    {
        try
        {
            if (!File.Exists(cache))
                return false;
            using var stream = File.OpenRead(cache);
            using var reader = new BinaryReader(stream);
            int count = reader.ReadInt32();
            if (count is < 1 or > MaxPictures * 2 || reader.ReadInt32() != strip.Width || reader.ReadInt32() != strip.Height)
                return false;
            using var unpacked = new System.IO.Compression.BrotliStream(stream, System.IO.Compression.CompressionMode.Decompress);
            var pixels = new byte[strip.Width * 2 * strip.Height];
            for (int i = 0; i < count; i++)
            {
                unpacked.ReadExactly(pixels);
                strip.Add(Picture((byte[])pixels.Clone(), 0, strip));
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _closing.Cancel();
        lock (_strips)
            _strips.Clear();
    }
}
