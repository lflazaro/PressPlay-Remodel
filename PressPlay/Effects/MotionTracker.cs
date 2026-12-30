using OpenCvSharp;
using OpenCvSharp.Tracking;
using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Effects;

/// <summary>What the tracker managed to follow.</summary>
/// <param name="First">First source frame followed.</param>
/// <param name="Last">Last source frame followed.</param>
public sealed record MotionTrack(List<MaskSample> Samples, int First, int Last);

/// <summary>Follows whatever is inside a region through a shot, so that the mask over a face moves with it.</summary>
public static class MotionTracker
{
    /// <summary>Tracking works on a smaller picture: detail helps little and costs a lot.</summary>
    private const int WorkingWidth = 640;
    private const int BlockSeconds = 2;

    /// <summary>
    /// Follows the region from <paramref name="start"/> towards both ends, or only one if they coincide. It stops
    /// where the shot changes or the subject is lost. Frames count project frames of the source.
    /// </summary>
    public static Task<MotionTrack> FollowAsync(string path, MediaInfo info, MaskSample region, int from, int start, int to, double fps, IProgress<double>? progress, CancellationToken cancel) => Task.Run(() =>
    {
        from = Math.Min(from, start);
        to = Math.Max(to, start);
        int total = Math.Max(1, to - from), done = 0;
        void Step(int frames) => progress?.Report(Math.Min(1, Interlocked.Add(ref done, frames) / (double)total));
        List<MaskSample> Towards(int end)
        {
            using var reader = new VideoReader(path, info);
            return Follow(reader, info, region, start, end, fps, Step, cancel);
        }

        // Neither way needs to know about the other.
        var ahead = to > start ? Task.Run(() => Towards(to), cancel) : Task.FromResult(new List<MaskSample>());
        List<MaskSample> backward;
        try
        {
            backward = from < start ? Towards(from) : new List<MaskSample>();
        }
        catch
        {
            ahead.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            throw;
        }
        var forward = ahead.GetAwaiter().GetResult();
        progress?.Report(1);

        backward.Reverse();
        var all = backward;
        all.Add(region with { Frame = start });
        all.AddRange(forward);
        return new MotionTrack(Smooth(all), all[0].Frame, all[^1].Frame);
    }, cancel);

    private static List<MaskSample> Follow(VideoReader reader, MediaInfo info, MaskSample region, int start, int end, double fps, Action<int> step, CancellationToken cancel)
    {
        var samples = new List<MaskSample>();
        int direction = Math.Sign(end - start);
        if (direction == 0)
            return samples;

        double scale = Math.Min(1, (double)WorkingWidth / Math.Max(info.Width, info.Height));
        int width = Math.Max(16, (int)Math.Round(info.Width * scale / 2) * 2), height = Math.Max(16, (int)Math.Round(info.Height * scale / 2) * 2);
        // At 50 or 60 pictures per second one of every two is enough; the mask glides between them.
        int stride = fps > 40 ? 2 : 1, block = Math.Max(1, (int)(BlockSeconds * fps) / stride);

        using var tracker = TrackerCSRT.Create();
        var box = new Rect((int)Math.Round((region.X - region.Width / 2) * width), (int)Math.Round((region.Y - region.Height / 2) * height), Math.Max(8, (int)Math.Round(region.Width * width)), Math.Max(8, (int)Math.Round(region.Height * height)));
        box &= new Rect(0, 0, width, height);
        if (box.Width < 8 || box.Height < 8)
            return samples;
        // The region a person draws and the one the tracker keeps may differ a little in shape.
        double wide = region.Width * width / box.Width, high = region.Height * height / box.Height;

        using (var first = Picture(reader, info, start, fps, width, height))
        {
            if (first is null)
                return samples;
            tracker.Init(first, box);
            using var previous = new Mat();
            Shrink(first, previous);

            for (int at = start + direction * stride; direction > 0 ? at <= end : at >= end; at += direction * stride * block)
            {
                // Going back, each block is still read forwards: jumping for every picture would take forever.
                var frames = Enumerable.Range(0, block).Select(i => at + direction * stride * i).Where(f => direction > 0 ? f <= end : f >= end).ToList();
                var pictures = new Dictionary<int, Mat>();
                try
                {
                    foreach (int frame in frames.Order())
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (Picture(reader, info, frame, fps, width, height) is { } picture)
                            pictures[frame] = picture;
                    }
                    foreach (int frame in frames)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (!pictures.TryGetValue(frame, out var picture) || IsCut(previous, picture) || !tracker.Update(picture, ref box))
                            return samples;
                        // Out of the picture: there is nothing left to follow or to hide.
                        if ((box & new Rect(0, 0, width, height)) is not { Width: > 3, Height: > 3 })
                            return samples;
                        samples.Add(new MaskSample(frame, (box.X + box.Width / 2.0) / width, (box.Y + box.Height / 2.0) / height, box.Width * wide / width, box.Height * high / height));
                        step(stride);
                    }
                }
                finally
                {
                    foreach (var picture in pictures.Values)
                        picture.Dispose();
                }
            }
        }
        return samples;
    }

    private static Mat? Picture(VideoReader reader, MediaInfo info, int frame, double fps, int width, int height)
    {
        if (reader.Read(FrameRates.ToSeconds(frame, fps)) is not { } decoded)
            return null;
        using var small = FrameConverter.Convert(decoded, info, width, height);
        using var view = small.AsMat();
        var picture = new Mat();
        Cv2.CvtColor(view, picture, ColorConversionCodes.BGRA2BGR);
        return picture;
    }

    private static void Shrink(Mat picture, Mat into)
    {
        using var small = new Mat();
        Cv2.Resize(picture, small, new Size(32, 18), 0, 0, InterpolationFlags.Area);
        Cv2.CvtColor(small, into, ColorConversionCodes.BGR2GRAY);
    }

    /// <summary>True if the shot has changed. Remembers the new picture.</summary>
    private static bool IsCut(Mat previous, Mat picture)
    {
        using var now = new Mat();
        Shrink(picture, now);
        using var difference = new Mat();
        Cv2.Absdiff(previous, now, difference);
        now.CopyTo(previous);
        return Cv2.Mean(difference).Val0 > 34;
    }

    /// <summary>Takes out the trembling of the tracker, more of the size than of the position.</summary>
    internal static List<MaskSample> Smooth(List<MaskSample> samples)
    {
        MaskSample At(int i) => samples[Math.Clamp(i, 0, samples.Count - 1)];
        double Average(int at, int reach, Func<MaskSample, double> value)
        {
            double sum = 0, weights = 0;
            for (int i = -reach; i <= reach; i++)
            {
                double weight = reach + 1 - Math.Abs(i);
                sum += value(At(at + i)) * weight;
                weights += weight;
            }
            return sum / weights;
        }
        return samples.Select((s, i) => new MaskSample(s.Frame, Average(i, 1, p => p.X), Average(i, 1, p => p.Y), Average(i, 6, p => p.Width), Average(i, 6, p => p.Height))).ToList();
    }
}
