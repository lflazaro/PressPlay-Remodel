using PressPlay.Models;

namespace PressPlay.Editing;

/// <summary>Changes the size or the frame rate of a project that already has things in it.</summary>
public static class ProjectFormat
{
    public static void Change(Project project, double fps, int width, int height)
    {
        double time = FrameRates.Exact(fps) / FrameRates.Exact(project.Fps);
        if (Math.Abs(time - 1) > 1e-6)
            Retime(project, time);
        double sx = (double)width / Math.Max(1, project.Width), sy = (double)height / Math.Max(1, project.Height);
        if (width != project.Width || height != project.Height)
            foreach (var item in project.AllItems.OfType<IVisualItem>())
            {
                item.TranslateX *= sx;
                item.TranslateY *= sy;
                Scale(item, nameof(IVisualItem.TranslateX), sx);
                Scale(item, nameof(IVisualItem.TranslateY), sy);
            }
        (project.Fps, project.Width, project.Height) = (fps, width, height);
    }

    private static void Scale(IVisualItem item, string property, double by)
    {
        if (item.Keyframes.TryGetValue(property, out var curve))
            foreach (var key in curve.Keys)
                key.Value *= by;
    }

    private static void Retime(Project project, double time)
    {
        int Map(int frame) => (int)Math.Round(frame * time);
        foreach (var item in project.AllItems)
        {
            // Both ends are converted, not the length, so clips that touched still do.
            int start = Map(item.Position), end = Math.Max(start + 1, Map(item.EndPosition));
            (item.Position, item.Length) = (start, end - start);
            item.Start *= time;
            item.FadeInFrame = Math.Min(item.Length, Map(item.FadeInFrame));
            item.FadeOutFrame = Math.Min(item.Length - item.FadeInFrame, Map(item.FadeOutFrame));
            if (item is IVisualItem visual)
                foreach (var name in visual.Keyframes.Keys.ToList())
                    visual.Keyframes[name] = Retimed(visual.Keyframes[name], time);
            if (item is MediaTrackItem media)
                media.VolumeKeyframes = Retimed(media.VolumeKeyframes, time);
            if (item is TrackItem picture)
                foreach (var mask in picture.Effects.OfType<Effects.IdentityMaskEffect>())
                    mask.Track = mask.Track.Select(s => s with { Frame = Map(s.Frame) }).DistinctBy(s => s.Frame).ToList();
        }
        foreach (var marker in project.Markers)
            marker.Frame = Map(marker.Frame);
        foreach (var segment in project.Rundown)
        {
            if (segment.StartFrame is { } a) segment.StartFrame = Map(a);
            if (segment.EndFrame is { } b) segment.EndFrame = Map(b);
        }
        if (project.MarkIn is { } markIn) project.MarkIn = Map(markIn);
        if (project.MarkOut is { } markOut) project.MarkOut = Map(markOut);
        project.Playhead = Map(project.Playhead);
    }

    private static KeyframeCurve Retimed(KeyframeCurve curve, double time)
    {
        var result = new KeyframeCurve();
        foreach (var key in curve.Keys)
            result.Set((int)Math.Round(key.Frame * time), key.Value).Interpolation = key.Interpolation;
        return result;
    }
}
