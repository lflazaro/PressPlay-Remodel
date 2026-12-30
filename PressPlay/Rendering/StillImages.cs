using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PressPlay.Common;
using SkiaSharp;

namespace PressPlay.Rendering;

/// <summary>Decodes photographs, screenshots and logos.</summary>
public static class StillImages
{
    /// <summary>Larger originals are reduced while decoding. Leaves room to zoom into a photo in 4K projects.</summary>
    private const int MaxSide = 6000;

    public static PixelBuffer Load(string path)
    {
        return VectorImages.IsVector(path) ? VectorImages.Load(path) : LoadWithSkia(path) ?? LoadWithWindows(path);
    }

    private static PixelBuffer? LoadWithSkia(string path)
    {
        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
            return null;

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        using var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            return null;

        var origin = codec.EncodedOrigin;
        bool sideways = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int width = sideways ? info.Height : info.Width, height = sideways ? info.Width : info.Height;
        double scale = Math.Min(1, (double)MaxSide / Math.Max(width, height));

        var buffer = PixelBuffer.Rent(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)));
        buffer.Clear();
        using (var surface = SKSurface.Create(new SKImageInfo(buffer.Width, buffer.Height, SKColorType.Bgra8888, SKAlphaType.Premul), buffer.Pointer, buffer.Stride))
        using (var image = SKImage.FromBitmap(bitmap))
        {
            var canvas = surface.Canvas;
            canvas.Scale((float)buffer.Width / width, (float)buffer.Height / height);
            canvas.Concat(OrientationMatrix(origin, info.Width, info.Height));
            canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, scale < 0.7 ? SKMipmapMode.Linear : SKMipmapMode.None));
        }
        buffer.IsOpaque = codec.Info.AlphaType == SKAlphaType.Opaque;
        return buffer;
    }

    private static SKMatrix OrientationMatrix(SKEncodedOrigin origin, int w, int h) => origin switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
        _ => SKMatrix.Identity
    };

    /// <summary>TIFF, and HEIC when Windows has the extension.</summary>
    private static PixelBuffer LoadWithWindows(string path)
    {
        using var stream = File.OpenRead(path);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource source = frame;
        double scale = Math.Min(1, (double)MaxSide / Math.Max(frame.PixelWidth, frame.PixelHeight));
        if (scale < 1)
            source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        source = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);

        var buffer = PixelBuffer.Rent(source.PixelWidth, source.PixelHeight);
        source.CopyPixels(System.Windows.Int32Rect.Empty, buffer.Pointer, (int)buffer.ByteCount, buffer.Stride);
        buffer.IsOpaque = false;
        return buffer;
    }

    /// <summary>Decoded picture, or a grey card if the file is damaged.</summary>
    public static PixelBuffer LoadOrPlaceholder(string path)
    {
        try
        {
            return Load(path);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            Log.Warn($"Image {Path.GetFileName(path)}: {ex.Message}");
            var card = PixelBuffer.Rent(64, 36);
            card.Clear(255);
            return card;
        }
    }
}
