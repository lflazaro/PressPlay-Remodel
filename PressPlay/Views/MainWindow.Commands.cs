using System.Windows.Controls;
using System.Windows.Input;
using PressPlay.Commands;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Views.Dialogs;

namespace PressPlay.Views;

/// <summary>Everything the window can do, with its name, icon and keys.</summary>
public partial class MainWindow
{
    private const ModifierKeys Ctrl = ModifierKeys.Control, Shift = ModifierKeys.Shift, Alt = ModifierKeys.Alt;

    private static Shortcut K(Key key, ModifierKeys modifiers = ModifierKeys.None) => new(key, modifiers);

    private CommandSet CreateCommands()
    {
        var set = new CommandSet();
        string group = "";
        void Add(string id, string name, IconKind icon, Action run, Shortcut[]? keys = null, string help = "", Func<bool>? can = null, Func<bool>? isOn = null, bool repeats = false) =>
            set.Add(new AppCommand { Id = id, Name = name, Icon = icon, Run = run, Keys = keys ?? Array.Empty<Shortcut>(), Help = help, Can = can, IsOn = isOn, CanRepeat = repeats, Group = group });

        bool HasSelection() => _session.Primary is not null;
        bool HasSound() => _session.Selection.OfType<MediaTrackItem>().Any(i => Project.ClipOf(i)?.Info.HasAudio == true);
        bool HasStory() => Project.DurationFrames > 0;
        bool HasRange() => Project.MarkIn is not null || Project.MarkOut is not null;

        group = "Project";
        Add("new", "New project…", IconKind.New, NewProject, new[] { K(Key.N, Ctrl) });
        Add("open", "Open…", IconKind.Open, OpenProject, new[] { K(Key.O, Ctrl) });
        Add("save", "Save", IconKind.Save, () => Save(), new[] { K(Key.S, Ctrl) });
        Add("save-as", "Save as…", IconKind.SaveAs, () => SaveAs(), new[] { K(Key.S, Ctrl | Shift) });
        Add("versions", "Version history…", IconKind.History, ShowVersions, help: "One copy is kept per save");
        Add("package", "Collect project files…", IconKind.Package, PackageProject, help: "Project and media in one folder");
        Add("project-settings", "Project settings…", IconKind.Settings, ShowProjectSettings, help: "Picture size, frame rate and length");
        Add("export", "Export…", IconKind.Export, ShowExport, new[] { K(Key.E, Ctrl) }, "Several destinations at once", HasStory);
        Add("preferences", "Preferences…", IconKind.Settings, ShowPreferences, new[] { K(Key.OemComma, Ctrl) });
        Add("exit", "Exit", IconKind.Close, Close, new[] { K(Key.F4, Alt) });

        group = "Edit";
        Add("undo", "Undo", IconKind.Undo, _session.UndoStep, new[] { K(Key.Z, Ctrl) }, can: () => _session.Undo.CanUndo, repeats: true);
        Add("redo", "Redo", IconKind.Redo, _session.RedoStep, new[] { K(Key.Y, Ctrl), K(Key.Z, Ctrl | Shift) }, can: () => _session.Undo.CanRedo, repeats: true);
        Add("cut", "Cut", IconKind.Cut, () => { Copy(); Delete(); }, new[] { K(Key.X, Ctrl) }, can: HasSelection);
        Add("copy", "Copy", IconKind.Copy, Copy, new[] { K(Key.C, Ctrl) }, can: HasSelection);
        Add("paste", "Paste", IconKind.Paste, () => Paste(Playhead), new[] { K(Key.V, Ctrl) }, "At the playhead", () => _clipboard.Count > 0);
        Add("paste-looks", "Paste attributes", IconKind.Palette, PasteLook, new[] { K(Key.V, Ctrl | Alt) }, "Colour, effects, framing and volume", () => _clipboard.Count > 0 && HasSelection());
        Add("duplicate", "Duplicate", IconKind.Duplicate, Duplicate, new[] { K(Key.D, Ctrl) }, can: HasSelection);
        Add("delete", "Delete", IconKind.Trash, Delete, new[] { K(Key.Delete), K(Key.Back) }, "Leaves a gap; on a gap, closes it", () => HasSelection() || _timeline.Surface.SelectedGap is not null || _media.IsKeyboardFocusWithin && _media.Selected is not null);
        Add("ripple-delete", "Ripple delete", IconKind.RippleDelete, RippleDelete, new[] { K(Key.Delete, Shift), K(Key.Back, Shift) }, "Closes the gap", () => HasSelection() || _timeline.Surface.SelectedGap is not null);
        Add("select-all", "Select all", IconKind.Select, () => _session.SelectMany(Project.Tracks.Where(t => !t.IsLocked).SelectMany(t => t.Items)), new[] { K(Key.A, Ctrl) });
        Add("select-after", "Select forward", IconKind.StepForward, () => _session.SelectMany(Project.Tracks.Where(t => !t.IsLocked).SelectMany(t => t.Items).Where(i => i.EndPosition > Playhead)), new[] { K(Key.A, Ctrl | Shift) }, "Everything after the playhead");

        group = "Clips";
        Add("tool-select", "Selection tool", IconKind.Select, () => _session.Tool = TimelineTool.Select, new[] { K(Key.V) });
        Add("tool-razor", "Razor tool", IconKind.Razor, () => _session.Tool = TimelineTool.Razor, new[] { K(Key.B) }, "Click a clip to cut it");
        Add("split", "Split at playhead", IconKind.Split, () => Split(false), new[] { K(Key.S), K(Key.K, Ctrl) }, can: HasStory);
        Add("split-all", "Split all tracks", IconKind.Split, () => Split(true), new[] { K(Key.S, Shift) }, can: HasStory);
        Add("trim-start", "Trim start to playhead", IconKind.TrimStart, () => TrimToPlayhead(true, true), new[] { K(Key.Q) }, "Closes the gap", HasStory);
        Add("trim-end", "Trim end to playhead", IconKind.TrimEnd, () => TrimToPlayhead(false, true), new[] { K(Key.W) }, "Closes the gap", HasStory);
        Add("trim-start-gap", "Trim start, leave gap", IconKind.TrimStart, () => TrimToPlayhead(true, false), new[] { K(Key.Q, Shift) }, can: HasStory);
        Add("trim-end-gap", "Trim end, leave gap", IconKind.TrimEnd, () => TrimToPlayhead(false, false), new[] { K(Key.W, Shift) }, can: HasStory);
        Add("nudge-left", "Nudge 1 frame left", IconKind.ChevronLeft, () => Nudge(-1), new[] { K(Key.Left, Alt) }, can: HasSelection, repeats: true);
        Add("nudge-right", "Nudge 1 frame right", IconKind.ChevronRight, () => Nudge(1), new[] { K(Key.Right, Alt) }, can: HasSelection, repeats: true);
        Add("transition", "Add dissolve", IconKind.Transition, () => AddTransition(TransitionKind.Dissolve), new[] { K(Key.T) }, "At the nearest cut", HasStory);
        Add("freeze", "Freeze frame", IconKind.Freeze, FreezeFrame, new[] { K(Key.F, Shift) }, "2 seconds, at the playhead", () => PictureAtPlayhead() is not null);
        Add("detach-audio", "Detach audio", IconKind.DetachAudio, DetachAudio, can: () => _session.Selection.OfType<TrackItem>().Any(i => !i.IsMuted && Project.ClipOf(i)?.Info.HasAudio == true));
        Add("link", "Link", IconKind.Link, () => { _session.Editor.Link(_session.Selection.ToList()); _session.CommitEdit("Link"); }, new[] { K(Key.L, Ctrl) }, "Move and cut them together", () => _session.Selection.Count > 1);
        Add("unlink", "Unlink", IconKind.Unlink, () => { _session.Editor.Unlink(_session.Selection.ToList()); _session.CommitEdit("Unlink"); }, new[] { K(Key.L, Ctrl | Shift) }, can: () => _session.Selection.Any(i => i.LinkId is not null));
        Add("enable", "Enable clip", IconKind.Eye, ToggleEnabled, new[] { K(Key.E, Shift) }, "", HasSelection, () => _session.Primary?.IsEnabled ?? false);
        Add("close-gaps", "Close all gaps", IconKind.CloseGaps, CloseGaps, help: "On the active track", can: HasStory);
        Add("tighten", "Remove pauses", IconKind.CloseGaps, TightenPauses, help: "Cuts silences out of speech", can: HasSound);
        Add("match-loudness", "Match loudness", IconKind.Audio, MatchLoudness, help: "Levels the selected clips", can: HasSound);
        Add("show-in-media", "Match frame", IconKind.Media, ShowInMedia, new[] { K(Key.F) }, "Same frame in the source viewer", () => _session.Primary is MediaTrackItem);
        Add("replace", "Replace with selected media", IconKind.Refresh, ReplaceClip, help: "Keeps length and effects", can: () => _session.Primary is MediaTrackItem && _media.Selected is { Status: MediaStatus.Ready });

        group = "Playback";
        Add("play", "Play / pause", IconKind.Play, () => _viewer.Active.TogglePlay(), new[] { K(Key.Space) });
        Add("shuttle-back", "Shuttle back", IconKind.StepBack, () => _viewer.Active.Shuttle(-1), new[] { K(Key.J) });
        Add("stop", "Stop", IconKind.Stop, () => _viewer.Active.Pause(), new[] { K(Key.K) });
        Add("shuttle-forward", "Shuttle forward", IconKind.StepForward, () => _viewer.Active.Shuttle(1), new[] { K(Key.L) });
        Add("frame-back", "Previous frame", IconKind.StepBack, () => Step(-1), new[] { K(Key.Left) }, repeats: true);
        Add("frame-forward", "Next frame", IconKind.StepForward, () => Step(1), new[] { K(Key.Right) }, repeats: true);
        Add("second-back", "Back 1 second", IconKind.ChevronLeft, () => Step(-FrameRates.ToFrames(1, Project.Fps)), new[] { K(Key.Left, Shift) }, repeats: true);
        Add("second-forward", "Forward 1 second", IconKind.ChevronRight, () => Step(FrameRates.ToFrames(1, Project.Fps)), new[] { K(Key.Right, Shift) }, repeats: true);
        Add("cut-previous", "Previous cut", IconKind.PreviousCut, () => JumpToCut(-1), new[] { K(Key.Up) }, repeats: true);
        Add("cut-next", "Next cut", IconKind.NextCut, () => JumpToCut(1), new[] { K(Key.Down) }, repeats: true);
        Add("start", "Go to start", IconKind.GoToStart, () => GoTo(0), new[] { K(Key.Home) });
        Add("end", "Go to end", IconKind.GoToEnd, () => GoTo(int.MaxValue), new[] { K(Key.End) });
        Add("play-around", "Play around", IconKind.Loop, PlayAround, new[] { K(Key.Space, Shift) }, "2 s before and after the playhead", HasStory);
        Add("loop", "Loop", IconKind.Loop, ToggleLoop, new[] { K(Key.R, Ctrl) }, "The story, or in to out", isOn: () => _session.Programme.IsLooping);

        group = "Marks";
        Add("mark-in", "Mark in", IconKind.MarkIn, () => Mark(true), new[] { K(Key.I) });
        Add("mark-out", "Mark out", IconKind.MarkOut, () => Mark(false), new[] { K(Key.O) });
        Add("mark-clip", "Mark clip", IconKind.Select, MarkClip, new[] { K(Key.X) }, can: () => HasSelection() || PictureAtPlayhead() is not null);
        Add("mark-clear", "Clear in and out", IconKind.ClearMarks, ClearMarks, new[] { K(Key.X, Alt) }, can: () => _viewer.IsSourceActive ? _session.SourceClip is { } c && (c.MarkIn ?? c.MarkOut) is not null : HasRange());
        Add("lift", "Lift", IconKind.Lift, () => RemoveRange(false), new[] { K(Key.Delete, Ctrl) }, "Removes in to out, leaves a gap", HasRange);
        Add("extract", "Extract", IconKind.Extract, () => RemoveRange(true), new[] { K(Key.Delete, Ctrl | Shift) }, "Removes in to out, closes the gap", HasRange);
        Add("marker", "Add marker", IconKind.Marker, () => AddMarker(MarkerKind.Note), new[] { K(Key.M) }, "Works while playing");
        Add("marker-fact", "Add fact to verify", IconKind.Search, () => AddMarker(MarkerKind.FactCheck), new[] { K(Key.M, Shift) }, "Blocks the preflight check until ticked");
        Add("marker-next", "Next marker", IconKind.NextCut, () => JumpToMarker(1), new[] { K(Key.PageDown) });
        Add("marker-previous", "Previous marker", IconKind.PreviousCut, () => JumpToMarker(-1), new[] { K(Key.PageUp) });

        group = "Media";
        Add("import", "Import files…", IconKind.Import, ImportFiles, new[] { K(Key.I, Ctrl) });
        Add("import-folder", "Import folder…", IconKind.Folder, ImportFolder, new[] { K(Key.I, Ctrl | Shift) }, "Or a whole memory card");
        Add("record-camera", "Record from camera…", IconKind.Camera, RecordCamera, help: "Stand-up or statement");
        Add("insert", "Insert", IconKind.Insert, () => PlaceSource(SourceEdit.Insert), new[] { K(Key.OemComma) }, "Pushes the rest", HasSource);
        Add("overwrite", "Overwrite", IconKind.Overwrite, () => PlaceSource(SourceEdit.Overwrite), new[] { K(Key.OemPeriod) }, "Replaces what is there", HasSource);
        Add("append", "Append", IconKind.Plus, () => PlaceSource(SourceEdit.Append), new[] { K(Key.E) }, "At the end of the story", HasSource);
        Add("clip-open", "Open in source viewer", IconKind.Film, () => { if (_media.Selected is { } c) _session.OpenSource(c); }, can: () => _media.Selected is { Status: MediaStatus.Ready });
        Add("clip-verify", "Verify file…", IconKind.Verify, VerifyClip, help: "Origin, date, place and fingerprint", can: () => _media.Selected is { IsOffline: false });
        Add("clip-relink", "Relink file…", IconKind.Search, RelinkClip, can: () => _media.Selected is not null);
        Add("clip-reveal", "Show in folder", IconKind.Folder, RevealClip, can: () => _media.Selected is { IsOffline: false });
        Add("clip-uses", "Select in timeline", IconKind.Select, () => { if (_media.Selected is { } c) _session.SelectMany(Project.UsesOf(c)); }, can: () => _media.Selected is { UseCount: > 0 });
        Add("clip-proxy", "Create proxy", IconKind.Speed, () => { if (_media.Selected is { } c) _ = _session.Library.MakeProxyAsync(c); }, help: "Smoother editing; exports use the original", can: () => _media.Selected is { Status: MediaStatus.Ready, HasProxy: false, ItemType: TrackItemType.Video });
        Add("clip-poster", "Set as thumbnail", IconKind.FrameGrab, SetPoster, help: "Frame in the source viewer", can: () => _media.Selected is { } c && c == _session.SourceClip);
        Add("clip-remove", "Remove from project", IconKind.Trash, RemoveClips, help: "The file stays on disk", can: () => _media.Selected is not null);

        group = "Journalism";
        Add("voice-over", "Record voice-over", IconKind.Record, StartVoiceOver, new[] { K(Key.R) }, "At the playhead");
        Add("name-graphic", "Add name graphic", IconKind.LowerThird, AddNameGraphic, new[] { K(Key.T, Ctrl) }, "Fills in the speaker on screen");
        Add("title-editor", "Title editor…", IconKind.Title, () => EditTitle(null), help: "Draw your own graphics");
        Add("teleprompter", "Teleprompter", IconKind.Teleprompter, ShowTeleprompter, new[] { K(Key.F6) }, "Reads the outline's script");
        Add("preflight", "Preflight check", IconKind.Preflight, () => ShowPanel("preflight"), new[] { K(Key.F7) }, "Rights, credits, names, gaps and length");
        Add("credits-auto", "Add source credits", IconKind.SourceCredit, AddCredits, help: "On every shot that requires one");
        Add("outline", "Step outline…", IconKind.Outline, () => ShowOutline(), new[] { K(Key.F8) }, "In its own window");
        Add("outline-excel", "Export outline to Excel…", IconKind.Table, () => ExportOutline(false), can: () => Project.Rundown.Count > 0);
        Add("outline-pdf", "Export outline to PDF…", IconKind.Print, () => ExportOutline(true), can: () => Project.Rundown.Count > 0);
        Add("frame-grab", "Save frame…", IconKind.FrameGrab, GrabFrame, new[] { K(Key.F9) }, "At full size", () => _viewer.IsSourceActive ? _session.SourceClip is { Info.HasVideo: true } : HasStory());

        group = "View";
        Add("fullscreen", "Full screen", IconKind.Fullscreen, ShowFullscreen, new[] { K(Key.F11), K(Key.F, Ctrl) }, can: HasStory);
        Add("zoom-in", "Zoom in", IconKind.ZoomIn, () => _timeline.ZoomBy(1.35), new[] { K(Key.OemPlus) }, repeats: true);
        Add("zoom-out", "Zoom out", IconKind.ZoomOut, () => _timeline.ZoomBy(1 / 1.35), new[] { K(Key.OemMinus) }, repeats: true);
        Add("zoom-fit", "Zoom to fit", IconKind.ZoomFit, () => _timeline.Fit(), new[] { K(Key.Z, Shift) });
        Add("zoom-selection", "Zoom to selection", IconKind.ZoomFit, () => _timeline.FitSelection(), new[] { K(Key.Z) }, can: HasSelection);
        Add("snapping", "Snapping", IconKind.Magnet, () => { Project.IsSnappingEnabled = !Project.IsSnappingEnabled; }, new[] { K(Key.N) }, "Shift inverts it while dragging", isOn: () => Project.IsSnappingEnabled);
        Add("follow", "Follow playhead", IconKind.Follow, () => _settings.FollowPlayhead = !_settings.FollowPlayhead, help: "Scrolls while playing", isOn: () => _settings.FollowPlayhead);
        Add("safe-areas", "Safe areas", IconKind.SafeAreas, () => _settings.ShowSafeAreas = !_settings.ShowSafeAreas, new[] { K(Key.G) }, isOn: () => _settings.ShowSafeAreas);
        int number = 0;
        foreach (var (id, name, icon) in new[]
                 {
                     ("media", "Media", IconKind.Media), ("outline", "Step outline panel", IconKind.Outline), ("graphics", "Graphics", IconKind.Graphics), ("captions", "Captions", IconKind.Captions),
                     ("voice", "Voice and sound", IconKind.Voice), ("looks", "Looks", IconKind.Looks), ("markers", "Markers", IconKind.Marker), ("preflight", "Preflight", IconKind.Preflight)
                 })
            Add("show-" + id, name, icon, () => ShowPanel(id), new[] { K(Key.D1 + number++, Ctrl) }, isOn: () => _panel == id);

        group = "Help";
        Add("shortcuts", "Keyboard shortcuts", IconKind.Keyboard, ShowShortcuts, new[] { K(Key.F1) });
        Add("report-issue", "Report a problem…", IconKind.Report, () => OpenWeb("https://github.com/lflazaro/PressPlay-Remodel/issues"));
        Add("website", "Website", IconKind.Globe, () => OpenWeb(Website));
        Add("logs", "Open log folder", IconKind.Folder, () => Reveal(Common.Log.CurrentFile));
        Add("about", "About PressPlay", IconKind.Info, ShowAbout);
        return set;
    }

