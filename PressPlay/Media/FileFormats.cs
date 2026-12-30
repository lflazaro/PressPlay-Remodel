using System.IO;

namespace PressPlay.Media;

/// <summary>Files the media bin accepts: phones, cameras, agencies and messaging apps.</summary>
public static class FileFormats
{
    public static readonly string[] Video =
    {
        ".mp4", ".mov", ".m4v", ".mkv", ".webm", ".avi", ".mxf", ".mts", ".m2ts", ".ts", ".mpg", ".mpeg", ".vob",
        ".wmv", ".flv", ".3gp", ".3g2", ".ogv", ".dv", ".gif"
    };

    public static readonly string[] Audio =
    {
        ".wav", ".mp3", ".m4a", ".aac", ".flac", ".ogg", ".oga", ".opus", ".wma", ".aif", ".aiff", ".ac3", ".amr", ".caf"
    };

    public static readonly string[] Image = { ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".heif", ".avif", ".svg", ".svgz" };

    public static bool IsVideo(string path) => Has(Video, path);
    public static bool IsAudio(string path) => Has(Audio, path);
    public static bool IsImage(string path) => Has(Image, path);
    public static bool IsMedia(string path) => IsVideo(path) || IsAudio(path) || IsImage(path);

    public static string DialogFilter
    {
        get
        {
            static string Pattern(IEnumerable<string> list) => string.Join(";", list.Select(e => "*" + e));
            return $"All media|{Pattern(Video.Concat(Audio).Concat(Image))}|Video|{Pattern(Video)}|Audio|{Pattern(Audio)}|Images|{Pattern(Image)}|All files|*.*";
        }
    }

    private static bool Has(string[] list, string path) => list.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
}
