using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using PressPlay.Common;
using PressPlay.Media;
using PressPlay.Models;

namespace PressPlay.Rendering;

/// <summary>
/// Decodes clips for an export. Each one is read from beginning to end by its own ffmpeg, already scaled and
/// with the right colours, in the format the encoder wants. Much faster than the preview decoder, but it can
/// only go forwards.
/// </summary>
public sealed class StreamDecoder(RenderTimeline timeline) : IDisposable
{
    /// <summary>Same tolerance as the preview, so both choose the same picture.</summary>
    private const double Epsilon = 0.0015;

    private readonly Dictionary<Guid, Lazy<Stream>> _streams = new();
    private readonly HashSet<Guid> _failed = new();
    private readonly Dictionary<Guid, TrackItem> _items = timeline.Tracks.SelectMany(t => t.Items).OfType<TrackItem>().ToDictionary(i => i.InstanceId);
    private readonly TrackItem[] _order = timeline.Tracks.Where(t => t.IsVisible).SelectMany(t => t.Items).OfType<TrackItem>().Where(i => i.IsEnabled).OrderBy(i => i.Position).ToArray();
    private bool _disposed;

    private sealed class Stream : IDisposable
    {
        public required int Width, Height;
        public required NamedPipeServerStream Pipe;
        public required Process Process;
        public required Task Connected;
        public int Next;
        public PlanarFrame? Last;
        public bool Ended;

        public void Dispose()
        {
            Last?.Dispose();
            Pipe.Dispose();
            FFmpeg.Kill(Process);
            Process.Dispose();
        }
    }

    public static bool Supports(TrackItem item, RenderMedia media) => FFmpeg.IsAvailable && media.Info.HasVideo && !media.Info.IsImage && item.Speed > 0;

    /// <summary>The picture of a clip at a timeline frame, or null if this decoder can't provide it. The caller disposes it.</summary>
    public PlanarFrame? Get(TrackItem item, RenderMedia media, int frame, int width, int height)
    {
        width = (width + 1) & ~1;
        height = (height + 1) & ~1;
        try
        {
            Lazy<Stream>? entry;
            lock (_streams)
            {
                if (_failed.Contains(item.InstanceId))
                    return null;
                if (_streams.TryGetValue(item.InstanceId, out entry) && entry.IsValueCreated && entry.Value is var old && (old.Width != width || old.Height != height || frame < old.Next - 1))
                {
                    old.Dispose();
                    entry = null;
                }
                entry ??= _streams[item.InstanceId] = new Lazy<Stream>(() => Open(item, media, frame, width, height));
            }

            var stream = entry.Value;
            while (stream.Next <= frame && !stream.Ended)
                ReadNext(stream);

            if (stream.Ended)
            {
                // Normal when a clip is longer than its file. Anywhere else something went wrong, and repeating
                // the last picture until the next cut would ruin the export without anybody noticing.
                double at = item.SourceFrameAt(stream.Next) * timeline.SecondsPerFrame;
                if (stream.Last is null || at < media.Info.Duration - 0.3)
                    throw new IOException($"it stopped at {at:0.0} s");
            }
            return stream.Last!.Share();
        }
        catch (Exception ex) when (ex is IOException or FFmpegException or TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            Log.Warn($"Direct decoding of {Path.GetFileName(media.Path)} failed, using the other decoder: {ex.Message}");
            lock (_streams)
            {
                _failed.Add(item.InstanceId);
                Close(item.InstanceId);
            }
            return null;
        }
    }

    private void Close(Guid id)
    {
        if (!_streams.Remove(id, out var entry) || !entry.IsValueCreated)
            return;
        try
        {
            entry.Value.Dispose();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or FFmpegException or System.ComponentModel.Win32Exception)
        {
            // It never started.
        }
    }

    private static void ReadNext(Stream stream)
    {
        stream.Connected.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();

        var picture = new PlanarFrame(stream.Width, stream.Height);
        int size = PlanarFrame.SizeOf(stream.Width, stream.Height);
        if (stream.Pipe.ReadAtLeast(picture.Data.AsSpan(0, size), size, throwOnEndOfStream: false) < size)
        {
            picture.Dispose();
            stream.Ended = true;
            return;
        }
        stream.Last?.Dispose();
        stream.Last = picture;
        stream.Next++;
    }

    /// <summary>Starts the decoders of clips that are about to appear and closes those that are over.</summary>
    public void Prepare(int frame, int horizon, Func<TrackItem, RenderMedia, (int Width, int Height)> sizeOf)
    {
        var upcoming = new List<Lazy<Stream>>();
        lock (_streams)
        {
            if (_disposed)
                return;
            foreach (var id in _streams.Keys.Where(id => _items.GetValueOrDefault(id) is not { } item || item.EndPosition <= frame).ToList())
                Close(id);

            foreach (var item in _order)
            {
                if (_streams.Count >= 5 || item.Position >= frame + horizon)
                    break;
                if (item.EndPosition <= frame || _streams.ContainsKey(item.InstanceId) || _failed.Contains(item.InstanceId))
                    continue;
                if (timeline.MediaOf(item) is not { IsAvailable: true } media || !Supports(item, media))
                    continue;
                var (width, height) = sizeOf(item, media);
                var entry = new Lazy<Stream>(() => Open(item, media, Math.Max(frame, item.Position), (width + 1) & ~1, (height + 1) & ~1));
                _streams[item.InstanceId] = entry;
                upcoming.Add(entry);
            }
        }

        // Starting a program takes a while, so it is done without holding anybody up.
        foreach (var entry in upcoming)
            try
            {
                _ = entry.Value;
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or FFmpegException or InvalidOperationException)
            {
                // The same error comes up again, and is dealt with, when the picture is asked for.
                Log.Info($"Decoder: {ex.Message}");
            }
    }