    private void BuildMenu()
    {
        object Undo() => _commands.Entry("undo", _session.Undo.CanUndo ? $"Undo: {_session.Undo.UndoName}" : "Undo");
        object Redo() => _commands.Entry("redo", _session.Undo.CanRedo ? $"Redo: {_session.Undo.RedoName}" : "Redo");

        MainMenu.Items.Add(_commands.Menu("File", "new", "open", (Func<object?>)RecentMenu, "-", "save", "save-as", "versions", "package", "-", "import", "import-folder", "record-camera", "-", "project-settings", "preferences", "-", "export", "frame-grab", "-", "exit"));
        MainMenu.Items.Add(_commands.Menu("Edit", (Func<object?>)Undo, (Func<object?>)Redo, "-", "cut", "copy", "paste", "paste-looks", "duplicate", "-", "delete", "ripple-delete", "-", "select-all", "select-after", "-", "mark-in", "mark-out", "mark-clip", "mark-clear", "lift", "extract"));
        MainMenu.Items.Add(_commands.Menu("Clip", "split", "split-all", "trim-start", "trim-end", "-", "transition", (Func<object?>)SpeedMenu, "freeze", "-", "detach-audio", "match-loudness", "tighten", "-", "link", "unlink", "enable", "replace", "-", "close-gaps", (Func<object?>)NewTrackMenu));
        MainMenu.Items.Add(_commands.Menu("Story", "outline", "voice-over", "teleprompter", "-", "name-graphic", "title-editor", "credits-auto", "-", "marker", "marker-fact", "-", "outline-excel", "outline-pdf", "-", "preflight"));
        MainMenu.Items.Add(_commands.Menu("View", "fullscreen", "-", "zoom-in", "zoom-out", "zoom-fit", "zoom-selection", "-", "snapping", "follow", "safe-areas", "-", "show-media", "show-outline", "show-graphics", "show-captions", "show-voice", "show-looks", "show-markers", "show-preflight"));
        MainMenu.Items.Add(_commands.Menu("Help", "shortcuts", "-", "report-issue", "website", "logs", "-", "about"));
    }

