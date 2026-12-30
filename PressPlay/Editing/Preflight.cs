using PressPlay.Captions;
using PressPlay.Common;
using PressPlay.Effects;
using PressPlay.Icons;
using PressPlay.Models;

namespace PressPlay.Editing;

public enum Severity
{
    /// <summary>It can't air like this.</summary>
    Blocker,
    /// <summary>It should be looked at.</summary>
    Warning,
    /// <summary>Good to know.</summary>
    Note
}

/// <summary>Something found by the check before airing.</summary>
/// <param name="Frame">Where it happens, to go there.</param>
/// <param name="Item">What has to be changed, if it is one thing.</param>
/// <param name="Clip">The file concerned.</param>
/// <param name="FixName">Name of the button that solves it.</param>
/// <param name="Fix">Solves it. The caller makes the undo step.</param>
public sealed record Finding(Severity Severity, IconKind Icon, string Title, string Detail, int? Frame = null, TrackItemBase? Item = null, ProjectClip? Clip = null, string? FixName = null, Action? Fix = null);

/// <summary>
/// What a careful editor looks at before a piece airs: permissions, embargoes, credits, names, protected
/// people, claims to verify and technical slips. It only looks at the project, so it is instantaneous.
/// </summary>
public static class Preflight
{
    /// <summary>Texts of the templates. If one of them is still there, somebody forgot to write.</summary>
    private static readonly string[] Placeholders =
    {
        "Name Surname", "Role or organisation", "The headline goes here", "The words that matter, exactly as they were said", "what the figure means", "First news item", "Second news item", "Third news item",
        "First point", "Second point", "Third point", "Report: Name", "Camera: Name", "Editing: Name"
    };

    public static List<Finding> Check(TimelineEditor editor, AppSettings settings, DateTime now)
    {
        var project = editor.Project;
        var found = new List<Finding>();
        var seen = project.Tracks.Where(t => t is { IsVideo: true, IsHidden: false }).SelectMany(t => t.Items).Where(i => i.IsEnabled).OrderBy(i => i.Position).ToList();
        var pictures = seen.OfType<TrackItem>().ToList();
        var graphics = seen.OfType<GraphicTrackItem>().ToList();
        var heard = project.Tracks.Where(t => t is { IsAudio: true, IsMuted: false }).SelectMany(t => t.Items).OfType<MediaTrackItem>().Where(i => i.IsEnabled).ToList();
        var used = pictures.Concat(heard).OrderBy(i => i.Position).ToList();
        if (project.DurationFrames == 0)
            return found;

        CheckFiles(project, used, found);
        CheckRights(project, used, now, found);
        CheckPeople(project, used, found);
        CheckCredits(editor, settings, found);
        CheckClaims(project, found);
        CheckGraphics(project, graphics, found);
        CheckNames(project, graphics, found);
        CheckCaptions(project, found);
        CheckPicture(editor, pictures, found);
        CheckLength(project, found);
        return found.OrderBy(f => f.Severity).ThenBy(f => f.Frame ?? -1).ToList();
    }

    private static string Time(Project project, int frame) => TimeCode.FormatShort(FrameRates.ToSeconds(frame, project.Fps));

    // ── Files and permissions ───────────────────────────────────────────────

    private static void CheckFiles(Project project, List<MediaTrackItem> used, List<Finding> found)
    {
        foreach (var group in used.GroupBy(i => i.ClipId))
        {
            var clip = project.FindClip(group.Key);
            if (clip is { IsOffline: false })
                continue;
            var first = group.First();
            found.Add(new Finding(Severity.Blocker, IconKind.Error, $"File missing: “{clip?.DisplayName ?? first.DisplayName}”", "It will export as black.", first.Position, first, clip));
        }
    }