    private Stream Open(TrackItem item, RenderMedia media, int first, int width, int height)
    {
        var name = $"pressplay-in-{Guid.NewGuid():N}";
        var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, Math.Min(PlanarFrame.SizeOf(width, height) * 2, 24 << 20), 0);
        try
        {
            var process = new Process { StartInfo = FFmpeg.StartInfo(FFmpeg.RequireFfmpeg(), Arguments(item, media, first, width, height, $@"\\.\pipe\{name}"), redirectOutput: false) };
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    Log.Info($"Decoding {Path.GetFileName(media.Path)}: {e.Data}");
            };
            var connected = pipe.WaitForConnectionAsync();
            process.Start();
            ChildProcesses.Track(process);
            FFmpeg.TrySetPriority(process, ProcessPriorityClass.BelowNormal);
            process.BeginErrorReadLine();

            // If ffmpeg ends without ever opening the pipe, nobody else would wake up whoever is waiting.
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) =>
            {
                try
                {
                    if (!connected.IsCompleted)
                        pipe.Dispose();
                }
                catch (ObjectDisposedException) { }
            };
            return new Stream { Next = first, Width = width, Height = height, Pipe = pipe, Process = process, Connected = connected };
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    private List<string> Arguments(TrackItem item, RenderMedia media, int first, int width, int height, string target)
    {
        static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
        var info = media.Info;
        double source = Math.Max(0, item.SourceFrameAt(first) * timeline.SecondsPerFrame);

        // The picture on air at the first frame started earlier, so begin a little before it.
        double at = source + info.VideoStartOffset, seek = Math.Max(0, at - (info.IsVariableFrameRate ? 2 : 0.5));
        var arguments = new List<string> { "-v", "error", "-nostdin", "-y" };
        if (info.IsHeavy)
            arguments.AddRange(new[] { "-hwaccel", "auto" });
        if (seek > 0)
            arguments.AddRange(new[] { "-ss", N(seek) });
        arguments.AddRange(new[] { "-i", media.Path, "-map", "0:v:0", "-an", "-sn", "-dn" });

        var filters = new List<string>();
        if (info.IsInterlaced)
            filters.Add("bwdif=mode=send_frame");
        // One picture per timeline frame: the last one that had started by then.
        filters.Add($"setpts='(PTS*TB-{N(at - seek + Epsilon)})/{N(item.Speed)}/TB'");
        filters.Add($"fps={FrameRates.ToFfmpeg(timeline.Fps)}:round=up:start_time=0");
        filters.Add(ScaleFilter(info, width, height));
        arguments.AddRange(new[]
        {
            "-vf", string.Join(",", filters), "-frames:v", (item.EndPosition - first).ToString(CultureInfo.InvariantCulture),
            "-f", "rawvideo", "-pix_fmt", "nv12", target
        });
        return arguments;
    }

    /// <summary>Scales and brings any colour space to BT.709. Also used for the lighter editing copies, so both look alike.</summary>
    internal static string ScaleFilter(MediaInfo info, int width, int height)
    {
        if (info.IsHdr && FFmpeg.HasFilter("zscale") && FFmpeg.HasFilter("tonemap"))
        {
            var transfer = info.ColorTransfer == "smpte2084" ? "smpte2084" : "arib-std-b67";
            return $"zscale=w={width}:h={height}:f=bilinear:tin={transfer}:pin=bt2020:min=bt2020nc:rin=tv:t=linear:npl=203,format=gbrpf32le,zscale=p=bt709,tonemap=mobius:param=0.4:desat=0,zscale=t=bt709:m=bt709:r=tv,format=nv12";
        }

        var matrix = info.ColorMatrix switch
        {
            "bt470bg" or "smpte170m" or "fcc" => "bt601",
            "bt2020nc" or "bt2020c" => "bt2020",
            "bt709" => "bt709",
            _ => ColorMatrix.DecoderCorrection(info).IsIdentity ? "bt601" : "bt709"
        };
        bool rgb = info.PixelFormat.StartsWith("rgb", StringComparison.Ordinal) || info.PixelFormat.StartsWith("bgr", StringComparison.Ordinal) || info.PixelFormat.StartsWith("gbr", StringComparison.Ordinal);
        bool shrinks = info.Width > width * 1.5;
        return $"scale={width}:{height}:flags={(shrinks ? "area" : "bicubic")}+accurate_rnd+full_chroma_int{(rgb ? "" : $":in_color_matrix={matrix}")}:out_color_matrix=bt709:out_range=tv,format=nv12";
    }

    public void Dispose()
    {
        lock (_streams)
        {
            _disposed = true;
            foreach (var id in _streams.Keys.ToList())
                Close(id);
        }
    }
}
