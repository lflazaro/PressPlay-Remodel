using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PressPlay.Captions;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Export;
using PressPlay.Icons;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Serialization;
using PressPlay.Themes;
using PressPlay.Views.Dialogs;
using PressPlay.Views.Panels;

namespace PressPlay.Views;

/// <summary>Projects, files, windows and everything that isn't cutting.</summary>
public partial class MainWindow
{
    internal const string Website = "https://teamvariousartists.com/";
    private const string ProjectFilter = "PressPlay project (*.ppproj)|*.ppproj|All files|*.*";

    /// <summary>Set while the open project comes from a version whose files this one doesn't write any more.</summary>
    private string? _oldFormatPath;

    // ── Opening and saving ──────────────────────────────────────────────────

    /// <summary>Asks about unsaved changes. True if it is fine to go on.</summary>
    private bool CanLeaveProject()
    {
        _session.FinishTyping();
        if (!_session.IsModified)
            return true;
        return Dialogs.Dialogs.Ask(this, $"Save the changes to “{_session.Title}”?", "Unsaved changes will be lost.", IconKind.Save, "Save", "Don't save", "Cancel") switch
        {
            0 => Save(),
            1 => true,
            _ => false
        };
    }

    private void NewProject()
    {
        if (!CanLeaveProject())
            return;
        var dialog = new NewProjectDialog(_session) { Owner = this };
        dialog.ShowDialog();
        if (dialog.OpenPath is { } path)
            OpenFile(path);
        else if (dialog.Result is { } project)
        {
            _oldFormatPath = null;
            _session.New(project);
            ShowPanel(project.Rundown.Count > 0 ? "outline" : "media");
        }
    }

    /// <summary>First thing seen: start something new or go on with what there was.</summary>
    internal void Welcome()
    {
        NewProject();
        _settings.HasSeenWelcome = true;
    }

    private void OpenProject()
    {
        if (!CanLeaveProject())
            return;
        var dialog = new OpenFileDialog { Filter = ProjectFilter, Title = "Open project" };
        if (Directory.Exists(_settings.LastProjectFolder))
            dialog.InitialDirectory = _settings.LastProjectFolder;
        if (dialog.ShowDialog(this) == true)
            OpenFile(dialog.FileName);
    }

    private void OpenRecent(string path)
    {
        if (!File.Exists(path))
        {
            if (Dialogs.Dialogs.Ask(this, "Project not found", path, IconKind.Warning, "Remove from list", "Cancel") == 0)
                RecentProjects.Remove(path);
            return;
        }
        if (CanLeaveProject())
            OpenFile(path);
    }

    internal void OpenFile(string path)
    {
        LoadedProject loaded;
        try
        {
            loaded = _session.Open(path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error($"Opening {path}", ex);
            Dialogs.Dialogs.Tell(this, "Can't open the project", $"{ex.Message}\n\n{path}\n\nTry File, Version history.", IconKind.Error);
            return;
        }
        _oldFormatPath = loaded.IsLegacy ? path : null;
        if (loaded.IsLegacy)
            _session.Notify("Converted from an earlier PressPlay. The original will be kept.");
        foreach (var warning in loaded.Warnings.Take(2))
            _session.Notify(warning, NoticeKind.Warning);
        int missing = Project.Clips.Count(c => c.IsOffline);
        if (missing > 0)
            _session.Notify(missing == 1 ? "1 file is missing." : $"{missing} files are missing.", NoticeKind.Warning, "Relink…", () =>
            {
                ShowPanel("media");
                _media.Select(Project.Clips.First(c => c.IsOffline));
                RelinkClip();
            });
    }

    private bool Save() => _session.FilePath is { } path ? SaveTo(path) : SaveAs();

    private bool SaveAs()
    {
        var dialog = new SaveFileDialog { Filter = ProjectFilter, Title = "Save project", FileName = SafeName(_session.Title) + ProjectSerializer.Extension, DefaultExt = ProjectSerializer.Extension };
        if (_session.FilePath is { } current) dialog.InitialDirectory = Path.GetDirectoryName(current);
        else if (Directory.Exists(_settings.LastProjectFolder)) dialog.InitialDirectory = _settings.LastProjectFolder;
        return dialog.ShowDialog(this) == true && SaveTo(dialog.FileName);
    }

    private bool SaveTo(string path)
    {
        try
        {
            if (string.Equals(_oldFormatPath, path, StringComparison.OrdinalIgnoreCase))
            {
                var original = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + " (original)" + Path.GetExtension(path));
                if (!File.Exists(original))
                    File.Copy(path, original);
            }
            _session.Save(path);
            _oldFormatPath = null;
            UpdateTitle();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error($"Saving {path}", ex);
            Dialogs.Dialogs.Tell(this, "Can't save the project", $"{ex.Message}\n\nTry another folder with Save as.", IconKind.Error);
            return false;
        }
    }

