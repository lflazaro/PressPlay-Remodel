using PressPlay.Models;

namespace PressPlay.Editing;

/// <summary>What can be done with the rows of the step outline. A block travels with all that it holds.</summary>
public sealed class OutlineEditor(Project project)
{
    private IList<RundownSegment> Rows => project.Rundown;

    /// <summary>The rows under the heading of a block.</summary>
    public IReadOnlyList<RundownSegment> HeldBy(RundownSegment block) => !block.IsBlock ? Array.Empty<RundownSegment>() : Rows.SkipWhile(r => r != block).Skip(1).TakeWhile(r => !r.IsBlock).ToList();

    /// <summary>In the order of the outline, with what the chosen blocks hold.</summary>
    public IReadOnlyList<RundownSegment> Whole(IEnumerable<RundownSegment> rows)
    {
        var wanted = rows.ToHashSet();
        foreach (var block in wanted.Where(r => r.IsBlock).ToList())
            wanted.UnionWith(HeldBy(block));
        return Rows.Where(wanted.Contains).ToList();
    }

    /// <summary>Adds rows after another one, or at the end.</summary>
    public void Insert(IEnumerable<RundownSegment> rows, RundownSegment? after, bool before = false)
    {
        int at = after is null ? Rows.Count : Rows.IndexOf(after) is >= 0 and var i ? before ? i : i + 1 : Rows.Count;
        foreach (var row in rows)
            Rows.Insert(at++, row);
    }

    public RundownSegment Add(SegmentKind kind, RundownSegment? after, bool before = false)
    {
        var row = new RundownSegment { Kind = kind };
        Insert(new[] { row }, after, before);
        return row;
    }

    /// <summary>What usually comes after a row: voice and soundbites take turns, and so do the studio and its tapes.</summary>
    public SegmentKind KindAfter(RundownSegment? row) => row?.Kind switch
    {
        SegmentKind.VoiceOver or SegmentKind.StandUp => SegmentKind.Soundbite,
        SegmentKind.Studio => SegmentKind.Tape,
        SegmentKind.Tape or SegmentKind.Live => SegmentKind.Studio,
        SegmentKind.Block when Rows.Any(r => r.Kind == SegmentKind.Studio) => SegmentKind.Studio,
        _ => SegmentKind.VoiceOver
    };

    /// <summary>Copies rows after the last of them.</summary>
    public IReadOnlyList<RundownSegment> Duplicate(IEnumerable<RundownSegment> rows)
    {
        var chosen = Whole(rows);
        var copies = chosen.Select(r => r.Copy()).ToList();
        if (copies.Count > 0) Insert(copies, chosen[^1]);
        return copies;
    }

    public void Remove(IEnumerable<RundownSegment> rows)
    {
        foreach (var row in rows.ToList())
            Rows.Remove(row);
    }

    /// <summary>Where a group can be put down: a block only fits between two others.</summary>
    /// <param name="at">Row before which it would go, counted before anything moves.</param>
    public int Fit(IReadOnlyList<RundownSegment> rows, int at)
    {
        at = Math.Clamp(at, 0, Rows.Count);
        if (!rows.Any(r => r.IsBlock))
            return at;
        var edges = Enumerable.Range(0, Rows.Count).Where(i => Rows[i].IsBlock).Append(Rows.Count);
        if (!Rows.Take(1).Any(r => r.IsBlock)) edges = edges.Prepend(0);
        return edges.MinBy(e => Math.Abs(e - at));
    }

    /// <summary>Takes rows somewhere else, all together. False if they were already there.</summary>
    public bool Move(IEnumerable<RundownSegment> rows, int at)
    {
        var moving = Whole(rows);
        at = Fit(moving, at);
        var set = moving.ToHashSet();
        var next = Rows.Skip(at).FirstOrDefault(r => !set.Contains(r));
        var order = Rows.Where(r => !set.Contains(r)).ToList();
        order.InsertRange(next is null ? order.Count : order.IndexOf(next), moving);
        if (order.SequenceEqual(Rows))
            return false;
        for (int i = 0; i < order.Count; i++)
            if (Rows[i] != order[i])
                project.Rundown.Move(Rows.IndexOf(order[i]), i);
        return true;
    }

    /// <summary>One place up or down; a block goes past the whole of its neighbour.</summary>
    public bool Nudge(IEnumerable<RundownSegment> rows, bool down)
    {
        var moving = Whole(rows);
        if (moving.Count == 0)
            return false;
        int first = Rows.IndexOf(moving[0]), last = Rows.IndexOf(moving[^1]);
        if (!moving.Any(r => r.IsBlock))
            return down ? last + 1 < Rows.Count && Move(moving, last + 2) : first > 0 && Move(moving, first - 1);
        if (down)
        {
            if (last + 1 >= Rows.Count)
                return false;
            int after = last + 2;
            while (after < Rows.Count && !Rows[after].IsBlock) after++;
            return Move(moving, after);
        }
        int before = first - 1;
        while (before > 0 && !Rows[before].IsBlock) before--;
        return before >= 0 && Move(moving, before);
    }

    // ── The timeline ────────────────────────────────────────────────────────

    /// <summary>The row covers a stretch of the timeline.</summary>
    public static void Place(RundownSegment row, int from, int to)
    {
        (row.StartFrame, row.EndFrame) = (from, to);
        if (row.Status == SegmentStatus.ToDo) row.Status = SegmentStatus.Edited;
    }

    public static void Unplace(RundownSegment row) => (row.StartFrame, row.EndFrame) = (null, null);

    /// <summary>Lays the rows out one after another, each as long as it should be, to see on the ruler where it goes.</summary>
    public void LayOut()
    {
        foreach (var line in RundownTimes.Of(project).Lines)
        {
            if (!line.IsCounted || line.Seconds <= 0) Unplace(line.Part);
            else (line.Part.StartFrame, line.Part.EndFrame) = (FrameRates.ToFrames(line.Start, project.Fps), FrameRates.ToFrames(line.Start + line.Seconds, project.Fps));
        }
    }

    /// <summary>The row being played.</summary>
    public RundownSegment? At(int frame) => Rows.FirstOrDefault(r => r.IsPlaced && r.StartFrame <= frame && frame < r.EndFrame);
}
