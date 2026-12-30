using System.Globalization;
using System.Text;
using PressPlay.Media;
using PressPlay.Models;

namespace PressPlay.Export;

/// <summary>Bit rates and size worked out for one delivery of one programme.</summary>
public sealed record EncodingPlan(int Width, int Height, double Fps, double VideoKbps, int AudioKbps, double Seconds)
{
    /// <summary>Rough size of the file in megabytes, or null when it depends on the content.</summary>
    public double? Megabytes => VideoKbps > 0 || AudioKbps > 0 ? (VideoKbps + AudioKbps) * Seconds / 8 / 1000 * 1.01 : null;
}

/// <summary>Turns a delivery into ffmpeg options. Every family of encoders has its own names for the same things.</summary>
public static class EncoderArguments
{
    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string K(double kbps) => $"{Math.Max(1, Math.Round(kbps)).ToString("0", CultureInfo.InvariantCulture)}k";

    /// <summary>Options that go before the inputs for encoders that need the picture in graphics memory.</summary>
    internal static string[] DeviceFor(VideoEncoder encoder) => encoder.Kind switch
    {
        EncoderKind.Vulkan => new[] { "-init_hw_device", "vulkan=gpu", "-filter_hw_device", "gpu" },
        EncoderKind.Direct3D => new[] { "-init_hw_device", "d3d12va=gpu", "-filter_hw_device", "gpu" },
        _ => Array.Empty<string>()
    };

    internal static string UploadFor(VideoEncoder encoder) =>
        encoder.Kind is EncoderKind.Vulkan or EncoderKind.Direct3D ? "format=nv12,hwupload" : "";

    /// <summary>Keeps more colour detail than 4:2:0, so graphics have to be handed over as RGB.</summary>
    public static bool WantsFullColor(Delivery delivery, VideoEncoder encoder) =>
        encoder.Codec is "mpeg2video" && delivery.Container == "mxf" || encoder.Codec is "prores" or "dnxhd" or "cfhd" or "ffv1" or "huffyuv" or "ffvhuff" or "utvideo" or "rawvideo" or "png" or "qtrle" or "gif" or "v210" or "magicyuv";

    /// <summary>Frame rate of the delivery. Interlaced television only comes in two.</summary>
    public static double FpsFor(Delivery delivery, double projectFps)
    {
        if (delivery.Fps > 0)
            return FrameRates.Exact(delivery.Fps);
        if (!delivery.IsInterlaced)
            return FrameRates.Exact(projectFps);
        return Math.Abs(projectFps - 25) < 0.5 || Math.Abs(projectFps - 50) < 0.5 || projectFps < 25.5 ? 25 : FrameRates.Exact(29.97);
    }

    public static EncodingPlan Plan(Delivery delivery, int projectWidth, int projectHeight, double projectFps, double seconds)
    {
        var (width, height) = delivery.SizeFor(projectWidth, projectHeight);
        double fps = FpsFor(delivery, projectFps);
        int audio = !delivery.HasAudio ? 0 : delivery.AudioCodec.StartsWith("pcm_s24", StringComparison.Ordinal) ? 1152 * (delivery.SplitTracks ? 4 : 2)
            : delivery.AudioCodec.StartsWith("pcm_", StringComparison.Ordinal) ? 768 * 2 : delivery.AudioKbps;

        double video = 0;
        if (delivery.HasVideo && delivery.VideoMbps > 0)
        {
            video = delivery.VideoMbps * 1000;
            if (!delivery.IsConstantBitRate)
            {
                // Twice the pixels don't need twice the bits. Newer formats need fewer.
                video *= Math.Pow((double)width * height * fps / (1920.0 * 1080 * 25), 0.75);
                video *= delivery.Codec switch { "hevc" or "vp9" => 0.65, "av1" => 0.55, "mpeg2video" => 2.2, "mjpeg" => 6, _ => 1 };
            }
        }
        else if (delivery.Codec == "prores")
        {
            video = 184_000 * ((double)width * height * fps / (1920.0 * 1080 * 25));
        }

        if (delivery.MaxMegabytes > 0 && seconds > 0 && delivery.HasVideo)
        {
            double available = delivery.MaxMegabytes * 8 * 1000 / seconds * 0.96 - audio;
            if (video <= 0 || video > available)
                video = Math.Max(80, available);
            // Few bits look better on fewer pixels.
            double needed = 0.055 * width * height * fps / 1000;
            if (video < needed && delivery.Height > 480)
            {
                double shrink = Math.Max(0.4, Math.Sqrt(video / needed));
                width = Math.Max(2, (int)Math.Round(width * shrink / 4) * 4);
                height = Math.Max(2, (int)Math.Round(height * shrink / 4) * 4);
            }
        }
        return new EncodingPlan(width, height, fps, video, audio, seconds);
    }

