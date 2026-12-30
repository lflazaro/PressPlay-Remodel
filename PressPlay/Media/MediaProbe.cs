using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using PressPlay.Common;
using PressPlay.Models;
using PressPlay.Rendering;
using SkiaSharp;

namespace PressPlay.Media;

/// <summary>Reads the properties of media files from their headers, without decoding them.</summary>
public static class MediaProbe
{
    public static async Task<MediaInfo> ProbeAsync(string path, CancellationToken cancellation = default)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
            throw new FileNotFoundException("The file no longer exists.", path);

        if (FileFormats.IsImage(path))
            return await Task.Run(() => ProbeImage(file), cancellation).ConfigureAwait(false);

        if (FFmpeg.FfprobePath is null)
            return await Task.Run(() => ProbeWithOpenCv(file), cancellation).ConfigureAwait(false);

        var result = await FFmpeg.RunAsync(FFmpeg.FfprobePath,
            new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path }, cancellation).ConfigureAwait(false);
        result.ThrowIfFailed("The file can't be read");
        return Parse(result.Output, file);
    }

    internal static MediaInfo Parse(string json, FileInfo file)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var format = root.TryGetProperty("format", out var f) ? f : default;
        var streams = root.TryGetProperty("streams", out var s) ? s.EnumerateArray().ToList() : new List<JsonElement>();

        var video = streams.Find(x => Text(x, "codec_type") == "video" && !IsCoverArt(x));
        var audio = streams.Where(x => Text(x, "codec_type") == "audio" && Int(x, "channels") > 0).ToList();
        bool hasVideo = video.ValueKind == JsonValueKind.Object;
        if (!hasVideo && audio.Count == 0)
            throw new FFmpegException("The file has neither picture nor sound.");

        double start = Number(Text(format, "start_time"));
        double duration = Number(Text(format, "duration"));

        var info = new MediaInfo
        {
            Duration = duration,
            BitRate = (long)Number(Text(format, "bit_rate")),
            FileSize = file.Length,
            FileTimeUtc = file.LastWriteTimeUtc
        };

        if (hasVideo)
        {
            double streamDuration = Number(Text(video, "duration"));
            double nominal = Ratio(Text(video, "r_frame_rate")), average = Ratio(Text(video, "avg_frame_rate"));
            bool variable = nominal > 0 && average > 0 && Math.Abs(nominal - average) / nominal > 0.01;
            double fps = variable || nominal is <= 0 or > 480 ? average : nominal;
            if (fps is <= 0 or > 480) fps = 25;

            int width = Int(video, "width"), height = Int(video, "height"), rotation = Rotation(video);
            double pixelAspect = Ratio(Text(video, "sample_aspect_ratio").Replace(':', '/'));
            int shownWidth = pixelAspect > 0 && Math.Abs(pixelAspect - 1) > 0.005 ? (int)Math.Round(width * pixelAspect) : width;
            bool sideways = rotation is 90 or 270;

            info = info with
            {
                HasVideo = true,
                Duration = streamDuration > 0 ? streamDuration : duration,
                CodedWidth = width,
                CodedHeight = height,
                Width = sideways ? height : shownWidth,
                Height = sideways ? shownWidth : height,
                Fps = FrameRates.Exact(fps),
                IsVariableFrameRate = variable,
                Rotation = rotation,
                VideoCodec = Text(video, "codec_name"),
                PixelFormat = Text(video, "pix_fmt"),
                ColorMatrix = Text(video, "color_space"),
                ColorTransfer = Text(video, "color_transfer"),
                ColorPrimaries = Text(video, "color_primaries"),
                FieldOrder = Text(video, "field_order"),
                VideoStartOffset = Math.Max(0, Number(Text(video, "start_time")) - start)
            };
        }

        if (audio.Count > 0)
        {
            // Broadcast cameras store one mono track per microphone.
            bool separateMono = audio.Count > 1 && Int(audio[0], "channels") == 1 && Int(audio[1], "channels") == 1;
            info = info with
            {
                HasAudio = true,
                AudioCodec = Text(audio[0], "codec_name"),
                AudioChannels = separateMono ? 2 : Int(audio[0], "channels"),
                AudioSampleRate = (int)Number(Text(audio[0], "sample_rate")),
                HasSeparateMonoTracks = separateMono
            };
        }

        var tags = Tags(format).Concat(hasVideo ? Tags(video) : Enumerable.Empty<KeyValuePair<string, string>>())
            .GroupBy(t => t.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);

        string Tag(params string[] names) => names.Select(n => tags.GetValueOrDefault(n)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";
        var maker = Tag("com.apple.quicktime.make", "com.android.manufacturer", "make");
        var model = Tag("com.apple.quicktime.model", "com.android.model", "model");
        return info with
        {
            CreationTimeUtc = ParseDate(Tag("com.apple.quicktime.creationdate", "creation_time", "date")),
            Location = FormatLocation(Tag("com.apple.quicktime.location.ISO6709", "location", "location-eng")),
            Device = model.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? model : $"{maker} {model}".Trim(),
            Software = Tag("com.apple.quicktime.software", "com.android.version", "encoder")
        };
    }

    private static MediaInfo ProbeImage(FileInfo file)
    {
        int width = 0, height = 0;
        using (var stream = file.OpenRead())
        using (var codec = SKCodec.Create(stream))
        {
            if (codec is not null)
            {
                bool sideways = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
                (width, height) = sideways ? (codec.Info.Height, codec.Info.Width) : (codec.Info.Width, codec.Info.Height);
            }
        }

        DateTime? taken = null;
        string device = "", software = "", location = "";
        try
        {
            using var stream = file.OpenRead();
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            if (width == 0)
                (width, height) = (frame.PixelWidth, frame.PixelHeight);
            if (frame.Metadata is BitmapMetadata meta)
            {
                if (DateTime.TryParse(meta.DateTaken, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var date))
                    taken = date;
                device = $"{meta.CameraManufacturer} {meta.CameraModel}".Trim();
                software = meta.ApplicationName ?? "";
                location = ReadGps(meta);
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            // Many formats carry no metadata.
        }

        if (width == 0 && Rendering.VectorImages.IsVector(file.FullName))
            (width, height) = Rendering.VectorImages.SizeOf(file.FullName);
        if (width == 0 || height == 0)
            throw new NotSupportedException("The image format isn't supported.");

        return new MediaInfo
        {
            IsImage = true,
            HasVideo = true,
            CodedWidth = width,
            CodedHeight = height,
            Width = width,
            Height = height,
            VideoCodec = file.Extension.TrimStart('.').ToLowerInvariant(),
            FileSize = file.Length,
            FileTimeUtc = file.LastWriteTimeUtc,
            CreationTimeUtc = taken,
            Device = device,
            Software = software,
            Location = location
        };
    }

    /// <summary>Enough to edit pictures when ffprobe isn't installed.</summary>
    private static MediaInfo ProbeWithOpenCv(FileInfo file)
    {
        VideoCapture capture;
        try
        {
            capture = VideoReader.Open(file.FullName);
        }
        catch (IOException)
        {
            throw new FFmpegException("FFmpeg not found. Set its folder in Preferences.");
        }

        using var opened = capture;

        double fps = capture.Fps is > 0 and < 480 ? capture.Fps : 25;
        return new MediaInfo
        {
            HasVideo = true,
            Duration = capture.FrameCount / fps,
            CodedWidth = capture.FrameWidth,
            CodedHeight = capture.FrameHeight,
            Width = capture.FrameWidth,
            Height = capture.FrameHeight,
            Fps = FrameRates.Exact(fps),
            FileSize = file.Length,
            FileTimeUtc = file.LastWriteTimeUtc
        };
    }

    /// <summary>Name for cached data. Changes when the file does.</summary>
    public static string CacheKey(string path, string variant = "")
    {
        var file = new FileInfo(path);
        var identity = $"{Path.GetFullPath(path).ToUpperInvariant()}|{(file.Exists ? file.Length : 0)}|{(file.Exists ? file.LastWriteTimeUtc.Ticks : 0)}|{variant}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24];
    }

    /// <summary>Fingerprint of the content, to prove later that the original hasn't been altered.</summary>
    public static async Task<string> Sha256Async(string path, CancellationToken cancellation = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan | FileOptions.Asynchronous);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellation).ConfigureAwait(false)).ToLowerInvariant();
    }

    // ── ffprobe helpers ─────────────────────────────────────────────────────

    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString()
            : "";

    private static int Int(JsonElement e, string name) => (int)Number(Text(e, name));

    private static double Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : 0;

    private static double Ratio(string text)
    {
        var parts = text.Split('/');
        if (parts.Length == 1)
            return Number(text);
        double den = Number(parts[1]);
        return den > 0 ? Number(parts[0]) / den : 0;
    }

    private static bool IsCoverArt(JsonElement stream) =>
        stream.TryGetProperty("disposition", out var d) && d.TryGetProperty("attached_pic", out var p) && p.TryGetInt32(out int v) && v == 1;

    /// <summary>ffprobe reports the counter-clockwise angle of the display matrix; we want how far to turn clockwise.</summary>
    private static int Rotation(JsonElement video)
    {
        double angle = 0;
        if (video.TryGetProperty("side_data_list", out var list))
            foreach (var side in list.EnumerateArray())
                if (side.TryGetProperty("rotation", out var r) && r.TryGetDouble(out double value))
                    angle = -value;
        if (angle == 0 && video.TryGetProperty("tags", out var tags))
            angle = Number(Text(tags, "rotate"));
        return ((int)Math.Round(angle / 90) * 90 % 360 + 360) % 360;
    }

    private static IEnumerable<KeyValuePair<string, string>> Tags(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("tags", out var tags))
            yield break;
        foreach (var tag in tags.EnumerateObject())
            yield return new(tag.Name, tag.Value.ToString());
    }

    private static DateTime? ParseDate(string text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) && date.Year is > 1990 and < 2100
            ? date
            : null;

    /// <summary>+39.4699-000.3763/ → 39.46990, -0.37630</summary>
    private static string FormatLocation(string iso6709)
    {
        var match = System.Text.RegularExpressions.Regex.Match(iso6709, @"^([+-]\d+(?:\.\d+)?)([+-]\d+(?:\.\d+)?)");
        return match.Success ? FormatCoordinates(Number(match.Groups[1].Value), Number(match.Groups[2].Value)) : "";
    }

    private static string FormatCoordinates(double latitude, double longitude) =>
        latitude == 0 && longitude == 0
            ? ""
            : string.Create(CultureInfo.InvariantCulture, $"{latitude:0.00000}, {longitude:0.00000}");

    private static string ReadGps(BitmapMetadata meta)
    {
        try
        {
            foreach (var root in new[] { "/app1/ifd/gps/", "/ifd/gps/" })
            {
                if (meta.GetQuery(root + "{ushort=2}") is not ulong[] lat || meta.GetQuery(root + "{ushort=4}") is not ulong[] lon || lat.Length < 3 || lon.Length < 3)
                    continue;
                static double Degrees(ulong[] v) => Part(v[0]) + Part(v[1]) / 60 + Part(v[2]) / 3600;
                static double Part(ulong v) => (uint)(v >> 32) is var den && den != 0 ? (uint)v / (double)den : 0;
                double a = Degrees(lat) * (meta.GetQuery(root + "{ushort=1}") as string == "S" ? -1 : 1);
                double o = Degrees(lon) * (meta.GetQuery(root + "{ushort=3}") as string == "W" ? -1 : 1);
                return FormatCoordinates(a, o);
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            Log.Info($"No GPS data: {ex.Message}");
        }
        return "";
    }
}
