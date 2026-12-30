using System.IO;

namespace PressPlay.Models;

/// <summary>
/// What the timeline already says about a row of the outline: which clips are seen, which graphics it carries, who
/// speaks and how it ends. It fills in the cells that nobody has written.
/// </summary>
public static class RundownFacts
{
    /// <summary>Who speaks.</summary>
    public static string SpeakerOf(Project project, RundownSegment part)
    {
        if (part.Speaker.Trim() is { Length: > 0 } own)
            return own;
        if (part.Kind is not (SegmentKind.Soundbite or SegmentKind.StandUp))
            return "";
        return ItemsOf(project, part).OfType<MediaTrackItem>().Select(i => project.ClipOf(i)?.Speaker.Trim() ?? "").FirstOrDefault(n => n.Length > 0) ?? "";
    }

    /// <summary>What is seen.</summary>
    public static string PicturesOf(Project project, RundownSegment part)
    {
        if (part.Pictures.Trim() is { Length: > 0 } own)
            return own;
        var names = ItemsOf(project, part, t => t.Role == TrackRole.Picture).OfType<TrackItem>().Select(i => Path.GetFileNameWithoutExtension(project.ClipOf(i)?.DisplayName ?? "")).Where(n => n.Length > 0).Distinct().ToList();
        return names.Count <= 3 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(2))} and {names.Count - 2} more";
    }

    /// <summary>What is written on the picture.</summary>
    public static string GraphicsOf(Project project, RundownSegment part)
    {
        if (part.Graphics.Trim() is { Length: > 0 } own)
            return own;
        return string.Join(", ", ItemsOf(project, part).OfType<GraphicTrackItem>().Where(g => g.Kind != GraphicKind.Logo).Select(NameOf).Distinct());
    }

    private static string NameOf(GraphicTrackItem graphic)
    {
        var words = graphic.Kind == GraphicKind.Design ? graphic.Words : graphic.Title.Trim().Length > 0 ? graphic.Title : graphic.Kicker;
        return words.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? GraphicNames.NameOf(graphic.Kind);
    }

    /// <summary>The last words that are heard.</summary>
    public static string OutWordsOf(RundownSegment part, int count = 4)
    {
        if (part.OutWords.Trim() is { Length: > 0 } own)
            return own;
        var words = part.Script.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? "" : (words.Length > count ? "…" : "") + string.Join(' ', words.TakeLast(count));
    }

    /// <summary>What is on the timeline in the stretch of a part, in order. Something that only peeks in doesn't count.</summary>
    private static IEnumerable<TrackItemBase> ItemsOf(Project project, RundownSegment part, Func<Track, bool>? where = null)
    {
        if (!part.IsPlaced)
            return Array.Empty<TrackItemBase>();
        int from = part.StartFrame!.Value, to = part.EndFrame!.Value, least = Math.Max(1, (int)(project.Fps * 0.3));
        return project.Tracks.Where(t => where?.Invoke(t) ?? true).SelectMany(t => t.Items)
            .Where(i => i.IsEnabled && Math.Min(i.EndPosition, to) - Math.Max(i.Position, from) >= Math.Min(least, i.Length)).OrderBy(i => i.Position);
    }
}
