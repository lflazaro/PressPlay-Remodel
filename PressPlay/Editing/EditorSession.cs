using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RenderOptions = PressPlay.Rendering.RenderOptions;
using CommunityToolkit.Mvvm.ComponentModel;
using PressPlay.Audio;
using PressPlay.Common;
using PressPlay.Icons;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Playback;
using PressPlay.Rendering;
using PressPlay.Serialization;
using PressPlay.Undo;

namespace PressPlay.Editing;

public enum NoticeKind { Info, Good, Warning, Error }

/// <summary>Something the user should know but doesn't have to answer.</summary>
public sealed record Notice(string Text, NoticeKind Kind = NoticeKind.Info, string? ActionName = null, Action? Action = null, IconKind Icon = IconKind.None);

/// <summary>
/// The open project and everything that works on it. The rule for changing something: change the model, then
/// call <see cref="Touch"/> while it is still changing (a slider being dragged) or <see cref="Commit"/> once
/// it is done, which makes it a step that can be undone.
/// </summary>
public sealed partial class EditorSession : ObservableObject, IDisposable, IEdits
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _autosave, _typing;
    private readonly AutosaveStore _store = new(AppPaths.Autosave);
    private string? _typingName;
    private bool _isStale, _isRefreshing;
    private int _changes, _autosavedAt;

    public AppSettings Settings { get; }
    public PcmStore Sound { get; } = new();
    public ThumbnailService Thumbnails { get; } = new();
    public ProxyService Proxies { get; } = new();
    public FrameSource Frames { get; }
    public MediaLibrary Library { get; }
    public UndoEngine Undo { get; } = new();

    /// <summary>Plays the story.</summary>
    public PlaybackEngine Programme { get; }

    /// <summary>Plays one file, to choose what to use from it.</summary>
    public PlaybackEngine Source { get; }

    public AutosaveStore Store => _store;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Title))]
    private Project _project = Project.CreateDefault();

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Title))]
    private string? _filePath;

    /// <summary>The file in the source viewer.</summary>
    [ObservableProperty]
    private ProjectClip? _sourceClip;

    [ObservableProperty]
    private TimelineTool _tool;

    /// <summary>Where new material goes if it can be anywhere.</summary>
    [ObservableProperty]
    private Track? _activeTrack;

    /// <summary>The export under way or the last one, until its result has been seen.</summary>
    [ObservableProperty]
    private Export.ExportJob? _export;

    /// <summary>What the viewer says while something is being recorded, such as “REC 0:12”.</summary>
    [ObservableProperty]
    private string? _onAir;

    private RundownSegment? _currentPart;

    /// <summary>Row of the outline that is being written or recorded.</summary>
    public RundownSegment? CurrentPart
    {
        // Undo puts equal objects back, not the same ones.
        get => _currentPart is null || Project.Rundown.Contains(_currentPart) ? _currentPart : _currentPart = Project.Rundown.FirstOrDefault(p => p.Id == _currentPart.Id);
        set
        {
            if (_currentPart == value)
                return;
            _currentPart = value;
            OnPropertyChanged();
        }
    }

    /// <summary>What can be done with the outline.</summary>
    public OutlineEditor Outline => new(Project);

    public TimelineEditor Editor { get; private set; }

    public string Title => FilePath is null ? Project.Name : Path.GetFileNameWithoutExtension(FilePath);
    public bool IsModified => Undo.IsModified;

    /// <summary>Another project was opened.</summary>
    public event Action? Opened;

    /// <summary>The content changed. Comes at most once per refresh of the screen.</summary>
    public event Action? Changed;

    public event Action? SelectionChanged;
    public event Action<Notice>? Notified;

    public EditorSession(AppSettings settings)
    {
        Settings = settings;
        Frames = new FrameSource(FrameSource.DefaultCacheBytes);
        Library = new MediaLibrary(settings, Sound, Thumbnails, Proxies, Frames);
        Programme = new PlaybackEngine(Frames, Sound);
        Source = new PlaybackEngine(Frames, Sound);
        Editor = new TimelineEditor(Project);
        ApplySettings();
        settings.PropertyChanged += (_, _) => ApplySettings();

        Library.Changed += _ => Invalidate();
        Undo.Restored += () =>
        {
            ActiveTrack = Project.Tracks.FirstOrDefault(t => t.Id == ActiveTrack?.Id);
            // The step back may have taken away what was selected.
            if (Primary is not null && Project.TrackOf(Primary) is null)
                Primary = Project.SelectedItems.FirstOrDefault();
            Invalidate();
            SelectionChanged?.Invoke();
        };
        Programme.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlaybackEngine.Position))
                Project.Playhead = Programme.Position;
            // Only one of them sounds at a time.
            if (e.PropertyName == nameof(PlaybackEngine.IsPlaying) && Programme.IsPlaying)
                Source.Pause();
        };
        Source.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlaybackEngine.IsPlaying) && Source.IsPlaying)
                Programme.Pause();
        };

        _typing = new DispatcherTimer(TimeSpan.FromSeconds(0.9), DispatcherPriority.Background, (_, _) => FinishTyping(), _dispatcher);
        _typing.Stop();
        _autosave = new DispatcherTimer(TimeSpan.FromSeconds(Math.Max(5, settings.AutosaveSeconds)), DispatcherPriority.ApplicationIdle, (_, _) => Autosave(), _dispatcher);
        Attach(Project, null, null, isSaved: true);
    }

    private void ApplySettings()
    {
        foreach (var engine in new[] { Programme, Source })
        {
            engine.Quality = Settings.PreviewQuality;
            engine.UseProxies = Settings.UseProxies;
            engine.ScrubWithSound = Settings.ScrubWithSound;
            engine.MonitorVolume = Settings.MonitorVolume;
        }
        if (_autosave is not null)
            _autosave.Interval = TimeSpan.FromSeconds(Math.Max(5, Settings.AutosaveSeconds));
    }

    public void Notify(string text, NoticeKind kind = NoticeKind.Info, string? actionName = null, Action? action = null) =>
        Notified?.Invoke(new Notice(text, kind, actionName, action));

    /// <summary>Puts a text in the clipboard and says so.</summary>
    public void CopyText(string text, string notice)
    {
        if (TextClipboard.Copy(text)) Notify(notice, NoticeKind.Good);
        else Notify(TextClipboard.Busy, NoticeKind.Warning);
    }

    // ── Changing things ─────────────────────────────────────────────────────

    /// <summary>The model has changed: show it. Doesn't make an undo step yet.</summary>
    public void Touch() => Invalidate();

    /// <summary>The change is complete and can be undone as one step.</summary>
    public bool Commit(string name)
    {
        FinishTyping();
        bool changed = Undo.Record(name);
        if (changed)
        {
            _changes++;
            OnPropertyChanged(nameof(IsModified));
        }
        Invalidate();
        return changed;
    }

    /// <summary>For text being typed: one step once there is a pause.</summary>
    public void CommitSoon(string name)
    {
        if (_typingName is not null && _typingName != name)
            FinishTyping();
        _typingName = name;
        _typing.Stop();
        _typing.Start();
        Invalidate();
    }

    public void FinishTyping()
    {
        _typing.Stop();
        if (_typingName is not { } name)
            return;
        _typingName = null;
        if (Undo.Record(name))
        {
            _changes++;
            OnPropertyChanged(nameof(IsModified));
        }
    }

    /// <summary>Commits an operation of the editor and passes on what it had to say.</summary>
    public bool CommitEdit(string name)
    {
        bool changed = Commit(name);
        if (Editor.Remark is { } remark)
            Notify(remark);
        SelectionChanged?.Invoke();
        return changed;
    }

    public void UndoStep()
    {
        FinishTyping();
        Undo.Undo();
        OnPropertyChanged(nameof(IsModified));
        _changes++;
    }

    public void RedoStep()
    {
        FinishTyping();
        Undo.Redo();
        OnPropertyChanged(nameof(IsModified));
        _changes++;
    }

    private void Invalidate()
    {
        _isStale = true;
        if (_isRefreshing)
            return;
        _isRefreshing = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _isRefreshing = false;
            Refresh();
        });
    }

    /// <summary>Shows pending changes now instead of at the next refresh of the screen.</summary>
    public void Refresh()
    {
        if (!_isStale)
            return;
        _isStale = false;
        Library.CountUses();
        Programme.SetTimeline(RenderTimeline.From(Project));
        Changed?.Invoke();
    }

    // ── Selection ───────────────────────────────────────────────────────────

    public IReadOnlyList<TrackItemBase> Selection => Project.SelectedItems.ToList();

    /// <summary>The selected item, or the most important one if there are several.</summary>
    public TrackItemBase? Primary { get; private set; }

    public void Select(TrackItemBase? item, bool add = false, bool withLinked = true)
    {
        var wanted = item is null ? new HashSet<TrackItemBase>() : (withLinked ? Project.WithLinked(item) : new[] { item }).ToHashSet();
        foreach (var other in Project.AllItems)
            other.IsSelected = wanted.Contains(other) || (add && other.IsSelected);
        Primary = item ?? (add ? Primary : null);
        if (item is not null && Project.TrackOf(item) is { } track)
            ActiveTrack = track;
        SelectionChanged?.Invoke();
    }

    public void SelectMany(IEnumerable<TrackItemBase> items, bool add = false)
    {
        var wanted = items.ToHashSet();
        foreach (var other in Project.AllItems)
            other.IsSelected = wanted.Contains(other) || (add && other.IsSelected);
        if (Primary is not { IsSelected: true })
            Primary = Project.SelectedItems.FirstOrDefault();
        SelectionChanged?.Invoke();
    }

    public void Toggle(TrackItemBase item)
    {
        bool isSelected = !item.IsSelected;
        foreach (var linked in Project.WithLinked(item))
            linked.IsSelected = isSelected;
        Primary = isSelected ? item : Project.SelectedItems.FirstOrDefault();
        SelectionChanged?.Invoke();
    }

    partial void OnProjectChanged(Project value) => Primary = null;

    // ── Opening and saving ──────────────────────────────────────────────────

    private void Attach(Project project, string? path, IReadOnlyDictionary<string, byte[]>? posters, bool isSaved)
    {
        _typing.Stop();
        _typingName = null;
        Programme.Pause();
        CloseSource();
        Project = project;
        Editor = new TimelineEditor(project);
        FilePath = path;
        ActiveTrack = project.Tracks.LastOrDefault(t => t.Role == TrackRole.Picture && t.IsVideo);
        Frames.Clear();
        Library.Attach(project, posters);
        Undo.Attach(project, isSaved);
        _changes = _autosavedAt = 0;
        _isStale = true;
        Refresh();
        Programme.Seek(Math.Clamp(project.Playhead, 0, Math.Max(0, project.DurationFrames)));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(IsModified));
        Opened?.Invoke();
        SelectionChanged?.Invoke();
    }

    /// <summary>Starts a project with the station's look and the usual tracks.</summary>
    public void New(Project project)
    {
        DiscardRecovery();
        Attach(project, null, null, isSaved: true);
    }

    public Project CreateDefault()
    {
        var project = Project.CreateDefault(Settings.DefaultFps, Settings.DefaultWidth, Settings.DefaultHeight);
        project.Brand = Settings.Brand.Clone();
        project.Story.Reporter = Settings.Reporter;
        project.Story.WordsPerMinute = Settings.WordsPerMinute;
        return project;
    }

    public LoadedProject Open(string path)
    {
        var loaded = ProjectSerializer.Load(path);
        DiscardRecovery();
        // An old file is saved in the new format under the user's control, never behind their back.
        Attach(loaded.Project, path, loaded.Thumbnails, isSaved: !loaded.IsLegacy);
        RecentProjects.Add(path, Title);
        Settings.LastProjectFolder = Path.GetDirectoryName(path) ?? "";
        return loaded;
    }

    /// <summary>Opens a copy kept by the autosave. It counts as unsaved work of the original file.</summary>
    public void OpenCopy(string copy, string? originalPath, string? name)
    {
        var loaded = ProjectSerializer.Load(copy);
        if (originalPath is not null && Path.GetDirectoryName(originalPath) is { } folder)
            ProjectSerializer.ResolveMedia(loaded.Project, folder);
        if (name is not null)
            loaded.Project.Name = name;
        Attach(loaded.Project, originalPath, loaded.Thumbnails, isSaved: false);
    }

    public void Save(string path)
    {
        FinishTyping();
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        foreach (var clip in Project.Clips)
            clip.RelativePath = Path.GetRelativePath(folder, clip.FilePath);
        Project.Name = Path.GetFileNameWithoutExtension(path);
        ProjectSerializer.Save(Project, path, Library.Posters);
        FilePath = path;
        Undo.MarkSaved();
        _autosavedAt = _changes;
        try
        {
            _store.AddVersion(Project.Id, File.ReadAllBytes(path), Settings.KeptVersions);
            _store.ClearRecovery(Project.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The project itself is safe.
            Log.Warn($"Could not keep a version: {ex.Message}");
        }
        RecentProjects.Add(path, Title);
        Settings.LastProjectFolder = folder;
        OnPropertyChanged(nameof(IsModified));
        OnPropertyChanged(nameof(Title));
    }

    /// <summary>Copies unsaved work to a safe place. The user's file is never touched.</summary>
    private void Autosave()
    {
        if (!Settings.Autosave || !Undo.IsModified || _changes == _autosavedAt || Programme.IsPlaying || Source.IsPlaying)
            return;
        try
        {
            var data = ProjectSerializer.Serialize(Project, Library.Posters);
            var (id, name, path) = (Project.Id, Title, FilePath);
            _autosavedAt = _changes;
            Task.Run(() =>
            {
                try { _store.WriteRecovery(id, name, path, data); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Autosave: {ex.Message}"); }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Autosave failed", ex);
        }
    }

    /// <summary>Writes what isn't saved before the program goes down.</summary>
    public void EmergencySave()
    {
        if (Undo.IsModified)
            _store.WriteRecovery(Project.Id, Title, FilePath, ProjectSerializer.Serialize(Project, Library.Posters));
    }

    /// <summary>The user has decided not to keep the unsaved changes, or there are none.</summary>
    public void DiscardRecovery()
    {
        try { _store.ClearRecovery(Project.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Autosave: {ex.Message}"); }
    }

    // ── Source viewer ───────────────────────────────────────────────────────

    /// <summary>Loads a file in the source viewer.</summary>
    public void OpenSource(ProjectClip clip, double? seconds = null)
    {
        if (clip.Status is not MediaStatus.Ready)
            return;
        SourceClip = clip;
        Source.Pause();
        Source.SetTimeline(TimelineOf(clip));
        Source.Seek(FrameRates.ToFrames(seconds ?? clip.MarkIn ?? 0, Project.Fps));
    }

    /// <summary>A story made of a single file, with the frame rate of the project so positions match.</summary>
    private RenderTimeline TimelineOf(ProjectClip clip)
    {
        var info = clip.Info;
        int width = info.Width > 0 ? info.Width & ~1 : Project.Width, height = info.Height > 0 ? info.Height & ~1 : Project.Height;
        var single = new Project { Fps = Project.Fps, Width = Math.Max(16, width), Height = Math.Max(16, height) };
        single.Clips.Add(clip);
        var item = new TimelineEditor(single).Create(clip, 0, info.IsImage ? 10 : info.Duration, stillSeconds: 10);
        single.AddTrack(item is AudioTrackItem ? TimelineTrackType.Audio : TimelineTrackType.Video, item is AudioTrackItem ? TrackRole.Voice : TrackRole.Picture).Items.Add(item);
        return RenderTimeline.From(single);
    }

    /// <summary>The picture at the position of the story or of the source viewer, from the original files.</summary>
    /// <param name="without">Something of the timeline that shouldn't be in it.</param>
    public async Task<BitmapSource?> GrabAsync(bool source, int maxWidth = 0, TrackItemBase? without = null)
    {
        var engine = source ? Source : Programme;
        if (engine.Timeline is not { } timeline)
            return null;
        if (without is not null)
        {
            var copy = ProjectJson.Clone(Project);
            if (copy.FindItem(without.InstanceId) is { } hidden) hidden.IsEnabled = false;
            timeline = RenderTimeline.From(copy);
        }
        int frame = Math.Clamp(engine.Position, 0, Math.Max(0, timeline.Duration - 1));
        double scale = maxWidth > 0 ? Math.Min(1, (double)maxWidth / timeline.Width) : 1;
        var options = new RenderOptions { Width = Math.Max(2, (int)(timeline.Width * scale) & ~1), Height = Math.Max(2, (int)(timeline.Height * scale) & ~1) };
        try
        {
            return await Task.Run(() =>
            {
                using var frames = new FrameSource(64L << 20, 4);
                using var compositor = new Compositor(frames);
                using var picture = compositor.Render(timeline, frame, options);
                var bitmap = BitmapSource.Create(picture.Width, picture.Height, 96, 96, PixelFormats.Bgr32, null, picture.Pointer, (int)picture.ByteCount, picture.Stride);
                bitmap.Freeze();
                return bitmap;
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Frame grab", ex);
            return null;
        }
    }

    public void CloseSource()
    {
        Source.Pause();
        SourceClip = null;
    }

    public void Dispose()
    {
        _autosave.Stop();
        _typing.Stop();
        Programme.Dispose();
        Source.Dispose();
        Frames.Dispose();
        Sound.Dispose();
        Thumbnails.Dispose();
        Proxies.Dispose();
    }
}
