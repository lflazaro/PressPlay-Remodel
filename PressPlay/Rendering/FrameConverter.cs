using OpenCvSharp;
using PressPlay.Models;

namespace PressPlay.Rendering;

/// <summary>Turns a decoded picture into what the compositor draws: upright, right shape, right colours, no bigger than needed.</summary>
internal static class FrameConverter
{
    public static PixelBuffer Convert(Mat decoded, MediaInfo info, int width, int height)
    {
        bool sideways = info.Rotation is 90 or 270;
        var size = sideways ? new Size(height, width) : new Size(width, height);
        Mat source = decoded;
        Mat? field = null, scaled = null, turned = null;
        try
        {
            if (info.IsInterlaced && decoded.Rows >= 480)
            {
                // Keep one field: moving edges lose the comb, and the scaler below fills in the lines.
                int first = info.FieldOrder is "bb" or "bt" ? 1 : 0;
                field = Mat.FromPixelData(decoded.Rows / 2, decoded.Cols, decoded.Type(), decoded.Data + (nint)(first * decoded.Step()), decoded.Step() * 2);
                source = field;
            }

            if (source.Size() != size)
            {
                scaled = new Mat();
                bool shrinks = size.Width * 1.5 <= source.Cols;
                Cv2.Resize(source, scaled, size, 0, 0, shrinks ? InterpolationFlags.Area : size.Width > source.Cols ? InterpolationFlags.Cubic : InterpolationFlags.Linear);
                source = scaled;
            }

            if (info.Rotation != 0)
            {
                turned = new Mat();
                Cv2.Rotate(source, turned, info.Rotation switch
                {
                    90 => RotateFlags.Rotate90Clockwise,
                    180 => RotateFlags.Rotate180,
                    _ => RotateFlags.Rotate90Counterclockwise
                });
                source = turned;
            }

            var buffer = PixelBuffer.Rent(width, height);
            using (var target = buffer.AsMat())
                Cv2.CvtColor(source, target, source.Channels() switch
                {
                    1 => ColorConversionCodes.GRAY2BGRA,
                    4 => ColorConversionCodes.BGRA2RGBA, // never happens with the FFmpeg backend
                    _ => ColorConversionCodes.BGR2BGRA
                });
            buffer.IsOpaque = true;
            PixelOps.ApplyMatrix(buffer, ColorMatrix.DecoderCorrection(info));
            return buffer;
        }
        finally
        {
            field?.Dispose();
            scaled?.Dispose();
            turned?.Dispose();
        }
    }

    public static PixelBuffer Resize(PixelBuffer source, int width, int height)
    {
        var result = PixelBuffer.Rent(width, height);
        using var from = source.AsMat();
        using var to = result.AsMat();
        Cv2.Resize(from, to, new Size(width, height), 0, 0,
            width * 1.5 <= source.Width ? InterpolationFlags.Area : width > source.Width ? InterpolationFlags.Cubic : InterpolationFlags.Linear);
        result.IsOpaque = source.IsOpaque;
        return result;
    }
}