    private static void CheckRights(Project project, List<MediaTrackItem> used, DateTime now, List<Finding> found)
    {
        var when = project.Story.AirDate is { } date && date > now ? date : now;
        var unknown = new List<ProjectClip>();
        foreach (var group in used.GroupBy(i => i.ClipId))
        {
            if (project.FindClip(group.Key) is not { } clip)
                continue;
            var first = group.First();
            switch (clip.Rights)
            {
                case RightsStatus.Restricted:
                    found.Add(new Finding(Severity.Blocker, IconKind.Rights, $"Not allowed: “{clip.DisplayName}”", "Its rights forbid using it.", first.Position, first, clip));
                    break;
                case RightsStatus.Embargoed when clip.EmbargoUntil is null:
                    found.Add(new Finding(Severity.Blocker, IconKind.Embargo, $"Embargoed: “{clip.DisplayName}”", "No end date set.", first.Position, first, clip));
                    break;
                case RightsStatus.Embargoed when clip.EmbargoUntil > when:
                    found.Add(new Finding(Severity.Blocker, IconKind.Embargo, $"Embargoed: “{clip.DisplayName}”", project.Story.AirDate is null ? $"Until {clip.EmbargoUntil:g}." : $"Until {clip.EmbargoUntil:g}; it airs on {project.Story.AirDate:g}.", first.Position, first, clip));
                    break;
                case RightsStatus.Pending:
                    found.Add(new Finding(Severity.Warning, IconKind.Rights, $"Permission pending: “{clip.DisplayName}”", clip.Source.Length > 0 ? $"From {clip.Source}." : "Ask whoever recorded it.", first.Position, first, clip));
                    break;
                case RightsStatus.Unknown:
                    unknown.Add(clip);
                    break;
            }
        }
        if (unknown.Count > 0)
            found.Add(new Finding(Severity.Note, IconKind.Rights, unknown.Count == 1 ? $"Rights not checked: “{unknown[0].DisplayName}”" : $"{unknown.Count} files with unchecked rights", string.Join(", ", unknown.Take(4).Select(c => c.DisplayName)) + (unknown.Count > 4 ? "…" : ""),
                used.First(i => i.ClipId == unknown[0].Id).Position, Clip: unknown[0], FixName: "Mark as ours", Fix: () => unknown.ForEach(c => c.Rights = RightsStatus.Own)));
    }

    // ── People ──────────────────────────────────────────────────────────────

    private static void CheckPeople(Project project, List<MediaTrackItem> used, List<Finding> found)
    {
        foreach (var item in used)
        {
            if (project.ClipOf(item) is not { IsSensitive: true } clip)
                continue;
            if (item is TrackItem picture && clip.Info.HasVideo && !picture.Effects.OfType<IdentityMaskEffect>().Any(m => m.IsEnabled))
                found.Add(new Finding(Severity.Blocker, IconKind.Shield, "Identity exposed", $"“{clip.DisplayName}” has no mask.", item.Position, item, clip));
            else if (item is TrackItem followed && followed.Effects.OfType<IdentityMaskEffect>().Any(m => m.IsEnabled && m.Track.Count > 0 && (m.Track[0].Frame > item.Start + 3 || m.Track[^1].Frame < item.SourceEnd - 4)))
                found.Add(new Finding(Severity.Warning, IconKind.Shield, "Mask stops tracking", $"The face may show in part of “{clip.DisplayName}”.", item.Position, item, clip));
            if (clip.Info.HasAudio && !item.IsMuted && item.Volume > 0 && !item.DisguiseVoice && !item.IsFreezeFrame && (item is AudioTrackItem || clip.Speaker.Length > 0))
                found.Add(new Finding(Severity.Warning, IconKind.Voice, "Voice exposed", $"“{clip.DisplayName}” isn't disguised.", item.Position, item, clip, "Disguise", () => item.DisguiseVoice = true));
        }
    }

