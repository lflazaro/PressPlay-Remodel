using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using PressPlay.Commands;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Models;
using PressPlay.Timeline;

namespace PressPlay.Views.Panels;

/// <summary>The files of the story.</summary>
public partial class MediaPanel : UserControl
{
    private readonly EditorSession _session;
    private readonly CommandSet _commands;
    private readonly ConcurrentDictionary<string, double> _work = new();
    private ICollectionView? _view;
    private Point _pressed;
    private ProjectClip? _pressedClip;

    public event Action? SelectionChanged;

    public MediaPanel(EditorSession session, CommandSet commands)
    {
        (_session, _commands) = (session, commands);
        InitializeComponent();
        commands.Bind(ImportButton, "import");
        commands.Bind(FolderButton, "import-folder");
        commands.Bind(CameraButton, "record-camera");
        EmptyHint.MouseLeftButtonUp += (_, _) => commands.Run("import");

        SearchBox.TextChanged += (_, _) => ApplyFilter();
        FilterBox.SelectionChanged += (_, _) => ApplyFilter();
        ListToggle.Click += (_, _) => SetList(ListToggle.IsChecked == true);

        ClipList.SelectionChanged += (_, _) => SelectionChanged?.Invoke();
        ClipList.PreviewMouseLeftButtonDown += OnPressed;
        ClipList.PreviewMouseMove += OnMoved;
        ClipList.MouseDoubleClick += (_, e) =>
        {
            if (ClipAt(e.OriginalSource) is { } clip)
                Open(clip);
        };
        ClipList.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (ClipAt(e.OriginalSource) is { } clip && !ClipList.SelectedItems.Contains(clip))
                ClipList.SelectedItem = clip;
        };
        ClipList.ContextMenuOpening += (_, e) =>
        {
            e.Handled = true;
            ShowMenu();
        };
        ClipList.ContextMenu = new ContextMenu();
        ClipList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Selected is { } clip)
                Open(clip);
        };

        session.Opened += Attach;
        session.Library.Changed += _ => UpdateEmpty();
        session.Proxies.Progress += (path, fraction) =>
        {
            if (fraction >= 0.999) _work.TryRemove(path, out _);
            else _work[path] = fraction;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, ShowWork);
        };
        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files)
                return;
            e.Handled = true;
            Import(files);
        };
        Attach();
    }

    public ProjectClip? Selected => ClipList.SelectedItem as ProjectClip;
    public IReadOnlyList<ProjectClip> SelectedClips => ClipList.SelectedItems.Cast<ProjectClip>().OrderBy(c => _session.Project.Clips.IndexOf(c)).ToList();

    public void Select(ProjectClip? clip)
    {
        ClipList.SelectedItem = clip;
        if (clip is not null)
            ClipList.ScrollIntoView(clip);
    }

    /// <summary>Adds files to the project and says what happened.</summary>
    public List<ProjectClip> Import(IEnumerable<string> paths)
    {
        var known = _session.Project.Clips.ToHashSet();
        var clips = _session.Library.Add(paths);
        var added = clips.Where(c => !known.Contains(c)).ToList();
        if (added.Count > 0)
            _session.Commit(added.Count == 1 ? "Import file" : "Import files");
        if (clips.Count == 0)
            _session.Notify("No readable media there.", NoticeKind.Warning);
        else if (added.Count == 0)
            _session.Notify(clips.Count == 1 ? "Already in the project." : "Already in the project.");
        if (clips.Count > 0)
        {
            ClipList.SelectedItems.Clear();
            foreach (var clip in clips.Where(c => _view?.Contains(c) != false))
                ClipList.SelectedItems.Add(clip);
        }
        UpdateEmpty();
        return clips;
    }

    private void Attach()
    {
        _work.Clear();
        _view = new ListCollectionView(_session.Project.Clips);
        _view.CollectionChanged += (_, _) => UpdateEmpty();
        ClipList.ItemsSource = _view;
        ApplyFilter();
        ShowWork();
    }

    // ── Searching ───────────────────────────────────────────────────────────

    private void ApplyFilter()
    {
        if (_view is null)
            return;
        var words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int kind = FilterBox.SelectedIndex;
        _view.Filter = words.Length == 0 && kind <= 0 ? null : o =>
        {
            var c = (ProjectClip)o;
            bool isKind = kind switch
            {
                1 => c.ItemType == TrackItemType.Video,
                2 => c.ItemType == TrackItemType.Audio,
                3 => c.ItemType == TrackItemType.Image,
                4 => c.UseCount == 0,
                5 => c.Rights is not (RightsStatus.Own or RightsStatus.Cleared),
                6 => c.Status is MediaStatus.Offline or MediaStatus.Failed,
                _ => true
            };
            return isKind && words.All(w => new[] { c.FileName, c.Name, c.Speaker, c.SpeakerRole, c.Location, c.Source, c.Notes }.Any(t => t.Contains(w, StringComparison.CurrentCultureIgnoreCase)));
        };
        UpdateEmpty();
    }

    private void UpdateEmpty()
    {
        bool hasClips = _session.Project.Clips.Count > 0, isShowing = _view is { IsEmpty: false };
        EmptyHint.Visibility = isShowing ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitle.Text = hasClips ? "Nothing matches" : "Drop files here";
        EmptyText.Text = hasClips ? "Try other words" : "Video, sound, pictures or folders";
        EmptyHint.IsHitTestVisible = !hasClips;
    }

    private void SetList(bool isList)
    {
        ClipList.ItemTemplate = (DataTemplate)FindResource(isList ? "RowTemplate" : "TileTemplate");
        ClipList.ItemsPanel = (ItemsPanelTemplate)FindResource(isList ? "RowPanel" : "TilePanel");
    }

    private void ShowWork()
    {
        var work = _work.Where(w => _session.Project.Clips.Any(c => c.FilePath == w.Key && c.ProxyPath is null)).ToList();
        WorkBar.Visibility = work.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (work.Count == 0)
            return;
        WorkText.Text = work.Count == 1 ? $"Proxy: {Path.GetFileName(work[0].Key)}" : $"Proxies: {work.Count} files";
        WorkBar.ToolTip = "Exports use the original";
        WorkProgress.Value = work.Average(w => w.Value);
    }

    // ── Mouse and menu ──────────────────────────────────────────────────────

    private static ProjectClip? ClipAt(object source) => Ui.ParentOf<ListBoxItem>(source as DependencyObject)?.DataContext as ProjectClip;

    private void OnPressed(object sender, MouseButtonEventArgs e)
    {
        _pressed = e.GetPosition(this);
        _pressedClip = ClipAt(e.OriginalSource);
        // Keep the whole selection when a drag starts on one of them.
        if (_pressedClip is not null && ClipList.SelectedItems.Count > 1 && ClipList.SelectedItems.Contains(_pressedClip) && Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1)
            e.Handled = true;
    }

    private void OnMoved(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressedClip is null || (e.GetPosition(this) - _pressed).Length < 5)
            return;
        if (!ClipList.SelectedItems.Contains(_pressedClip))
            ClipList.SelectedItem = _pressedClip;
        var clips = SelectedClips.Where(c => c.Status == MediaStatus.Ready).ToList();
        _pressedClip = null;
        if (clips.Count > 0)
            DragDrop.DoDragDrop(ClipList, new MediaDrag(clips, clips.Count == 1 ? clips[0].MarkIn : null, clips.Count == 1 ? clips[0].MarkOut : null).ToData(), DragDropEffects.Copy);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        // A click without a drag on a selection of several leaves only that one.
        if (_pressedClip is not null && ClipList.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None && (e.GetPosition(this) - _pressed).Length < 5)
            ClipList.SelectedItem = _pressedClip;
        _pressedClip = null;
    }

    private void Open(ProjectClip clip)
    {
        if (clip.Status is MediaStatus.Offline)
            _commands.Run("clip-relink");
        else
            _session.OpenSource(clip);
    }

    private void ShowMenu()
    {
        var menu = Selected is null
            ? _commands.ContextMenu("import", "import-folder", "record-camera")
            : _commands.ContextMenu("clip-open", "append", "insert", "overwrite", "-", "clip-verify", "clip-proxy", "clip-poster", "-", "clip-relink", "clip-reveal", "clip-uses", "-", "clip-remove");
        menu.IsOpen = true;
    }
}