    // ── Filters ─────────────────────────────────────────────────────────────

    /// <summary>What ffmpeg still has to do to the finished pictures.</summary>
    public static string Filters(Delivery delivery, VideoEncoder encoder, EncodingPlan plan, int inputWidth, int inputHeight, double inputFps, bool inputIsRgb)
    {
        var filters = new List<string>();
        if (inputWidth != plan.Width || inputHeight != plan.Height)
            filters.Add($"scale={plan.Width}:{plan.Height}:flags=lanczos+accurate_rnd{(inputIsRgb ? ":out_color_matrix=bt709:out_range=tv" : "")}");
        else if (inputIsRgb && PixelFormat(delivery, encoder) is { } wanted && !wanted.StartsWith("rgb", StringComparison.Ordinal) && !wanted.StartsWith("bgr", StringComparison.Ordinal) && !wanted.StartsWith("gbr", StringComparison.Ordinal))
            filters.Add("scale=out_color_matrix=bt709:out_range=tv:flags=accurate_rnd");

        if (delivery.IsInterlaced)
        {
            // 50 or 60 pictures per second become real fields; with 25 or 30 both fields come from one picture.
            if (inputFps > plan.Fps * 1.5)
            {
                if (Math.Abs(inputFps - plan.Fps * 2) > 0.01)
                    filters.Add($"fps={FrameRates.ToFfmpeg(plan.Fps * 2)}");
                filters.Add("format=yuv422p,interlace=scan=tff:lowpass=complex");
            }
            else if (Math.Abs(inputFps - plan.Fps) > 0.001)
            {
                filters.Add($"fps={FrameRates.ToFfmpeg(plan.Fps)}");
            }
            filters.Add("setfield=tff");
        }
        else if (Math.Abs(inputFps - plan.Fps) > 0.001)
        {
            filters.Add($"fps={FrameRates.ToFfmpeg(plan.Fps)}");
        }

        if (UploadFor(encoder) is { Length: > 0 } upload)
            filters.Add(upload);
        else if (PixelFormat(delivery, encoder) is { } format)
            filters.Add($"format={format}");
        return string.Join(",", filters);
    }

    /// <summary>Null = let ffmpeg pick the closest one the encoder accepts.</summary>
    private static string? PixelFormat(Delivery delivery, VideoEncoder encoder) => encoder.Codec switch
    {
        "mpeg2video" when encoder.Name == "mpeg2video" => delivery.Container == "mxf" ? "yuv422p" : "yuv420p",
        "prores" => "yuv422p10le",
        "dnxhd" => "yuv422p",
        "h264" or "hevc" or "av1" or "vp9" or "vp8" => encoder.IsHardware ? "nv12" : "yuv420p",
        "mjpeg" when !encoder.IsHardware => "yuvj420p",
        _ => null
    };

    // ── Encoders ────────────────────────────────────────────────────────────

