namespace PressPlay.Models;

/// <summary>One row of the outline with its times worked out. For a block they are those of all it holds.</summary>
/// <param name="Number">Its place among the parts; blocks have a count of their own.</param>
/// <param name="Start">Second of the piece at which it begins.</param>
/// <param name="Airs">The same, but counting also what the presenter reads before the piece: what the clock on the wall says.</param>
/// <param name="Seconds">How long it lasts if it is on the timeline; how long it should last if it isn't yet.</param>
/// <param name="IsCounted">False for what the presenter reads, which isn't part of the piece, and for what won't be broadcast.</param>
public sealed record RundownLine(RundownSegment Part, int Number, double Start, double Airs, double Seconds, double Planned, double Placed, bool IsCounted)
{
    /// <summary>On the timeline it lasts clearly more than planned.</summary>
    public bool IsLong => Placed > 0 && Planned > 0 && Placed > Planned * 1.15 + 1;
}

/// <summary>The times of a whole outline.</summary>
/// <param name="Planned">Sum of what each part should last.</param>
/// <param name="Expected">Where the piece is heading: what is on the timeline plus what is missing.</param>
/// <param name="Placed">Sum of the parts that are on the timeline.</param>
public sealed record RundownTimes(IReadOnlyList<RundownLine> Lines, double Planned, double Expected, double Placed, double Target)
{
    public static bool IsCounted(RundownSegment part) => part.Kind is not (SegmentKind.Intro or SegmentKind.Block) && !part.IsFloated;

    /// <summary>Seconds over what was agreed; negative if there is room left. 0 without an agreement.</summary>
    public double Excess => Target > 0 ? Expected - Target : 0;

    /// <summary>Nobody minds a second and a half, or three per cent of a long piece.</summary>
    private double Tolerance => Math.Max(1.5, Target * 0.03);

    public bool IsOver => Excess > Tolerance;
    public bool IsUnder => Excess < -Tolerance;

    public static RundownTimes Of(Project project)
    {
        double pace = project.Story.WordsPerMinute, at = 0, airs = 0, planned = 0, placed = 0;
        int number = 0, blocks = 0, open = -1;
        var lines = new List<RundownLine>(project.Rundown.Count);

        void CloseBlock()
        {
            if (open < 0)
                return;
            var held = lines.Skip(open + 1).Where(l => l.IsCounted).ToList();
            lines[open] = lines[open] with { Seconds = held.Sum(l => l.Seconds), Planned = held.Sum(l => l.Planned), Placed = held.Sum(l => l.Placed) };
        }

        foreach (var part in project.Rundown)
        {
            if (part.IsBlock)
            {
                CloseBlock();
                open = lines.Count;
                lines.Add(new RundownLine(part, ++blocks, at, airs, 0, 0, 0, false));
                continue;
            }
            bool isCounted = IsCounted(part);
            double wanted = part.EstimatedSeconds(pace), real = FrameRates.ToSeconds(part.PlacedLength, project.Fps), seconds = part.IsPlaced ? real : wanted;
            lines.Add(new RundownLine(part, ++number, at, airs, seconds, wanted, real, isCounted));
            if (!part.IsFloated)
                airs += seconds;
            if (!isCounted)
                continue;
            at += seconds;
            planned += wanted;
            placed += real;
        }
        CloseBlock();
        return new RundownTimes(lines, planned, at, placed, project.Story.TargetSeconds);
    }
}