    internal static string SafeName(string name)
    {
        var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)).Trim(' ', '.');
        return safe.Length == 0 ? "Untitled" : safe;
    }

    /// <summary>Work that was left unsaved when the program closed unexpectedly.</summary>
    internal bool OfferRecovery()
    {
        var found = _session.Store.FindRecoverable();
        if (found.Count == 0)
            return false;
        var latest = found.OrderByDescending(r => r.SavedAt).First();
        int answer = Dialogs.Dialogs.Ask(this, $"Recover “{latest.Name}”?", $"Autosaved copy from {latest.SavedAt.ToLocalTime():g}.", IconKind.History, "Recover", "Discard", "Later");
        if (answer == 1)
        {
            _session.Store.ClearRecovery(latest.ProjectId);
            return false;
        }
        if (answer != 0)
            return false;
        try
        {
            _session.OpenCopy(latest.File, latest.OriginalPath, latest.Name);
            _session.Notify("Recovered. Save to keep it.", NoticeKind.Good, "Save", () => Save());
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Recovery", ex);
            _session.Notify("The copy can't be read.", NoticeKind.Error);
            return false;
        }
    }

    private void ShowVersions()
    {
        var dialog = new VersionsDialog(_session) { Owner = this };
        dialog.ShowDialog();
        if (dialog.Chosen is not { } version || !CanLeaveProject())
            return;
        try
        {
            var path = _session.FilePath;
            _session.OpenCopy(version.File, path, null);
            _session.Notify($"Version from {version.SavedAt.ToLocalTime():g}. Save to keep it.", NoticeKind.Info, "Save", () => Save());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Earlier version", ex);
            _session.Notify($"Can't open that version: {ex.Message}", NoticeKind.Error);
        }
    }

    private void PackageProject() => new PackageDialog(_session) { Owner = this }.ShowDialog();
    private void ShowProjectSettings() => new ProjectSettingsDialog(_session) { Owner = this }.ShowDialog();
    private void ShowPreferences() => new PreferencesDialog(_session) { Owner = this }.ShowDialog();
    private void ShowShortcuts() => new ShortcutsDialog(_commands) { Owner = this }.ShowDialog();
    private void ShowAbout() => new AboutDialog { Owner = this }.ShowDialog();

    // ── Media ───────────────────────────────────────────────────────────────

    private void ImportFiles()
    {
        var dialog = new OpenFileDialog { Filter = FileFormats.DialogFilter, Multiselect = true, Title = "Import files" };
        if (Directory.Exists(_settings.LastMediaFolder))
            dialog.InitialDirectory = _settings.LastMediaFolder;
        if (dialog.ShowDialog(this) != true)
            return;
        _settings.LastMediaFolder = Path.GetDirectoryName(dialog.FileNames[0]) ?? "";
        ShowPanel("media");
        _media.Import(dialog.FileNames);
    }

    private void ImportFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Import folder" };
        if (Directory.Exists(_settings.LastMediaFolder))
            dialog.InitialDirectory = _settings.LastMediaFolder;
        if (dialog.ShowDialog(this) != true)
            return;
        _settings.LastMediaFolder = dialog.FolderName;
        ShowPanel("media");
        _media.Import(new[] { dialog.FolderName });
    }

    private void DropFiles(string[] files)
    {
        if (files.Length == 1 && files[0].EndsWith(ProjectSerializer.Extension, StringComparison.OrdinalIgnoreCase))
        {
            if (CanLeaveProject()) OpenFile(files[0]);
            return;
        }
        var subtitles = files.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".srt" or ".vtt").ToList();
        if (subtitles.Count > 0)
        {
            ShowPanel("captions");
            PanelOf<CaptionsPanel>()?.Import(subtitles[0]);
            files = files.Except(subtitles).ToArray();
            if (files.Length == 0) return;
        }
        ShowPanel("media");
        _media.Import(files);
    }

    private bool _hasSuggestedFormat;

    /// <summary>Offers to make the project like its first clip, which is what most people expect to happen.</summary>
    private void SuggestFormat(ProjectClip clip)
    {
        var info = clip.Info;
        if (_hasSuggestedFormat || Project.AllItems.Any() || !info.HasVideo || info.IsImage || info.Width <= 0)
            return;
        double fps = FrameRates.Common.MinBy(f => Math.Abs(f - info.Fps));
        if (Math.Abs(fps - info.Fps) > 0.5) fps = Project.Fps;
        bool isVertical = info.Height > info.Width, isOther = isVertical != Project.Height > Project.Width || Math.Abs(fps - Project.Fps) > 0.01;
        if (!isOther)
            return;
        _hasSuggestedFormat = true;
        var (width, height) = isVertical ? (1080, 1920) : (1920, 1080);
        _session.Notify($"This file is {(isVertical ? "vertical" : "horizontal")}, at {FrameRates.ToLabel(info.Fps)}, and the project is {Project.Width}×{Project.Height} at {FrameRates.ToLabel(Project.Fps)}.", NoticeKind.Info, $"Use {width}×{height}, {FrameRates.ToLabel(fps)}", () =>
        {
            ProjectFormat.Change(Project, fps, width, height);
            _session.Commit("Format of the project");
        });
    }

    private void RelinkClip()
    {
        if (_media.Selected is not { } clip)
            return;
        var dialog = new OpenFileDialog { Filter = FileFormats.DialogFilter, Title = $"Where is {clip.FileName}?", FileName = clip.FileName };
        var folder = Path.GetDirectoryName(clip.FilePath);
        if (Directory.Exists(folder)) dialog.InitialDirectory = folder;
        if (dialog.ShowDialog(this) != true)
            return;
        int found = _session.Library.Relink(clip, dialog.FileName);
        _session.Commit("Find file");
        if (found > 1)
            _session.Notify($"{found} files found in that folder.", NoticeKind.Good);
    }

    private void RevealClip()
    {
        if (_media.Selected is { } clip)
            Reveal(clip.FilePath);
    }

    internal static void Reveal(string path)
    {
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", path } });
        else if (Path.GetDirectoryName(path) is { } folder && Directory.Exists(folder))
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { folder } });
    }

    private static void OpenWeb(string address) => Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });

    private void RemoveClips()
    {
        var clips = _media.SelectedClips;
        int uses = clips.Sum(c => c.UseCount);
        if (uses > 0 && Dialogs.Dialogs.Ask(this, clips.Count == 1 ? $"Remove “{clips[0].DisplayName}”?" : $"Remove {clips.Count} files?", $"The story uses {(clips.Count == 1 ? "it" : "them")} {(uses == 1 ? "once" : $"{uses} times")}, and those clips will be removed too. Nothing is deleted from the disk.", IconKind.Warning, "Remove", "Cancel") != 0)
            return;
        if (_session.SourceClip is { } open && clips.Contains(open))
            _session.CloseSource();
        foreach (var clip in clips)
            _session.Library.Remove(clip);
        _session.Select(null);
        _session.Commit(clips.Count == 1 ? "Remove file" : "Remove files");
    }

    private void VerifyClip()
    {
        if (_media.Selected is { } clip)
            new VerifyDialog(_session, clip) { Owner = this }.ShowDialog();
    }

    private async void SetPoster()
    {
        if (_media.Selected is not { } clip || await _session.GrabAsync(source: true, 480) is not { } picture)
            return;
        await _session.Library.SetPosterAsync(clip, picture);
        _session.Notify("Done.", NoticeKind.Good);
    }

    private async void GrabFrame()
    {
        bool isSource = _viewer.IsSourceActive;
        var name = isSource ? Path.GetFileNameWithoutExtension(_session.SourceClip!.FileName) : _session.Title;
        var time = TimeCode.Format(_viewer.Active.Position, Project.Fps).Replace(':', '-').Replace(';', '-');
        var dialog = new SaveFileDialog { Filter = "JPEG (*.jpg)|*.jpg|PNG (*.png)|*.png", FileName = $"{SafeName(name)} {time}", DefaultExt = ".jpg", Title = "Save frame" };
        if (Directory.Exists(_settings.LastExportFolder)) dialog.InitialDirectory = _settings.LastExportFolder;
        if (dialog.ShowDialog(this) != true)
            return;
        if (await _session.GrabAsync(isSource) is not { } picture)
        {
            _session.Notify("The frame couldn't be saved.", NoticeKind.Error);
            return;
        }
        BitmapEncoder encoder = Path.GetExtension(dialog.FileName).Equals(".png", StringComparison.OrdinalIgnoreCase) ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 94 };
        encoder.Frames.Add(BitmapFrame.Create(picture));
        await using (var file = File.Create(dialog.FileName))
            encoder.Save(file);
        _session.Notify($"Saved, {picture.PixelWidth}×{picture.PixelHeight}.", NoticeKind.Good, "Show in folder", () => Reveal(dialog.FileName));
    }

    // ── Journalism ──────────────────────────────────────────────────────────

    private void RecordCamera()
    {
        var dialog = new CameraDialog(_session) { Owner = this };
        dialog.ShowDialog();
        if (dialog.Recordings.Count > 0)
        {
            ShowPanel("media");
            _media.Import(dialog.Recordings);
        }
    }

    private void StartVoiceOver()
    {
        _viewer.ShowStory();
        ShowPanel("voice");
        PanelOf<VoicePanel>()?.ToggleRecording();
    }

    private void AddNameGraphic()
    {
        // Whoever is on screen, if the file says so.
        var clip = Project.Tracks.Where(t => t is { IsVideo: true, IsHidden: false }).Select(t => Project.ClipOf(t.ItemAt(Playhead))).FirstOrDefault(c => c is { Speaker.Length: > 0 });
        AddGraphic(GraphicFactory.Create(GraphicKind.LowerThird, Project, _settings, clip));
        if (clip is null)
            _inspector.FocusText();
    }

    /// <summary>Where the last graphic was put, and where the playhead was left to see it.</summary>
    private (int From, int Seen) _lastGraphic = (0, -1);

    internal void AddGraphic(GraphicTrackItem item)
    {
        _viewer.ShowStory();
        // One graphic after another, without moving: they begin together.
        int from = Playhead == _lastGraphic.Seen ? _lastGraphic.From : Playhead;
        var track = _session.Editor.FreeTrack(TimelineTrackType.Video, TrackRole.Graphics, from, from + item.Length);
        _session.Editor.Overwrite(track, from, item);
        _session.CommitEdit("Add graphic");
        _session.Select(item);
        if (_session.Programme.IsPlaying)
            return;
        // Its first frame is still empty; past the entrance it can be seen.
        int seen = item.Animation == GraphicAnimation.None ? from : Math.Min(item.EndPosition - 1, from + FrameRates.ToFramesCeiling(Rendering.GraphicsRenderer.AnimationSeconds, Project.Fps));
        _session.Programme.Seek(seen);
        _lastGraphic = (from, seen);
    }

    private void AddCredits()
    {
        int count = AutoGraphics.AddCredits(_session.Editor, _settings);
        _session.CommitEdit("Picture credits");
        _session.Notify(count == 0 ? "No credits missing." : $"{count} {(count == 1 ? "credit" : "credits")} added.", count == 0 ? NoticeKind.Info : NoticeKind.Good);
    }

    private void ShowTeleprompter()
    {
        _session.Programme.Pause();
        new TeleprompterWindow(_session) { Owner = this }.Show();
    }

    private Outline.OutlineWindow? _outline;

    /// <summary>Opens the outline in its own window, or brings it to the front.</summary>
    internal Outline.OutlineWindow ShowOutline()
    {
        if (_outline is null)
        {
            _outline = new Outline.OutlineWindow(_session, _commands) { Owner = this };
            _outline.Closed += (_, _) => _outline = null;
            _outline.GoRequested += frame =>
            {
                _commands.Run("stop");
                _session.Programme.Seek(Math.Clamp(frame, 0, Math.Max(0, Project.DurationFrames - 1)));
                _viewer.ShowStory();
                _timeline.Viewport.Show(frame);
            };
            _outline.Show();
        }
        if (_outline.WindowState == WindowState.Minimized) _outline.WindowState = WindowState.Normal;
        _outline.Activate();
        return _outline;
    }

    private void ExportOutline(bool isPdf)
    {
        var dialog = new SaveFileDialog { Filter = isPdf ? "PDF (*.pdf)|*.pdf" : "Excel (*.xlsx)|*.xlsx", FileName = $"{SafeName(_session.Title)} - Outline", DefaultExt = isPdf ? ".pdf" : ".xlsx", Title = "Export outline" };
        if (_session.FilePath is { } path) dialog.InitialDirectory = Path.GetDirectoryName(path);
        if (dialog.ShowDialog(this) != true)
            return;
        if (isPdf) OutlineExport.ToPdf(Project, dialog.FileName, _settings.OutlineClock);
        else OutlineExport.ToExcel(Project, dialog.FileName, _settings.OutlineClock);
        _session.Notify("Outline exported.", NoticeKind.Good, "Open", () => Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true }));
    }

    /// <summary>Double click on a graphic or a caption: its words, or the title editor for a free design.</summary>
    private void EditSelected()
    {
        if (_session.Primary is GraphicTrackItem { Kind: GraphicKind.Design } design) EditTitle(design);
        else _inspector.FocusText();
    }

    /// <summary>Opens the title editor with a design of the timeline, or with a new one that goes at the playhead.</summary>
    private void EditTitle(GraphicTrackItem? existing)
    {
        _session.Programme.Pause();
        var editor = new TitleEditor(_session, existing?.Design) { Owner = this };
        _ = ShowBehind(editor, existing);
        editor.ShowDialog();
        if (editor.Result is not { } design)
            return;
        if (existing is null)
        {
            AddGraphic(new GraphicTrackItem { Kind = GraphicKind.Design, Design = design, Animation = GraphicAnimation.Fade, Length = Math.Max(1, FrameRates.ToFrames(_settings.GraphicSeconds, Project.Fps)) });
            return;
        }
        // An undo may have put another object in its place.
        if (Project.FindItem(existing.InstanceId) is GraphicTrackItem item)
        {
            item.Design = design;
            _session.CommitEdit("Edit design");
        }
    }

    private async Task ShowBehind(TitleEditor editor, GraphicTrackItem? without)
    {
        if (await _session.GrabAsync(source: false, 1920, without) is { } picture) editor.Backdrop = picture;
    }

    private void ShowFullscreen()
    {
        _viewer.ShowStory();
        var window = new FullscreenWindow(_session, _commands) { Owner = this, Target = Screens.Other(this) };
        // Both views share the engine, which makes the pictures for the size of the last one.
        window.Closed += (_, _) => _viewer.Refit();
        window.Show();
    }

    // ── Panels ──────────────────────────────────────────────────────────────

    private void AddPanels()
    {
        AddPanel("media", "Media", IconKind.Media, "Files of the story", () => _media);
        AddPanel("outline", "Outline", IconKind.Outline, "Step outline: rows, text and times", () => new OutlinePanel(_session, _commands));
        AddPanel("graphics", "Graphics", IconKind.Graphics, "Names, headlines and credits", () => new GraphicsPanel(_session, _commands, AddGraphic));
        AddPanel("captions", "Captions", IconKind.Captions, "Subtitles", () => new CaptionsPanel(_session, _commands));
        AddPanel("voice", "Voice", IconKind.Voice, "Voice-over and mix", () => new VoicePanel(_session, _commands));
        AddPanel("looks", "Looks", IconKind.Looks, "Transitions, colour, chroma key, masks", () => new LooksPanel(_session, _commands));
        AddPanel("markers", "Markers", IconKind.Marker, "Notes and facts to verify", () => new MarkersPanel(_session, _commands));
        AddPanel("preflight", "Check", IconKind.Preflight, "Rights, credits, names, gaps", () => new PreflightPanel(_session, _commands));
    }

    private void ConnectPanels()
    {
        _timeline.Ruler.MarkerRequested += OpenMarker;
        _timeline.Ruler.SegmentRequested += segment =>
        {
            ShowPanel("outline");
            PanelOf<OutlinePanel>()?.Edit(segment);
        };
        _session.Changed += () =>
        {
            int open = Project.Markers.Count(m => m is { Kind: MarkerKind.FactCheck, IsResolved: false });
            SetBadge("markers", open > 0 ? open.ToString() : "", Palette.Warn);
        };
        FFmpeg.Changed += () => Dispatcher.BeginInvoke(_commands.RefreshButtons);
    }

    // ── ffmpeg ──────────────────────────────────────────────────────────────

    /// <summary>Without ffmpeg only editing with what is already known works, so it is asked for at once.</summary>
    internal void AskForFFmpeg()
    {
        int answer = Dialogs.Dialogs.Ask(this, "PressPlay needs FFmpeg", "It reads and writes the media. Download it (free) and choose its folder.", IconKind.Warning, "Choose folder…", "Download page", "Not now");
        if (answer == 1)
        {
            OpenWeb(FFmpeg.DownloadPage);
            answer = 0;
        }
        if (answer != 0)
            return;
        var dialog = new OpenFolderDialog { Title = "Folder with ffmpeg.exe and ffprobe.exe" };
        if (dialog.ShowDialog(this) != true)
            return;
        if (!FFmpeg.TryUse(dialog.FolderName))
        {
            Dialogs.Dialogs.Tell(this, "FFmpeg not found", "Choose the folder with ffmpeg.exe and ffprobe.exe.", IconKind.Warning);
            return;
        }
        _settings.FfmpegFolder = dialog.FolderName;
        _settings.Save();
        _session.Notify("FFmpeg is ready.", NoticeKind.Good);
        _ = _session.Library.CheckAsync();
    }
}
