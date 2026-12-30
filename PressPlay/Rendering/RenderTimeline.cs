using PressPlay.Effects;
using PressPlay.Models;

namespace PressPlay.Rendering;

/// <summary>The media behind a clip, as the rendering threads see it.</summary>
public sealed record RenderMedia(string Id, string Path, string? ProxyPath, MediaInfo Info, double AudioDelay, bool IsAvailable)
{
    /// <summary>
    /// Lighter copy if there is one and the caller accepts it. HDR always uses it, because the copy already has
    /// the colours the export will have.
    /// </summary>
    public string PathFor(bool useProxy) => ProxyPath is not null && (useProxy || Info.IsHdr) ? ProxyPath : Path;
}

public sealed record RenderTrack
{
    public required Guid Id { get; init; }
    public required TimelineTrackType Type { get; init; }
    public required TrackRole Role { get; init; }
    public required bool IsVisible { get; init; }
    /// <summary>Takes mute and solo of every track into account.</summary>
    public required bool IsAudible { get; init; }
    public required double Volume { get; init; }

    /// <summary>Sorted by position.</summary>
    public required TrackItemBase[] Items { get; init; }

    /// <summary>Longest item, used to stop searching early.</summary>
    public required int LongestItem { get; init; }

    /// <summary>Enabled items at a frame, in drawing order. A binary search, since it runs for every frame.</summary>
    public void ItemsAt(int frame, List<TrackItemBase> result)
    {
        result.Clear();
        int lo = 0, hi = Items.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Items[mid].Position <= frame) lo = mid + 1;
            else hi = mid;
        }
        for (int i = lo - 1; i >= 0 && Items[i].Position + LongestItem > frame; i--)
            if (Items[i].IsEnabled && Items[i].Contains(frame))
                result.Add(Items[i]);
        result.Reverse();
    }
}

/// <summary>
/// An immutable copy of everything needed to draw and mix the project. The interface builds a new one after
/// each change and hands it over; background threads never touch the live project.
/// </summary>
public sealed record RenderTimeline
{
    private static long _revisions;

    public long Revision { get; } = Interlocked.Increment(ref _revisions);
    public required double Fps { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int Duration { get; init; }

    /// <summary>Top row first, as in the project.</summary>
    public required RenderTrack[] Tracks { get; init; }
    public required IReadOnlyDictionary<string, RenderMedia> Media { get; init; }
    public required BrandKit Brand { get; init; }
    public required CaptionStyle CaptionStyle { get; init; }
    public required AudioMix Mix { get; init; }

    public double SecondsPerFrame => 1 / FrameRates.Exact(Fps);

    public RenderMedia? MediaOf(MediaTrackItem item) => Media.GetValueOrDefault(item.ClipId);

    /// <summary>The same programme without the sound of some tracks.</summary>
    public RenderTimeline WithoutSoundOf(Func<RenderTrack, bool> unwanted) =>
        this with { Tracks = Tracks.Select(t => unwanted(t) ? t with { IsAudible = false } : t).ToArray() };

    /// <param name="forExport">Drops aids that only make sense while editing, such as the chroma key matte.</param>
    public static RenderTimeline From(Project project, bool forExport = false)
    {
        bool anySolo = project.Tracks.Any(t => t.IsSolo && t.Type != TimelineTrackType.Caption);
        var timeline = new RenderTimeline
        {
            Fps = project.Fps,
            Width = project.Width,
            Height = project.Height,
            Duration = project.DurationFrames,
            Tracks = project.Tracks.Select(t => new RenderTrack
            {
                Id = t.Id,
                Type = t.Type,
                Role = t.Role,
                IsVisible = !t.IsHidden,
                IsAudible = !t.IsMuted && (!anySolo || t.IsSolo),
                Volume = t.Volume,
                Items = t.InOrder().Select(i => i.Snapshot()).ToArray(),
                LongestItem = t.Items.Count == 0 ? 0 : t.Items.Max(i => i.Length)
            }).ToArray(),
            Media = project.Clips.ToDictionary(c => c.Id, c => new RenderMedia(c.Id, c.FilePath, c.ProxyPath, c.Info, c.AudioDelay, c.Status is MediaStatus.Ready or MediaStatus.Analysing)),
            Brand = project.Brand.Clone(),
            CaptionStyle = project.CaptionStyle.Clone(),
            Mix = project.Mix.Clone()
        };
        if (forExport)
            foreach (var key in timeline.Tracks.SelectMany(t => t.Items).OfType<TrackItem>().SelectMany(i => i.Effects).OfType<ChromaKeyEffect>())
                key.ShowMatte = false;
        return timeline;
    }
}