    public static List<string> Video(Delivery delivery, VideoEncoder encoder, EncodingPlan plan)
    {
        var a = new List<string> { "-c:v", encoder.Name };
        void Add(params string[] values) => a.AddRange(values);
        double kbps = plan.VideoKbps;
        bool constant = delivery.IsConstantBitRate, byRate = kbps > 0;
        double max = constant ? kbps : kbps * 1.5, buffer = constant ? kbps : kbps * 2;
        int quality = delivery.Quality, gop = (int)Math.Round(plan.Fps * (constant ? 0.96 : 2));

        void Rates(bool minimum = false)
        {
            Add("-b:v", K(kbps), "-maxrate", K(max), "-bufsize", K(buffer));
            if (minimum && constant)
                Add("-minrate", K(kbps));
        }

        switch (encoder.Name)
        {
            case "libx264":
                Add("-preset", constant || kbps > 20_000 ? "fast" : "medium", "-profile:v", "high");
                if (byRate) Rates(true);
                else Add("-crf", N(quality));
                if (constant) Add("-x264-params", "nal-hrd=cbr:force-cfr=1");
                break;

            case "libx265":
                Add("-preset", "fast", "-x265-params", "log-level=error");
                if (byRate) Rates();
                else Add("-crf", N(quality + 3));
                break;

            case "libsvtav1":
                Add("-preset", "8");
                if (byRate) Add("-b:v", K(kbps));
                else Add("-crf", N(quality + 11));
                break;

            case "libaom-av1":
                Add("-cpu-used", "6", "-row-mt", "1", "-tiles", "2x2");
                if (byRate) Add("-b:v", K(kbps));
                else Add("-crf", N(quality + 9), "-b:v", "0");
                break;

            case "libvpx-vp9":
            case "libvpx":
                Add("-deadline", "good", "-cpu-used", "4");
                if (encoder.Name == "libvpx-vp9") Add("-row-mt", "1", "-tile-columns", "2");
                if (byRate) Add("-b:v", K(kbps), "-maxrate", K(max));
                else Add("-crf", N(quality + 12), "-b:v", "0");
                break;

            case "mpeg2video" when delivery.Container == "mxf":
                // XDCAM HD422: long GOP, constant 50 Mb/s, 10-bit DC and the non-linear quantiser.
                Add("-b:v", K(kbps), "-minrate", K(kbps), "-maxrate", K(kbps), "-bufsize", "36408333", "-rc_init_occupancy", "27306249");
                Add("-bf", "2", "-dc", "10", "-intra_vlc", "1", "-non_linear_quant", "1", "-qmin", "1", "-qmax", "12", "-sc_threshold", "1000000000");
                if (delivery.IsInterlaced) Add("-flags", "+ildct+ilme");
                gop = plan.Fps > 26 ? 15 : 12;
                break;

            case "mpeg2video":
                if (byRate) Rates(true);
                else Add("-q:v", "3");
                Add("-bf", "2");
                break;

            case "prores_ks":
                Add("-profile:v", "3", "-vendor", "apl0", "-qscale:v", "9");
                gop = 0;
                break;

            case "dnxhd":
                Add("-profile:v", "dnxhr_hq");
                gop = 0;
                break;

            default:
                switch (encoder.Kind)
                {
                    case EncoderKind.Nvidia:
                        Add("-preset", "p4", "-tune", "hq");
                        if (constant) Add("-rc", "cbr", "-b:v", K(kbps), "-maxrate", K(kbps), "-bufsize", K(kbps));
                        else if (byRate) { Add("-rc", "vbr"); Rates(); }
                        else Add("-rc", "vbr", "-cq", N(quality + 2), "-b:v", "0");
                        Add("-spatial-aq", "1");
                        if (encoder.Codec == "h264") Add("-profile:v", "high", "-bf", "2");
                        break;

                    case EncoderKind.Intel:
                        Add("-preset", "medium");
                        if (byRate) Rates();
                        else Add("-global_quality", N(quality + 2));
                        break;

                    case EncoderKind.Amd:
                        Add("-usage", "transcoding", "-quality", "balanced");
                        if (constant) Add("-rc", "cbr", "-b:v", K(kbps), "-maxrate", K(kbps), "-bufsize", K(kbps));
                        else if (byRate) { Add("-rc", "vbr_peak"); Rates(); }
                        else Add("-rc", "cqp", "-qp_i", N(quality + 1), "-qp_p", N(quality + 3));
                        break;

                    case EncoderKind.Windows:
                        Add("-hw_encoding", "1");
                        if (byRate) Add("-rate_control", constant ? "cbr" : "pc_vbr", "-b:v", K(kbps), "-maxrate", K(max));
                        else Add("-rate_control", "quality", "-quality", N(Math.Clamp(100 - (quality - 10) * 2.2, 30, 95)));
                        break;

                    case EncoderKind.Vulkan or EncoderKind.Direct3D:
                        if (byRate) Add("-b:v", K(kbps), "-maxrate", K(max));
                        else Add("-qp", N(quality + 3));
                        break;

                    default:
                        // Any other encoder of ffmpeg with its own defaults, plus the bit rate if there is one.
                        if (byRate) Add("-b:v", K(kbps));
                        gop = 0;
                        break;
                }
                break;
        }

        if (gop > 0)
            Add("-g", gop.ToString(CultureInfo.InvariantCulture));
        if (encoder.Codec is "h264" or "hevc" or "mpeg2video" or "av1" or "vp9" or "prores" or "dnxhd")
            Add("-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv");
        if (encoder.Codec == "hevc" && delivery.Container is "mp4" or "mov")
            Add("-tag:v", "hvc1");
        return a;
    }