    private static void CheckCredits(TimelineEditor editor, AppSettings settings, List<Finding> found)
    {
        var project = editor.Project;
        var credits = AutoGraphics.MissingCredits(project);
        if (credits.Count > 0)
            found.Add(new Finding(Severity.Warning, IconKind.SourceCredit, credits.Count == 1 ? $"Credit missing: “{credits[0].Credit}”" : $"{credits.Count} credits missing", "Required by the licence.", credits[0].From, FixName: "Add", Fix: () => AutoGraphics.AddCredits(editor, settings)));
        foreach (var (frame, clip) in AutoGraphics.MissingNames(project))
            found.Add(new Finding(Severity.Warning, IconKind.LowerThird, $"No name graphic: {clip.Speaker}", "First time they speak.", frame, Clip: clip, FixName: "Add", Fix: () =>
            {
                var name = GraphicFactory.Create(GraphicKind.LowerThird, project, settings, clip);
                int from = frame + FrameRates.ToFrames(1, project.Fps);
                editor.Overwrite(editor.FreeTrack(TimelineTrackType.Video, TrackRole.Graphics, from, from + name.Length), from, name);
            }));
    }

    private static void CheckClaims(Project project, List<Finding> found)
    {
        foreach (var marker in project.Markers.Where(m => m is { Kind: MarkerKind.FactCheck, IsResolved: false }))
            found.Add(new Finding(Severity.Blocker, IconKind.Search, "Fact not verified", marker.Text.Length > 0 ? marker.Text : "Marker without text.", marker.Frame, FixName: "Verified", Fix: () => marker.IsResolved = true));
    }

    // ── What is written ─────────────────────────────────────────────────────

    private static void CheckGraphics(Project project, List<GraphicTrackItem> graphics, List<Finding> found)
    {
        foreach (var graphic in graphics)
        {
            var words = graphic.Words;
            var name = GraphicNames.NameOf(graphic.Kind);
            if (Placeholders.Concat(TitleTemplates.Examples).FirstOrDefault(p => words.Contains(p, StringComparison.OrdinalIgnoreCase)) is { } forgotten || graphic is { Kind: GraphicKind.Location, Title: "Place" } or { Kind: GraphicKind.SourceCredit, Title: "Source" })
            {
                found.Add(new Finding(Severity.Blocker, GraphicNames.IconOf(graphic.Kind), $"{name}: placeholder text", graphic.DisplayName, graphic.Position, graphic));
                continue;
            }
            if (graphic.Kind is GraphicKind.Ticker or GraphicKind.Logo or GraphicKind.SourceCredit or GraphicKind.Tag)
                continue;
            if (graphic.Kind == GraphicKind.Design ? graphic.Design is not { Layers.Count: > 0 } : words.Trim().Length == 0)
            {
                found.Add(new Finding(Severity.Warning, GraphicNames.IconOf(graphic.Kind), $"{name}: empty", "Nothing written.", graphic.Position, graphic));
                continue;
            }
            // About three words per second, plus the time it takes to notice it.
            double needed = 1 + RundownSegment.CountWords(words) / 3.2, seconds = FrameRates.ToSeconds(graphic.Length, project.Fps);
            if (seconds < needed - 0.25)
                found.Add(new Finding(Severity.Warning, GraphicNames.IconOf(graphic.Kind), $"Too short to read: “{graphic.DisplayName}”", $"{seconds:0.0} s; it needs {needed:0.0} s.", graphic.Position, graphic, FixName: "Extend", Fix: () => graphic.Length = FrameRates.ToFramesCeiling(needed, project.Fps)));
        }
    }