    private object? RecentMenu()
    {
        var menu = new MenuItem { Header = "Open recent" };
        Themes.Look.SetIcon(menu, IconKind.Clock);
        foreach (var recent in Common.RecentProjects.Load())
        {
            var item = new MenuItem { Header = recent.Name.Replace("_", "__"), ToolTip = recent.FilePath, InputGestureText = recent.LastOpened.ToString("d MMM") };
            item.Click += (_, _) => OpenRecent(recent.FilePath);
            menu.Items.Add(item);
        }
        menu.IsEnabled = menu.Items.Count > 0;
        return menu;
    }

    private object? SpeedMenu()
    {
        var items = _session.Selection.OfType<MediaTrackItem>().Where(i => i is not TrackItem { IsImage: true }).ToList();
        var menu = new MenuItem { Header = "Speed", IsEnabled = items.Count > 0 };
        Themes.Look.SetIcon(menu, IconKind.Speed);
        foreach (double speed in new[] { 0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 4 })
        {
            var item = new MenuItem { Header = speed == 1 ? "Normal" : $"{speed * 100:0} %", IsChecked = items.Count > 0 && items.All(i => Math.Abs(i.Speed - speed) < 0.001) };
            item.Click += (_, _) => SetSpeed(speed);
            menu.Items.Add(item);
        }
        return menu;
    }

    private object? NewTrackMenu()
    {
        var menu = new MenuItem { Header = "New track" };
        Themes.Look.SetIcon(menu, IconKind.Plus);
        AddTrackKinds(menu);
        return menu;
    }

    /// <summary>One entry for each kind of track: the pictures first, the sound after them.</summary>
    private void AddTrackKinds(ItemsControl menu)
    {
        foreach (var role in new[] { TrackRole.Picture, TrackRole.Graphics, TrackRole.Voice, TrackRole.Sync, TrackRole.Ambience, TrackRole.Music })
        {
            var item = new MenuItem { Header = RundownNames.NameOf(role) };
            Themes.Look.SetIcon(item, RundownNames.IconOf(role));
            item.Click += (_, _) => AddTrack(role, null);
            if (role == TrackRole.Voice) menu.Items.Add(new Separator());
            menu.Items.Add(item);
        }
    }
}
