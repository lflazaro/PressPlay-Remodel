using System.IO;
using System.Windows;
using PressPlay.Controls;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views;

/// <summary>Files of the media panel, and the story when nothing is selected.</summary>
public sealed partial class Inspector
{
    private UIElement ForFile(ProjectClip clip)
    {
        var info = clip.Info;
        Head(info.IsImage ? IconKind.Image : info.HasVideo ? IconKind.Video : IconKind.Audio, info.HasVideo ? Palette.Picture : Palette.Voice, () => clip.DisplayName,
            () => clip.DurationLabel + (clip.UseCount == 0 ? ", not used yet" : clip.UseCount == 1 ? ", used once" : $", used {clip.UseCount} times"), Command("clip-verify", style: "SmallTool"), Command("clip-reveal", style: "SmallTool"));
        var embargo = new DateBox { Value = clip.EmbargoUntil };
        embargo.Changed += () =>
        {
            clip.EmbargoUntil = embargo.Value;
            _session.Commit("Embargo");
        };
        _rows.Follow(() => embargo.Value = clip.EmbargoUntil);

        var rights = _rows.Choice("Rights", Enum.GetValues<RightsStatus>(), RundownNames.NameOf, () => clip.Rights, v => clip.Rights = v, tip: "Checked in preflight");
        return Page(clip.IsOffline ? Offline(clip) : null,
            Section("Details", true, null,
                _rows.Labelled("Name", _rows.Text(() => clip.Name, v => clip.Name = v, "File name", clip.FileName)),
                _rows.Labelled("Speaker", _rows.Text(() => clip.Speaker, v => clip.Speaker = v, "Speaker", "Name and surname")),
                _rows.Labelled("Role", _rows.Text(() => clip.SpeakerRole, v => clip.SpeakerRole = v, "Role", "Mayor, witness…")),
                _rows.Labelled("Place", _rows.Text(() => clip.Location, v => clip.Location = v, "Place", info.Location.Length > 0 ? info.Location : "City, building…")),
                _rows.Text(() => clip.Notes, v => clip.Notes = v, "Notes", "Notes", isParagraph: true)),
            Section("Rights and credit", true, null,
                rights,
                clip.Rights == RightsStatus.Embargoed ? _rows.Labelled("Until", embargo) : null,
                _rows.Labelled("Source", _rows.Text(() => clip.Source, v => clip.Source = v, "Source", "Agency, colleague, witness")),
                _rows.Labelled("Credit", _rows.Text(() => clip.CreditText, v => clip.CreditText = v, "Credit", "On-screen text")),
                _rows.Switch("Protect identity", () => clip.IsSensitive, v => clip.IsSensitive = v, "Protected person", "Minors, victims, anonymous sources")),
            info.HasAudio && info.HasVideo ? Section("Audio sync", false, null,
                _rows.Number(new NumberRow("Delay", () => clip.AudioDelay * 1000, v => clip.AudioDelay = v / 1000, -1000, 1000, 0) { Step = "Sound delay", Suffix = " ms", Nudge = 5 }),
                Remark("Left if the sound is late, right if it is early")) : null,
            Section("File", false, null, Details(clip),
                Ui.Row(Command("clip-relink", "Relink…"), info.HasVideo && !info.IsImage ? Command("clip-proxy", "Create proxy") : null)));
    }

    private static UIElement Details(ProjectClip clip)
    {
        var info = clip.Info;
        var lines = new List<(string, string)> { ("Folder", Path.GetDirectoryName(clip.FilePath) ?? "") };
        if (info.HasVideo) lines.Add(("Picture", $"{info.Width}×{info.Height}, {info.VideoCodec.ToUpperInvariant()}" + (info.IsHdr ? ", HDR" : "") + (info.IsInterlaced ? ", interlaced" : "")));
        if (info is { HasVideo: true, IsImage: false }) lines.Add(("Frame rate", FrameRates.ToLabel(info.Fps) + (info.IsVariableFrameRate ? ", variable" : "")));
        if (info.HasAudio) lines.Add(("Sound", $"{info.AudioCodec.ToUpperInvariant()}, {info.AudioSampleRate / 1000.0:0.#} kHz, {(info.AudioChannels == 1 ? "mono" : info.AudioChannels == 2 ? "stereo" : $"{info.AudioChannels} channels")}"));
        if (info.CreationTimeUtc is { } when) lines.Add(("Recorded", when.ToLocalTime().ToString("g")));
        if (info.Device.Length > 0) lines.Add(("Device", info.Device));
        if (info.FileSize > 0) lines.Add(("Size", info.FileSize > 1e9 ? $"{info.FileSize / 1e9:0.0} GB" : $"{info.FileSize / 1e6:0.0} MB"));
        return Ui.Column(4, lines.Select(l =>
        {
            var value = Ui.Text(l.Item2, "Small", Palette.TextSoft);
            value.ToolTip = l.Item2;
            return (UIElement)Ui.Columns("64,*", Ui.Text(l.Item1, "Small"), value);
        }).ToArray());
    }

