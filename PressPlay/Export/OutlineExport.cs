using System.Windows.Media;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Export;

/// <summary>
/// The step outline on paper or in a spreadsheet, laid out as newsrooms do: a band for each block, times that add up
/// and a colour for each kind of row. The script, the graphics and the sources follow on pages of their own.
/// </summary>
public static partial class OutlineExport
{
    // The colours these documents have always had, which everybody at a station knows how to read.
    private const string Band = "#BDD7EE", Heading = "#CCC0DA", BlockBand = "#F8CBAD", Subtotal = "#F4B084", Total = "#C55A11", Ink = "#14161B", Soft = "#6B7280", Lines = "#BFC3CB", Red = "#B3261E";

    /// <summary>A graphic, for whoever puts them on air by hand.</summary>
    internal sealed record GraphicLine(int Start, int End, string Kind, string First, string Second);

    /// <summary>A file with its permission and the moments at which it is seen or heard.</summary>
    internal sealed record SourceLine(ProjectClip Clip, IReadOnlyList<(int Start, int End)> Uses)
    {
        public int Frames => Uses.Sum(u => u.End - u.Start);
    }

    internal static List<GraphicLine> GraphicsOf(Project project)
    {
        var list = new List<GraphicLine>();
        foreach (var item in project.Tracks.Where(t => !t.IsHidden).SelectMany(t => t.Items).OfType<GraphicTrackItem>().Where(i => i.IsEnabled).OrderBy(i => i.Position))
        {
            var texts = (item.Kind == GraphicKind.Design ? item.Words.Split('\n') : new[] { item.Kicker, item.Title, item.Subtitle }).Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
            list.Add(new GraphicLine(item.Position, item.EndPosition, GraphicNames.NameOf(item.Kind), texts.FirstOrDefault() ?? "", string.Join("\n", texts.Skip(1))));
        }
        return list;
    }

    internal static List<SourceLine> SourcesOf(Project project)
    {
        var list = new List<SourceLine>();
        foreach (var clip in project.Clips)
        {
            var uses = new List<(int Start, int End)>();
            // Picture and sound of the same shot are one use.
            foreach (var item in project.AllItems.OfType<MediaTrackItem>().Where(i => i.ClipId == clip.Id && i.IsEnabled).OrderBy(i => i.Position))
                if (uses.Count > 0 && item.Position <= uses[^1].End) uses[^1] = (uses[^1].Start, Math.Max(uses[^1].End, item.EndPosition));
                else uses.Add((item.Position, item.EndPosition));
            list.Add(new SourceLine(clip, uses));
        }
        return list.OrderBy(l => l.Uses.Count == 0).ThenBy(l => l.Uses.Count > 0 ? l.Uses[0].Start : 0).ToList();
    }

    private static string TitleOf(Project project) => project.Story.Slug.Trim() is { Length: > 0 } slug ? slug : project.Name;

    /// <summary>Who, when and for whom: what heads the first page.</summary>
    private static List<(string Name, string Value)> FactsOf(Project project)
    {
        var story = project.Story;
        var facts = new List<(string Name, string Value)>
        {
            ("Programme", story.Programme), ("On air", story.AirDate is { } air ? air.TimeOfDay == TimeSpan.Zero ? air.ToString("D") : air.ToString("f") : ""),
            ("Reporter", story.Reporter), ("Camera", story.Camera), ("Editor", story.Editor)
        };
        facts.RemoveAll(f => f.Value.Trim().Length == 0);
        return facts;
    }

    /// <summary>The columns of the outline.</summary>
    /// <param name="isWhole">Also the empty ones, to be filled in. On paper they would only take room.</param>
    private static List<OutlineField> FieldsOf(Project project, RundownTimes times, bool isWhole)
    {
        var fields = new List<OutlineField> { OutlineField.Number, OutlineField.Kind, OutlineField.Title, OutlineField.Planned };
        if (times.Placed > 0) fields.Add(OutlineField.Actual);
        fields.Add(OutlineField.Start);
        foreach (var field in new[] { OutlineField.Pictures, OutlineField.Graphics, OutlineField.OutWords, OutlineField.Speaker, OutlineField.Notes })
            if (isWhole || field == OutlineField.Notes || times.Lines.Any(l => RundownSheet.TextOf(project, l, field).Trim().Length > 0))
                fields.Add(field);
        fields.Add(OutlineField.Status);
        return fields;
    }

    /// <summary>The rows with a text, and the blocks that hold any of them.</summary>
    private static List<RundownLine> Spoken(RundownTimes times)
    {
        var spoken = new List<RundownLine>();
        RundownLine? block = null;
        foreach (var line in times.Lines)
        {
            if (line.Part.IsBlock)
            {
                block = line;
                continue;
            }
            if (line.Part.Script.Trim().Length == 0)
                continue;
            if (block is not null) spoken.Add(block);
            block = null;
            spoken.Add(line);
        }
        return spoken;
    }

    /// <summary>The time at which it goes on air, if there is one and it is wanted.</summary>
    private static DateTime? ClockOf(Project project, bool withClock) => withClock && project.Story.AirDate is { TimeOfDay.Ticks: > 0 } air ? air : null;

    private static string VerdictOf(RundownTimes times) => times.Excess >= 0.5 ? "over" : times.Excess <= -0.5 ? "under" : "on time";

    /// <summary>The colour that a kind of row has on screen, light enough for black text and for a printer.</summary>
    private static string ToneOf(SegmentKind kind, double share = 0.42) => Mixed(Palette.Of(kind).Color, share);

    private static string? ToneOf(SegmentStatus status) => Palette.Of(status) is { } color ? Mixed(color, 0.42) : null;

    private static string Mixed(Color color, double share)
    {
        byte Mix(byte value) => (byte)Math.Round(255 + (value - 255) * share);
        return $"#{Mix(color.R):X2}{Mix(color.G):X2}{Mix(color.B):X2}";
    }

    private static string StatusOf(RundownSegment part) => part.IsFloated ? "Floated" : part.Status == SegmentStatus.ToDo ? "" : RundownNames.NameOf(part.Status);
}
