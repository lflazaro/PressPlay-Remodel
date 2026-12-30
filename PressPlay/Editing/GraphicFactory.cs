using PressPlay.Common;
using PressPlay.Models;

namespace PressPlay.Editing;

/// <summary>New graphics with sensible text and length.</summary>
public static class GraphicFactory
{
    /// <summary>A graphic of a kind, with the data of a file if there is one.</summary>
    public static GraphicTrackItem Create(GraphicKind kind, Project project, AppSettings settings, ProjectClip? clip = null)
    {
        var (title, subtitle, kicker) = kind switch
        {
            GraphicKind.LowerThird => clip is { Speaker.Length: > 0 } ? (clip.Speaker, clip.SpeakerRole, "") : ("Name Surname", "Role or organisation", ""),
            GraphicKind.Location => (clip is { Location.Length: > 0 } ? clip.Location : "Place", clip?.Info.CreationTimeUtc is { } when ? when.ToLocalTime().ToString("d MMMM yyyy") : "Today", ""),
            GraphicKind.Headline => (project.Story.Headline.Length > 0 ? project.Story.Headline : "The headline goes here", "", ""),
            GraphicKind.Ticker => ("First news item\nSecond news item\nThird news item", "", "News"),
            GraphicKind.Quote => ("The words that matter, exactly as they were said", "Role", clip is { Speaker.Length: > 0 } ? clip.Speaker : "Name Surname"),
            GraphicKind.KeyFigure => ("42 %", "what the figure means", ""),
            GraphicKind.BulletList => ("First point\nSecond point\nThird point", "", "What we know"),
            GraphicKind.SourceCredit => (clip is null ? "Source" : CreditOf(clip) is { Length: > 0 } credit ? credit : "Source", "", ""),
            GraphicKind.Tag => ("LIVE", "", ""),
            GraphicKind.Title => (project.Story.Slug.Length > 0 ? project.Story.Slug : "Title", "Subtitle", ""),
            GraphicKind.Credits => (Credits(project), "", ""),
            _ => ("", "", "")
        };
        double seconds = kind switch
        {
            GraphicKind.Ticker => Math.Max(15, project.DurationSeconds),
            GraphicKind.Logo => Math.Max(5, project.DurationSeconds),
            GraphicKind.BulletList or GraphicKind.Credits => settings.GraphicSeconds + 3,
            GraphicKind.Quote => settings.GraphicSeconds + 2,
            _ => settings.GraphicSeconds
        };
        return new GraphicTrackItem
        {
            Kind = kind, Title = title, Subtitle = subtitle, Kicker = kicker, Style = project.Brand.Style,
            Length = Math.Max(1, FrameRates.ToFrames(seconds, project.Fps))
        };
    }

    public static string CreditOf(ProjectClip clip) => clip.CreditText.Trim();

    private static string Credits(Project project)
    {
        var s = project.Story;
        var lines = new[] { ("Report", s.Reporter), ("Camera", s.Camera), ("Editing", s.Editor) }.Where(l => l.Item2.Length > 0).Select(l => $"{l.Item1}: {l.Item2}").ToList();
        return lines.Count > 0 ? string.Join("\n", lines) : "Report: Name\nCamera: Name\nEditing: Name";
    }
}

/// <summary>Graphics that write themselves from what is known about the files.</summary>
public static class AutoGraphics
{
    /// <summary>
    /// Shots whose file asks for a credit and don't have it on screen, one per stretch: several shots in a row
    /// from the same source share it.
    /// </summary>
    public static List<(int From, int To, string Credit)> MissingCredits(Project project)
    {
        var wanted = new List<(int From, int To, string Credit)>();
        foreach (var track in project.Tracks.Where(t => t is { IsVideo: true, IsHidden: false }))
            foreach (var item in track.InOrder().OfType<TrackItem>().Where(i => i is { IsEnabled: true, Opacity: > 0 }))
            {
                if (project.ClipOf(item) is not { } clip || GraphicFactory.CreditOf(clip) is not { Length: > 0 } credit)
                    continue;
                if (wanted.Count > 0 && wanted[^1].Credit == credit && item.Position <= wanted[^1].To + 2)
                    wanted[^1] = (wanted[^1].From, Math.Max(wanted[^1].To, item.EndPosition), credit);
                else
                    wanted.Add((item.Position, item.EndPosition, credit));
            }
        var graphics = project.Tracks.Where(t => t is { IsVideo: true, IsHidden: false }).SelectMany(t => t.Items).OfType<GraphicTrackItem>().Where(g => g.IsEnabled).ToList();
        return wanted.Where(w => !graphics.Any(g => g.Overlaps(w.From, w.To) && g.Words.Contains(w.Credit, StringComparison.CurrentCultureIgnoreCase))).ToList();
    }

    public static int AddCredits(TimelineEditor editor, AppSettings settings)
    {
        var missing = MissingCredits(editor.Project);
        foreach (var (from, to, credit) in missing)
        {
            var graphic = GraphicFactory.Create(GraphicKind.SourceCredit, editor.Project, settings);
            (graphic.Title, graphic.Length) = (credit, to - from);
            editor.Overwrite(editor.FreeTrack(TimelineTrackType.Video, TrackRole.Graphics, from, to), from, graphic);
        }
        return missing.Count;
    }

    /// <summary>First time each speaker who has a name appears without a graphic saying who it is.</summary>
    public static List<(int Frame, ProjectClip Clip)> MissingNames(Project project)
    {
        var graphics = project.Tracks.Where(t => t.IsVideo).SelectMany(t => t.Items).OfType<GraphicTrackItem>().ToList();
        var seen = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var result = new List<(int, ProjectClip)>();
        foreach (var item in project.Tracks.Where(t => t is { IsVideo: true, IsHidden: false }).SelectMany(t => t.Items).OfType<TrackItem>().Where(i => i.IsEnabled).OrderBy(i => i.Position))
            if (project.ClipOf(item) is { Speaker.Length: > 0 } clip && seen.Add(clip.Speaker.Trim()) && !graphics.Any(g => g.Words.Contains(clip.Speaker.Trim(), StringComparison.CurrentCultureIgnoreCase)))
                result.Add((item.Position, clip));
        return result;
    }
}
