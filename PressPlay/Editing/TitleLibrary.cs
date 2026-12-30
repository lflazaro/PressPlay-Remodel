using System.IO;
using System.Text.Json;
using PressPlay.Common;
using PressPlay.Models;
using PressPlay.Rendering;
using PressPlay.Serialization;
using SkiaSharp;

namespace PressPlay.Editing;

/// <summary>Designs kept to use them again in other stories, one file each.</summary>
public static class TitleLibrary
{
    public const string Extension = ".pptitle";

    public static event Action? Changed;

    public static List<TitleTemplate> Load()
    {
        var list = new List<TitleTemplate>();
        foreach (var file in new DirectoryInfo(AppPaths.Titles).EnumerateFiles("*" + Extension).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            try
            {
                list.Add(new TitleTemplate(Path.GetFileNameWithoutExtension(file.Name), Read(file.FullName)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                Log.Warn($"Design {file.Name}", ex);
            }
        return list;
    }

    private static string FileOf(string name) => Path.Combine(AppPaths.Titles, name + Extension);

    public static bool Has(string name) => File.Exists(FileOf(name));

    public static void Save(string name, TitleDesign design)
    {
        Write(FileOf(name), design);
        Changed?.Invoke();
    }

    public static void Delete(string name)
    {
        File.Delete(FileOf(name));
        Changed?.Invoke();
    }

    public static void Write(string file, TitleDesign design) => ProjectSerializer.WriteAtomically(file, System.Text.Encoding.UTF8.GetBytes(design.ToJson()));

    /// <summary>A design of this version or a title of the previous one.</summary>
    public static TitleDesign Read(string file)
    {
        var text = File.ReadAllText(file);
        return text.Contains("PressPlayTitler.", StringComparison.Ordinal) ? LegacyTitle.Parse(text) : TitleDesign.Parse(text);
    }

    /// <summary>The design on its own over nothing, for whoever needs it outside.</summary>
    public static PixelBuffer Draw(TitleDesign design, FrameSource images, int width, int height)
    {
        var picture = PixelBuffer.Rent(width, height);
        picture.Clear();
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), picture.Pointer, picture.Stride);
        float scale = (float)Math.Min(width / design.Width, height / design.Height);
        surface.Canvas.Translate((float)(width - design.Width * scale) / 2, (float)(height - design.Height * scale) / 2);
        surface.Canvas.Scale(scale);
        foreach (var layer in design.Layers)
            TitlePainter.Draw(surface.Canvas, layer, images, scale);
        return picture;
    }
}
