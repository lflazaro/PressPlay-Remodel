using PressPlay.Models;

namespace PressPlay.Rendering;

/// <summary>Single pictures of a file, as they are.</summary>
public static class ClipPictures
{
    public static PixelBuffer? Read(string path, MediaInfo info, double seconds, int maxWidth)
    {
        if (info.Width <= 0 || info.Height <= 0)
            return null;
        double scale = Math.Min(1, (double)maxWidth / info.Width);
        int width = Math.Max(2, (int)Math.Round(info.Width * scale / 2) * 2), height = Math.Max(2, (int)Math.Round(info.Height * scale / 2) * 2);
        if (info.IsImage)
        {
            using var original = StillImages.LoadOrPlaceholder(path);
            return FrameConverter.Resize(original, width, height);
        }
        using var reader = new VideoReader(path, info);
        return reader.Read(Math.Clamp(seconds, 0, Math.Max(0, info.Duration))) is { } picture ? FrameConverter.Convert(picture, info, width, height) : null;
    }

    /// <summary>Several pictures of the same file, opened only once. Each one is handed over as soon as it is read.</summary>
    public static IEnumerable<PixelBuffer?> Read(string path, MediaInfo info, IEnumerable<double> times, int maxWidth)
    {
        if (info.IsImage || info.Width <= 0 || info.Height <= 0)
        {
            foreach (double _ in times)
                yield return Read(path, info, 0, maxWidth);
            yield break;
        }
        double scale = Math.Min(1, (double)maxWidth / info.Width);
        int width = Math.Max(2, (int)Math.Round(info.Width * scale / 2) * 2), height = Math.Max(2, (int)Math.Round(info.Height * scale / 2) * 2);
        using var reader = new VideoReader(path, info);
        foreach (double seconds in times)
            yield return reader.Read(Math.Clamp(seconds, 0, Math.Max(0, info.Duration))) is { } picture ? FrameConverter.Convert(picture, info, width, height) : null;
    }
}
