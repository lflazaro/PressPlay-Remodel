using PressPlay.Rendering;

namespace PressPlay.Export;

public enum DeliveryGroup
{
    Broadcast,
    Web,
    Newsroom,
    Custom
}

/// <summary>Which sound goes with the pictures.</summary>
public enum SoundVersion
{
    Full,
    /// <summary>International sound: everything except the voice-over, so another station can add its own.</summary>
    WithoutVoiceOver,
    None
}

/// <summary>
/// Everything a destination asks for: size, codec, bit rate, loudness… The person exporting only has to know
/// where the piece is going.
/// </summary>
public sealed record Delivery
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public DeliveryGroup Group { get; init; } = DeliveryGroup.Custom;

    /// <summary>Added to the file name.</summary>
    public string Suffix { get; init; } = "";

    /// <summary>File extension without the dot; it also decides the container.</summary>
    public string Container { get; init; } = "mp4";

    // ── Picture ─────────────────────────────────────────────────────────────

    /// <summary>ffmpeg name of the format, or empty for sound only.</summary>
    public string Codec { get; init; } = "h264";

    /// <summary>Set when only one encoder will do.</summary>
    public string Encoder { get; init; } = "";

    /// <summary>The format needs something the hardware encoders don't do.</summary>
    public bool NeedsSoftware { get; init; }

    /// <summary>0 = same as the project.</summary>
    public int Width { get; init; }
    public int Height { get; init; }

    /// <summary>0 = same as the project.</summary>
    public double Fps { get; init; }

    /// <summary>1080i, top field first.</summary>
    public bool IsInterlaced { get; init; }

    public ReframeMode Reframe { get; init; } = ReframeMode.Crop;

    /// <summary>Megabits per second for 1080 lines at 25 fps. Scaled to the real size. 0 = constant quality.</summary>
    public double VideoMbps { get; init; }

    /// <summary>The bit rate must be constant and exactly the one given.</summary>
    public bool IsConstantBitRate { get; init; }

    /// <summary>Quality for constant quality encoding: 0 best … 51 worst, as in x264.</summary>
    public int Quality { get; init; } = 19;

    /// <summary>Fits the file into this many megabytes. 0 = no limit.</summary>
    public double MaxMegabytes { get; init; }

    public bool IncludeGraphics { get; init; } = true;

    /// <summary>Burns the captions into the picture.</summary>
    public bool IncludeCaptions { get; init; } = true;

    /// <summary>Writes an .srt next to the video.</summary>
    public bool WriteCaptionFile { get; init; }

    /// <summary>Text shown with the running timecode, for copies to be reviewed.</summary>
    public string? BurnIn { get; init; }

    // ── Sound ───────────────────────────────────────────────────────────────

    public SoundVersion Sound { get; init; } = SoundVersion.Full;
    public string AudioCodec { get; init; } = "aac";
    public int AudioKbps { get; init; } = 192;

    /// <summary>Four mono tracks: 1-2 programme, 3-4 international sound. What a playout server expects.</summary>
    public bool SplitTracks { get; init; }

    /// <summary>Programme loudness in LUFS, or null to leave it as mixed.</summary>
    public double? LoudnessTarget { get; init; } = -16;

    /// <summary>Highest true peak in dBTP.</summary>
    public double PeakCeiling { get; init; } = -1;

    /// <summary>Extra ffmpeg options for the output, as typed by an expert.</summary>
    public string ExtraArguments { get; init; } = "";

    /// <summary>Longest programme the destination accepts, in seconds. 0 = no limit.</summary>
    public double MaxSeconds { get; init; }

    public bool HasVideo => Codec.Length > 0;
    public bool HasAudio => Sound != SoundVersion.None;

    /// <summary>Size of the picture for a project.</summary>
    public (int Width, int Height) SizeFor(int projectWidth, int projectHeight)
    {
        int w = Width, h = Height;
        if (w <= 0 && h <= 0)
            (w, h) = (projectWidth, projectHeight);
        else if (w <= 0)
            w = (int)Math.Round((double)h * projectWidth / projectHeight);
        else if (h <= 0)
            h = (int)Math.Round((double)w * projectHeight / projectWidth);
        return (Math.Max(2, (w + 1) / 2 * 2), Math.Max(2, (h + 1) / 2 * 2));
    }

    /// <summary>The same destination can be written with another format, because nobody demands this one.</summary>
    public bool IsFlexible => HasVideo && Encoder.Length == 0 && !NeedsSoftware && Group != DeliveryGroup.Broadcast;

    /// <summary>This delivery written by a certain encoder, if the destination leaves room for it.</summary>
    public Delivery With(VideoEncoder encoder)
    {
        if (!IsFlexible || encoder.Codec == Codec)
            return this;
        var container = Containers.BestFor(encoder.Codec, Container);
        // Formats made for editing don't work with a bit rate: they take what they need.
        bool usesRate = encoder.Codec is "h264" or "hevc" or "av1" or "vvc" or "vp9" or "vp8" or "mpeg2video" or "mpeg1video" or "mpeg4" or "mjpeg" or "theora" or "wmv2" or "flv1";
        return this with { Codec = encoder.Codec, Encoder = encoder.Name, Container = container, AudioCodec = Containers.SoundFor(container, AudioCodec), VideoMbps = usesRate ? VideoMbps : 0 };
    }

    // ── The ones that come with the program ─────────────────────────────────

    public static readonly IReadOnlyList<Delivery> Standard = new Delivery[]
    {
        new()
        {
            Id = "tv-xdcam", Name = "TV playout", Group = DeliveryGroup.Broadcast, Suffix = "TV", Container = "mxf",
            Description = "MXF OP1a · XDCAM HD422 50 Mb/s · 1080i · 4 PCM tracks · −23 LUFS",
            Codec = "mpeg2video", Encoder = "mpeg2video", Width = 1920, Height = 1080, IsInterlaced = true, VideoMbps = 50, IsConstantBitRate = true,
            AudioCodec = "pcm_s24le", SplitTracks = true, LoudnessTarget = -23, IncludeCaptions = false, WriteCaptionFile = true
        },
        new()
        {
            Id = "tv-dvbt2", Name = "DVB-T2 transmission", Group = DeliveryGroup.Broadcast, Suffix = "DVBT2", Container = "ts",
            Description = "MPEG-TS · H.264 High 1080p 12 Mb/s constant · AC-3 · −23 LUFS",
            Codec = "h264", Width = 1920, Height = 1080, VideoMbps = 12, IsConstantBitRate = true,
            AudioCodec = "ac3", AudioKbps = 384, LoudnessTarget = -23
        },
        new()
        {
            Id = "tv-exchange", Name = "Clean feed for other stations", Group = DeliveryGroup.Broadcast, Suffix = "CLEAN", Container = "mxf",
            Description = "As TV playout, without graphics or voice-over",
            Codec = "mpeg2video", Encoder = "mpeg2video", Width = 1920, Height = 1080, IsInterlaced = true, VideoMbps = 50, IsConstantBitRate = true,
            AudioCodec = "pcm_s24le", LoudnessTarget = -23, IncludeCaptions = false, IncludeGraphics = false, Sound = SoundVersion.WithoutVoiceOver
        },
        new()
        {
            Id = "web", Name = "Website", Group = DeliveryGroup.Web, Suffix = "WEB",
            Description = "MP4 · H.264 · project size · high quality",
            VideoMbps = 8, AudioKbps = 192, LoudnessTarget = -16, WriteCaptionFile = true, IncludeCaptions = false
        },
        new()
        {
            Id = "youtube", Name = "YouTube", Group = DeliveryGroup.Web, Suffix = "YOUTUBE",
            Description = "MP4 · H.264 · project size · 384 kb/s sound · −14 LUFS",
            VideoMbps = 14, AudioKbps = 384, LoudnessTarget = -14, WriteCaptionFile = true, IncludeCaptions = false
        },
        new()
        {
            Id = "vertical", Name = "Reels, TikTok, Shorts", Group = DeliveryGroup.Web, Suffix = "VERTICAL",
            Description = "MP4 · 1080×1920 · captions on screen",
            Width = 1080, Height = 1920, VideoMbps = 9, LoudnessTarget = -14, MaxSeconds = 180
        },
        new()
        {
            Id = "square", Name = "Square feed", Group = DeliveryGroup.Web, Suffix = "SQUARE",
            Description = "MP4 · 1080×1080 · captions on screen",
            Width = 1080, Height = 1080, VideoMbps = 7, LoudnessTarget = -14
        },
        new()
        {
            Id = "x", Name = "X / Twitter", Group = DeliveryGroup.Web, Suffix = "X",
            Description = "MP4 · 1080 lines · up to 2 min 20 s · captions on screen",
            Height = 1080, VideoMbps = 8, LoudnessTarget = -14, MaxSeconds = 140, MaxMegabytes = 500
        },
        new()
        {
            Id = "message", Name = "WhatsApp, Telegram", Group = DeliveryGroup.Newsroom, Suffix = "MOBILE",
            Description = "MP4 · 720 lines · always under 16 MB",
            Height = 720, VideoMbps = 6, AudioKbps = 96, MaxMegabytes = 15.5
        },
        new()
        {
            Id = "review", Name = "Copy for review", Group = DeliveryGroup.Newsroom, Suffix = "REVIEW",
            Description = "MP4 · 540 lines · running timecode on screen",
            Height = 540, VideoMbps = 5, AudioKbps = 128, BurnIn = "FOR REVIEW · NOT FOR AIR"
        },
        new()
        {
            Id = "archive", Name = "Archive master", Group = DeliveryGroup.Newsroom, Suffix = "MASTER", Container = "mov",
            Description = "MOV · ProRes 422 HQ · uncompressed sound · project size",
            Codec = "prores", Encoder = "prores_ks", AudioCodec = "pcm_s24le", LoudnessTarget = null, IncludeCaptions = false, WriteCaptionFile = true
        },
        new()
        {
            Id = "radio", Name = "Radio", Group = DeliveryGroup.Newsroom, Suffix = "RADIO", Container = "wav",
            Description = "WAV · 48 kHz · 24 bit · −23 LUFS",
            Codec = "", AudioCodec = "pcm_s24le", LoudnessTarget = -23
        },
        new()
        {
            Id = "podcast", Name = "Podcast", Group = DeliveryGroup.Newsroom, Suffix = "PODCAST", Container = "mp3",
            Description = "MP3 · 192 kb/s · −16 LUFS",
            Codec = "", AudioCodec = "libmp3lame", AudioKbps = 192, LoudnessTarget = -16
        }
    };
}