    /// <summary>The same person written in two ways, which is what gets most corrections from the audience.</summary>
    private static void CheckNames(Project project, List<GraphicTrackItem> graphics, List<Finding> found)
    {
        var names = new List<(string Name, int? Frame, TrackItemBase? Item, ProjectClip? Clip)>();
        names.AddRange(graphics.Where(g => g.Kind == GraphicKind.LowerThird).Select(g => (g.Title.Trim(), (int?)g.Position, (TrackItemBase?)g, (ProjectClip?)null)));
        names.AddRange(graphics.Where(g => g.Kind == GraphicKind.Quote).Select(g => (g.Kicker.Trim(), (int?)g.Position, (TrackItemBase?)g, (ProjectClip?)null)));
        names.AddRange(project.Clips.Select(c => (c.Speaker.Trim(), (int?)null, (TrackItemBase?)null, (ProjectClip?)c)));
        names.AddRange(project.Rundown.Select(p => (p.Speaker.Trim(), p.StartFrame, (TrackItemBase?)null, (ProjectClip?)null)));
        names.RemoveAll(n => n.Name.Length < 4 || Placeholders.Contains(n.Name));
        var told = new HashSet<string>();
        for (int i = 0; i < names.Count; i++)
            for (int j = i + 1; j < names.Count; j++)
            {
                var (a, b) = (names[i].Name, names[j].Name);
                if (a == b || !IsSuspicious(a, b) || !told.Add(string.CompareOrdinal(a, b) < 0 ? $"{a}|{b}" : $"{b}|{a}"))
                    continue;
                found.Add(new Finding(Severity.Warning, IconKind.Person, $"“{a}” or “{b}”?", "Same person, two spellings.", names[i].Frame ?? names[j].Frame, names[i].Item ?? names[j].Item, names[i].Clip ?? names[j].Clip));
            }
    }

    internal static bool IsSuspicious(string a, string b)
    {
        // The same words with other capitals or accents are the same person too.
        if (string.Compare(a, b, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) == 0)
            return true;
        int distance = Distance(a.ToLowerInvariant(), b.ToLowerInvariant());
        return distance <= (Math.Min(a.Length, b.Length) >= 9 ? 2 : 1);
    }