    // ── The story ───────────────────────────────────────────────────────────

    private UIElement ForStory()
    {
        var project = Project;
        var story = project.Story;
        Head(IconKind.Outline, Palette.AccentLight, () => "Story", () => project.DurationFrames == 0 ? "Empty timeline" : $"{TimeCode.FormatShort(project.DurationSeconds)} long, {Shots(project)} shots", Command("project-settings", style: "SmallTool"));
        var date = new DateBox { Value = story.AirDate };
        date.Changed += () =>
        {
            story.AirDate = date.Value;
            _session.Commit("Air date");
        };
        _rows.Follow(() => date.Value = story.AirDate);
        var length = new NumberBox { Minimum = 0, Maximum = 7200, Step = 5, Width = 84, HorizontalAlignment = HorizontalAlignment.Left, Format = s => s <= 0 ? "Free" : TimeCode.FormatShort(s), Parse = t => TimeCode.TryParseLength(t, out double s) ? s : null };
        length.Changing += v =>
        {
            story.TargetSeconds = v;
            _session.Touch();
        };
        length.Committed += () => _session.Commit("Target");
        _rows.Follow(() => length.Value = story.TargetSeconds);

        var pieces = Remark("");
        _rows.Follow(() => pieces.Text = Summary(project));
        return Page(
            Section("Story", true, null,
                _rows.Labelled("Headline", _rows.Text(() => story.Headline, v => story.Headline = v, "Headline", "One sentence", isParagraph: true).With(b => b.MinHeight = 46), isAbove: true),
                _rows.Labelled("Slug", _rows.Text(() => story.Slug, v => story.Slug = v, "Slug", "Short name")),
                _rows.Labelled("Programme", _rows.Text(() => story.Programme, v => story.Programme = v, "Programme", "Where it airs")),
                _rows.Labelled("Air date", date),
                _rows.Labelled("Target", length)),
            Section("Crew", true, null,
                _rows.Labelled("Reporter", _rows.Text(() => story.Reporter, v => story.Reporter = v, "Reporter")),
                _rows.Labelled("Camera", _rows.Text(() => story.Camera, v => story.Camera = v, "Camera")),
                _rows.Labelled("Editor", _rows.Text(() => story.Editor, v => story.Editor = v, "Editor"))),
            Section("Summary", true, null, pieces));
    }

    private static int Shots(Project project) => project.Tracks.Where(t => t.IsVideo).SelectMany(t => t.Items).OfType<TrackItem>().Count(i => i.IsEnabled);

    /// <summary>What an editor-in-chief would ask at a glance.</summary>
    private static string Summary(Project project)
    {
        if (project.DurationFrames == 0)
            return "Import media, or write the step outline first.";
        var shots = project.Tracks.Where(t => t.IsVideo).SelectMany(t => t.Items).OfType<TrackItem>().Where(i => i.IsEnabled).ToList();
        double Seconds(IEnumerable<TrackItemBase> items) => FrameRates.ToSeconds(items.Sum(i => i.Length), project.Fps);
        var lines = new List<string>();
        if (shots.Count > 0) lines.Add($"Average shot: {Seconds(shots) / shots.Count:0.0} s");
        double voice = Seconds(project.Tracks.Where(t => t is { IsAudio: true, Role: TrackRole.Voice }).SelectMany(t => t.Items).Where(i => i.IsEnabled));
        if (voice > 0) lines.Add($"Voice-over: {TimeCode.FormatShort(voice)}");
        var speakers = shots.Select(project.ClipOf).OfType<ProjectClip>().Where(c => c.Speaker.Length > 0).GroupBy(c => c.Speaker).ToList();
        foreach (var speaker in speakers)
            lines.Add($"{speaker.Key}: {TimeCode.FormatShort(Seconds(shots.Where(s => project.ClipOf(s)?.Speaker == speaker.Key)))} on screen.");
        double left = project.Story.TargetSeconds - project.DurationSeconds;
        if (project.Story.TargetSeconds > 0) lines.Add(left >= 0.5 ? $"{TimeCode.FormatShort(left)} under" : left <= -0.5 ? $"{TimeCode.FormatShort(-left)} over" : "On target");
        return string.Join("\n", lines);
    }
}
