namespace PressPlay.Export;

/// <summary>Which kinds of file can carry which formats.</summary>
public static class Containers
{
    public static readonly IReadOnlyList<(string Extension, string Name)> Video = new[]
    {
        ("mp4", "MP4"), ("mov", "MOV (QuickTime)"), ("mxf", "MXF (television)"), ("mkv", "MKV (Matroska)"), ("ts", "TS (transmission)"), ("webm", "WebM"), ("avi", "AVI"), ("gif", "GIF")
    };

    public static readonly IReadOnlyList<(string Extension, string Name)> Sound = new[]
    {
        ("wav", "WAV"), ("mp3", "MP3"), ("m4a", "M4A (AAC)"), ("flac", "FLAC"), ("opus", "Opus"), ("ogg", "OGG")
    };

    public static bool IsSound(string extension) => Sound.Any(s => s.Extension == extension);

    public static bool Accepts(string extension, string codec) => extension switch
    {
        "mp4" => codec is "h264" or "hevc" or "av1" or "vp9" or "mpeg4" or "mpeg2video" or "mjpeg" or "vvc",
        "mov" => codec is "h264" or "hevc" or "mpeg4" or "mpeg2video" or "prores" or "dnxhd" or "mjpeg" or "png" or "qtrle" or "cfhd" or "jpeg2000" or "dvvideo" or "rawvideo" or "v210",
        "mxf" => codec is "mpeg2video" or "h264" or "dnxhd" or "prores" or "jpeg2000" or "dvvideo",
        "ts" => codec is "h264" or "hevc" or "mpeg2video" or "mpeg1video",
        "webm" => codec is "vp8" or "vp9" or "av1",
        "gif" => codec == "gif",
        "avi" => codec is not ("hevc" or "av1" or "vvc" or "gif"),
        "mkv" => codec != "gif",
        _ => false
    };

    /// <summary>The kind of file that was wanted if it can carry the format, or the usual one for it.</summary>
    public static string BestFor(string codec, string wanted) => Accepts(wanted, codec) ? wanted : Video.Select(v => v.Extension).First(e => Accepts(e, codec));

    /// <summary>Sound that every player expects in each kind of file.</summary>
    public static string SoundFor(string extension, string wanted) => extension switch
    {
        "webm" or "opus" => "libopus",
        "ogg" => "libvorbis",
        "mp3" => "libmp3lame",
        "flac" => "flac",
        "wav" => wanted.StartsWith("pcm_", StringComparison.Ordinal) ? wanted : "pcm_s24le",
        "m4a" => "aac",
        "mp4" => wanted is "aac" or "ac3" or "eac3" or "libmp3lame" or "libopus" or "flac" ? wanted : "aac",
        "mxf" => wanted.StartsWith("pcm_", StringComparison.Ordinal) ? wanted : "pcm_s24le",
        "ts" => wanted is "aac" or "ac3" or "eac3" or "mp2" ? wanted : "aac",
        _ => wanted
    };
}
