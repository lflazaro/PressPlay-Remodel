using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SharpVectors.Converters;
using SharpVectors.Renderers.Wpf;

namespace PressPlay.Rendering;

/// <summary>Drawings and logos in SVG, turned into pixels: enough of them for any frame.</summary>
internal static class VectorImages
{
    private const double LongSide = 2400;

    public static bool IsVector(string path) => Path.GetExtension(path).ToLowerInvariant() is ".svg" or ".svgz";

    /// <summary>Size of the picture that <see cref="Load"/> makes.</summary>
    public static (int Width, int Height) SizeOf(string path) => OnOwnThread(() => SizeOf(Read(path)));

    public static PixelBuffer Load(string path) => OnOwnThread(() =>
    {
        var drawing = Read(path);
        var (width, height) = SizeOf(drawing);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(width / drawing.Bounds.Width, height / drawing.Bounds.Height));
            context.PushTransform(new TranslateTransform(-drawing.Bounds.X, -drawing.Bounds.Y));
            context.DrawDrawing(drawing);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var buffer = PixelBuffer.Rent(width, height);
        bitmap.CopyPixels(Int32Rect.Empty, buffer.Pointer, (int)buffer.ByteCount, buffer.Stride);
        buffer.IsOpaque = false;
        return buffer;
    });

    private static DrawingGroup Read(string path)
    {
        using var reader = new FileSvgReader(new WpfDrawingSettings { IncludeRuntime = false, TextAsGeometry = true });
        var drawing = reader.Read(path);
        return drawing is { Bounds: { IsEmpty: false, Width: > 0, Height: > 0 } } ? drawing : throw new NotSupportedException("There is nothing drawn in it.");
    }

    private static (int Width, int Height) SizeOf(DrawingGroup drawing)
    {
        double scale = LongSide / Math.Max(drawing.Bounds.Width, drawing.Bounds.Height);
        return (Math.Max(1, (int)Math.Round(drawing.Bounds.Width * scale)), Math.Max(1, (int)Math.Round(drawing.Bounds.Height * scale)));
    }

    /// <summary>WPF leaves things behind in every thread that draws with it, so it gets one that ends.</summary>
    private static T OnOwnThread<T>(Func<T> make)
    {
        T? result = default;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = make();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true, Name = "SVG" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        // Broken drawings fail in many different ways; for the rest of the program all of them are the same.
        return error is null ? result! : throw new NotSupportedException($"The drawing can't be read: {error.Message}", error);
    }
}
