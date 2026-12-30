using System.Text.Json.Serialization;

namespace PressPlay.Models;

/// <summary>
/// What ffprobe says about a file. Immutable, so any thread may read it, and stored in the project so
/// opening a project never has to analyse the media again.
/// </summary>
public sealed record MediaInfo
{
    public double Duration { get; init; }
    public bool HasVideo { get; init; }
    public bool HasAudio { get; init; }
    public bool IsImage { get; init; }

    /// <summary>Stored size, before rotation and pixel shape.</summary>
    public int CodedWidth { get; init; }
    public int CodedHeight { get; init; }

    /// <summary>Size as it must be shown.</summary>
    public int Width { get; init; }
    public int Height { get; init; }

    public double Fps { get; init; }

    /// <summary>Phones record with a variable frame rate.</summary>
    public bool IsVariableFrameRate { get; init; }

    /// <summary>Clockwise rotation stored by phones, already applied to <see cref="Width"/> and <see cref="Height"/>.</summary>
    public int Rotation { get; init; }

    public string VideoCodec { get; init; } = "";
    public string PixelFormat { get; init; } = "";
    public string ColorMatrix { get; init; } = "";
    public string ColorTransfer { get; init; } = "";
    public string ColorPrimaries { get; init; } = "";
    public string FieldOrder { get; init; } = "";

    public string AudioCodec { get; init; } = "";
    public int AudioChannels { get; init; }
    public int AudioSampleRate { get; init; }

    /// <summary>Broadcast cameras keep each microphone on its own mono track. The first two become left and right.</summary>
    public bool HasSeparateMonoTracks { get; init; }

    /// <summary>Seconds between the start of the file and its first picture.</summary>
    public double VideoStartOffset { get; init; }

    public long BitRate { get; init; }
    public long FileSize { get; init; }
    public DateTime FileTimeUtc { get; init; }

    // Capture metadata. Its presence or absence matters when verifying where footage comes from.
    public DateTime? CreationTimeUtc { get; init; }
    public string Location { get; init; } = "";
    public string Device { get; init; } = "";
    public string Software { get; init; } = "";

    [JsonIgnore]
    public bool IsInterlaced => FieldOrder is "tt" or "bb" or "tb" or "bt";

    [JsonIgnore]
    public bool IsHdr => ColorTransfer is "arib-std-b67" or "smpte2084";

    [JsonIgnore]
    public bool IsVertical => Height > Width;

    /// <summary>Heavy enough to be worth a lighter editing copy.</summary>
    [JsonIgnore]
    public bool IsHeavy => HasVideo && !IsImage && (IsHdr || (long)Width * Height > 1920L * 1200 || (VideoCodec is "hevc" or "av1" or "vp9" && (long)Width * Height > 1280L * 720));

    [JsonIgnore]
    public double AspectRatio => Height > 0 ? (double)Width / Height : 16.0 / 9;

    [JsonIgnore]
    public bool HasCaptureMetadata => CreationTimeUtc is not null || Location.Length > 0 || Device.Length > 0;
}