    /// <summary>How many letters have to change to turn one word into the other.</summary>
    private static int Distance(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 2)
            return 99;
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int diagonal = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[b.Length];
    }

    private static void CheckCaptions(Project project, List<Finding> found)
    {
        var captions = project.Tracks.Where(t => t is { Type: TimelineTrackType.Caption, IsHidden: false }).SelectMany(t => t.Items).OfType<CaptionTrackItem>().Where(c => c.IsEnabled).OrderBy(c => c.Position).ToList();
        var fast = captions.Where(c => CaptionRules.Describe(c.Text, FrameRates.ToSeconds(c.Length, project.Fps)).IsProblem).ToList();
        if (fast.Count > 0)
            found.Add(new Finding(Severity.Warning, IconKind.Captions, fast.Count == 1 ? "1 caption is hard to read" : $"{fast.Count} captions are hard to read", CaptionRules.Describe(fast[0].Text, FrameRates.ToSeconds(fast[0].Length, project.Fps)).Text, fast[0].Position, fast[0]));
        var empty = captions.Where(c => c.Text.Trim().Length == 0).ToList();
        if (empty.Count > 0)
            found.Add(new Finding(Severity.Note, IconKind.Captions, empty.Count == 1 ? "1 empty caption" : $"{empty.Count} empty captions", "No text.", empty[0].Position, empty[0]));
    }

    // ── Picture ─────────────────────────────────────────────────────────────

    private static void CheckPicture(TimelineEditor editor, List<TrackItem> pictures, List<Finding> found)
    {
        var project = editor.Project;
        foreach (var (from, to) in Holes(project))
            found.Add(new Finding(Severity.Warning, IconKind.Picture, to >= project.DurationFrames ? "Black at the end" : from == 0 ? "Black at the start" : "Black gap", $"{Time(project, from)}, {FrameRates.ToSeconds(to - from, project.Fps):0.0} s.", from));

        foreach (var item in pictures.Where(i => i.Length <= 4))
            found.Add(new Finding(Severity.Warning, IconKind.Cut, "Flash frame", $"“{item.DisplayName}”, {(item.Length == 1 ? "1 frame" : $"{item.Length} frames")}.", item.Position, item));

        foreach (var track in project.Tracks.Where(t => t is { IsVideo: true, IsHidden: false }))
        {
            TrackItem? before = null;
            foreach (var item in track.InOrder().OfType<TrackItem>().Where(i => i is { IsEnabled: true, IsImage: false }))
            {
                if (before is not null && before.ClipId == item.ClipId && item.Position == before.EndPosition && item.Speed > 0 && before.Speed > 0 && item.Start - before.SourceEnd is > 2 or < -2 && !IsCovered(project, track, item.Position))
                    found.Add(new Finding(Severity.Note, IconKind.Transition, "Jump cut", "Cover it, or add a white flash.", item.Position, item, FixName: "White flash", Fix: () => editor.AddTransition(item, TransitionKind.WhiteFlash, Math.Max(2, FrameRates.ToFrames(0.24, project.Fps)))));
                before = item;
            }
        }

        foreach (var item in pictures)
        {
            if (project.ClipOf(item) is not { Info: { Width: > 0, Height: > 0 } info } clip)
                continue;
            if (item.FlipHorizontal)
                found.Add(new Finding(Severity.Note, IconKind.Flip, $"Mirrored: “{item.DisplayName}”", "Signs and plates read backwards.", item.Position, item, clip));
            double fit = item.FitMode is FitMode.Fill ? Math.Max((double)project.Width / info.Width, (double)project.Height / info.Height) : Math.Min((double)project.Width / info.Width, (double)project.Height / info.Height);
            double largest = item.Keyframes.TryGetValue(nameof(TrackItem.ScaleX), out var curve) && curve.Count > 0 ? curve.Keys.Max(k => k.Value) : item.ScaleX;
            if (fit * largest > 1.9)
                found.Add(new Finding(Severity.Note, IconKind.ZoomIn, $"Soft picture: “{item.DisplayName}”", $"Enlarged to {fit * largest * 100:0} %.", item.Position, item, clip));
        }
    }

    private static bool IsCovered(Project project, Track track, int frame) =>
        project.Tracks.Take(project.Tracks.IndexOf(track)).Any(t => t is { IsVideo: true, IsHidden: false } && t.Items.OfType<TrackItem>().Any(i => i.IsEnabled && i.Position < frame && i.EndPosition > frame));

    /// <summary>Stretches where no track has a picture. Full-screen graphics count as one.</summary>
    internal static List<(int From, int To)> Holes(Project project)
    {
        var covers = project.Tracks.Where(t => t is { IsVideo: true, IsHidden: false }).SelectMany(t => t.Items)
            .Where(i => i.IsEnabled && (i is TrackItem || i is GraphicTrackItem { Kind: GraphicKind.Title or GraphicKind.Credits or GraphicKind.KeyFigure or GraphicKind.BulletList or GraphicKind.Quote } or GraphicTrackItem { Design.IsOpaque: true })).OrderBy(i => i.Position);
        var holes = new List<(int, int)>();
        int at = 0, end = project.DurationFrames;
        foreach (var item in covers)
        {
            if (item.Position > at)
                holes.Add((at, item.Position));
            at = Math.Max(at, item.EndPosition);
        }
        if (at < end)
            holes.Add((at, end));
        return holes;
    }

    private static void CheckLength(Project project, List<Finding> found)
    {
        double target = project.Story.TargetSeconds, extra = project.DurationSeconds - target;
        if (target <= 0 || Math.Abs(extra) < Math.Max(2, target * 0.04))
            return;
        found.Add(new Finding(extra > 0 ? Severity.Warning : Severity.Note, IconKind.Clock, extra > 0 ? $"{TimeCode.FormatShort(extra)} over" : $"{TimeCode.FormatShort(-extra)} under", $"{TimeCode.FormatShort(project.DurationSeconds)}; target {TimeCode.FormatShort(target)}.", extra > 0 ? FrameRates.ToFrames(target, project.Fps) : null));
    }
}