    public static List<string> Audio(Delivery delivery)
    {
        var a = new List<string> { "-c:a", delivery.AudioCodec, "-ar", "48000" };
        if (!delivery.AudioCodec.StartsWith("pcm_", StringComparison.Ordinal) && delivery.AudioCodec is not ("flac" or "alac") && delivery.AudioKbps > 0)
            a.AddRange(new[] { "-b:a", $"{delivery.AudioKbps}k" });
        return a;
    }

    public static List<string> Container(Delivery delivery, StoryInfo story, BrandKit brand, string name, EncodingPlan plan)
    {
        var a = new List<string>();
        void Tag(string key, string value)
        {
            if (value.Trim().Length > 0)
                a.AddRange(new[] { "-metadata", $"{key}={value.Trim()}" });
        }

        switch (delivery.Container)
        {
            case "mp4" or "m4a" or "mov":
                a.AddRange(new[] { "-movflags", "+faststart" });
                goto default;
            case "mxf":
                a.AddRange(new[] { "-timecode", "10:00:00:00" });
                Tag("title", name);
                break;
            case "ts":
                Tag("service_name", name);
                Tag("service_provider", brand.StationName.Length > 0 ? brand.StationName : "PressPlay");
                if (delivery.IsConstantBitRate)
                    a.AddRange(new[] { "-muxrate", K((plan.VideoKbps + plan.AudioKbps) * 1.12 + 300), "-pcr_period", "20" });
                break;
            default:
                Tag("title", story.Headline.Length > 0 ? story.Headline : name);
                Tag("artist", story.Reporter);
                if (delivery.HasVideo)
                    Tag("comment", brand.StationName);
                break;
        }
        a.AddRange(SplitCommandLine(delivery.ExtraArguments));
        a.AddRange(new[] { "-f", Format(delivery.Container) });
        return a;
    }

    /// <summary>Name of the ffmpeg muxer for an extension.</summary>
    public static string Format(string container) => container.ToLowerInvariant() switch
    {
        "ts" or "m2ts" or "mts" => "mpegts",
        "mkv" => "matroska",
        "m4a" => "ipod",
        "m4v" => "mp4",
        "mpg" or "mpeg" => "mpeg",
        "wmv" => "asf",
        "aac" => "adts",
        "3gp" => "3gp",
        var other => other
    };

    /// <summary>Splits options as a terminal would, honouring quotes.</summary>
    internal static List<string> SplitCommandLine(string text)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        char quote = '\0';
        bool any = false;
        foreach (char c in text)
        {
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                else current.Append(c);
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                any = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0 || any)
                    result.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(c);
            }
        }
        if (current.Length > 0 || any)
            result.Add(current.ToString());
        return result;
    }
}
