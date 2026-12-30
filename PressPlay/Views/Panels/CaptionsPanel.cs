using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using PressPlay.Captions;
using PressPlay.Commands;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Playback;
using PressPlay.Themes;
using Track = PressPlay.Models.Track;

namespace PressPlay.Views.Panels;

/// <summary>Captions: written by hand, taken from the script or from a file.</summary>
public sealed class CaptionsPanel : PanelBase
{
    private readonly ObservableCollection<CaptionTrackItem> _items = new();
    private readonly ListBox _list = new() { Margin = new Thickness(6, 0, 2, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch, Focusable = false };
    private readonly StackPanel _empty;
    private readonly TextBlock _count = Remark("");
    private bool _isFollowing;

    internal new double Fps => base.Fps;

    public CaptionsPanel(EditorSession session, CommandSet commands) : base(session, commands, "Captions")
    {
        Actions.Children.Add(Ui.Button(null, () => ShowMenu((UIElement)Actions.Children[0]), IconKind.More, "Tool", "More"));
        var add = Ui.Button("Add here", AddHere, IconKind.Plus, tip: "At the playhead");
        var script = Ui.Button("From the script", FromScript, IconKind.Outline, tip: "Syncs the outline's script to the voice");
        Top(Ui.Row(add, script), _count);

        _list.ItemTemplate = new DataTemplate(typeof(CaptionTrackItem)) { VisualTree = new FrameworkElementFactory(typeof(CaptionRow)) };
        _list.ItemsSource = _items;
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetCanContentScroll(_list, true);
        AutomationProperties.SetName(_list, "Captions");
        _empty = Empty(IconKind.Captions, "No captions yet", "Sync them from the script, import an SRT or write them here.");
        Scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Scroll.Content = new Grid { Children = { _list, _empty } };

        CaptionStyle Style() => Project.CaptionStyle;
        Below.Children.Add(Section("Look", false,
                Rows.Switch("Show in viewer", () => Style().IsVisible, v => Style().IsVisible = v, "Captions in the picture"),
                Rows.Segments("", new[] { (CaptionBackground.Box, "Box", IconKind.None, "Dark box"), (CaptionBackground.Outline, "Outline", IconKind.None, "Dark outline"), (CaptionBackground.Shadow, "Shadow", IconKind.None, "Soft shadow") }, () => Style().Background, v => Style().Background = v, "Background of the captions"),
                Rows.Number(new NumberRow("Size", () => Style().Size, v => Style().Size = v, 2.5, 10, 5) { Step = "Size of the captions", Decimals = 1, Nudge = 0.1, Suffix = " %" }),
                Rows.Number(new NumberRow("Height", () => Style().BottomMargin, v => Style().BottomMargin = v, 2, 60, 9) { Step = "Height of the captions", Suffix = " %", Tip = "From the bottom edge" }),
                Rows.Switch("Bold", () => Style().IsBold, v => Style().IsBold = v, "Bold captions"),
                Rows.Colour("Text", () => Style().TextColor, v => Style().TextColor = v ?? Colors.White, () => Colors.White, "white", new[] { Colors.White, Color.FromRgb(0xFF, 0xE8, 0x4D), Color.FromRgb(0x7F, 0xE8, 0xFF) })));

        session.Programme.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlaybackEngine.Position) && IsVisible) FollowPlayhead();
            if (e.PropertyName == nameof(PlaybackEngine.IsPlaying) && !session.Programme.IsPlaying) StopListening();
        };
    }

    private IEnumerable<CaptionTrackItem> Captions => Project.Tracks.Where(t => t.Type == TimelineTrackType.Caption).SelectMany(t => t.Items).OfType<CaptionTrackItem>().OrderBy(c => c.Position);
    private Track Track => Project.Tracks.FirstOrDefault(t => t.Type == TimelineTrackType.Caption) ?? Project.AddTrack(TimelineTrackType.Caption, TrackRole.Captions);

    protected override void Update()
    {
        Rows.Refresh();
        var now = Captions.ToList();
        // Only what is different, so that the list stays where it is.
        for (int i = 0; i < now.Count; i++)
        {
            if (i < _items.Count && _items[i] == now[i])
                continue;
            if (i < _items.Count && !now.Contains(_items[i]))
                _items.RemoveAt(i--);
            else
            {
                int at = _items.IndexOf(now[i]);
                if (at >= 0) _items.Move(at, i);
                else _items.Insert(i, now[i]);
            }
        }
        while (_items.Count > now.Count)
            _items.RemoveAt(_items.Count - 1);
        _empty.Visibility = now.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int hard = now.Count(c => CaptionRules.Describe(c.Text, FrameRates.ToSeconds(c.Length, Fps)).IsProblem);
        _count.Text = now.Count == 0 ? "" : (now.Count == 1 ? "1 caption" : $"{now.Count} captions") + (hard == 0 ? ", all easy to read" : $", {hard} too fast");
        _count.Visibility = now.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FollowPlayhead();
    }

    private void FollowPlayhead()
    {
        int at = Session.Programme.Position;
        var now = _items.FirstOrDefault(c => c.Contains(at));
        if (_list.SelectedItem == now)
            return;
        _list.SelectedItem = now;
        if (now is not null && !_list.IsKeyboardFocusWithin && !_isFollowing)
            _list.ScrollIntoView(now);
    }

    // ── What the rows ask for ───────────────────────────────────────────────

    internal void GoToCaption(CaptionTrackItem item)
    {
        GoTo(item.Position);
        Session.Select(item);
    }

    internal void Started(CaptionTrackItem item)
    {
        if (!item.Contains(Session.Programme.Position) && !Session.Programme.IsPlaying)
            Session.Programme.Seek(item.Position);
    }

    internal void Typed() => Session.CommitSoon("Caption");

    internal void Stopped() => Session.FinishTyping();

    private (int?, int?, bool)? _loopBefore;

    /// <summary>Plays one caption again and again, to write while listening. The second time it stops.</summary>
    internal void Listen(CaptionTrackItem item)
    {
        var programme = Session.Programme;
        if (programme.IsPlaying)
        {
            programme.Pause();
            return;
        }
        _loopBefore = (programme.LoopStart, programme.LoopEnd, programme.IsLooping);
        (programme.LoopStart, programme.LoopEnd, programme.IsLooping) = (item.Position, item.EndPosition, true);
        programme.Seek(item.Position);
        programme.Play(1);
    }

    private void StopListening()
    {
        if (_loopBefore is not { } before)
            return;
        (Session.Programme.LoopStart, Session.Programme.LoopEnd, Session.Programme.IsLooping) = before;
        _loopBefore = null;
    }

    internal void Remove(CaptionTrackItem item)
    {
        Project.TrackOf(item)?.Items.Remove(item);
        Session.CommitEdit("Remove caption");
    }

    /// <summary>Cuts a caption in two at a place of its text, and its time in the same proportion.</summary>
    internal void Split(CaptionTrackItem item, int at)
    {
        string before = item.Text[..Math.Clamp(at, 0, item.Text.Length)].Trim(), after = item.Text[Math.Clamp(at, 0, item.Text.Length)..].Trim();
        if (before.Length == 0 || after.Length == 0 || Project.TrackOf(item) is not { } track || item.Length < 4)
            return;
        int length = Math.Clamp((int)Math.Round((double)before.Length / (before.Length + after.Length) * item.Length), 2, item.Length - 2);
        var second = new CaptionTrackItem { Text = CaptionRules.Balance(after), Position = item.Position + length, Length = item.Length - length };
        (item.Text, item.Length) = (CaptionRules.Balance(before), length);
        track.Items.Add(second);
        Session.CommitEdit("Split caption");
        FocusRow(second);
    }

    internal void JoinWithPrevious(CaptionTrackItem item)
    {
        int index = _items.IndexOf(item);
        if (index <= 0 || Project.TrackOf(item) is not { } track)
            return;
        var previous = _items[index - 1];
        previous.Text = CaptionRules.Balance($"{previous.Text} {item.Text}");
        previous.Length = item.EndPosition - previous.Position;
        track.Items.Remove(item);
        Session.CommitEdit("Join captions");
        FocusRow(previous);
    }

    internal void FocusNext(CaptionTrackItem item, int by)
    {
        int index = _items.IndexOf(item) + by;
        if (index >= 0 && index < _items.Count) FocusRow(_items[index]);
    }

    private void FocusRow(CaptionTrackItem item)
    {
        UpdateNow();
        _isFollowing = true;
        _list.ScrollIntoView(item);
        _list.UpdateLayout();
        _isFollowing = false;
        if (_list.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container && Find(container) is { } row)
            row.FocusText();

        static CaptionRow? Find(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if ((child as CaptionRow ?? Find(child)) is { } found)
                    return found;
            }
            return null;
        }
    }

    // ── New captions ────────────────────────────────────────────────────────

    private void AddHere()
    {
        int at = Session.Programme.Position, length = FrameRates.ToFrames(2.5, Fps);
        if (_items.FirstOrDefault(c => c.Contains(at)) is { } here)
            at = here.EndPosition;
        if (_items.FirstOrDefault(c => c.Position >= at) is { } next)
            length = Math.Min(length, next.Position - at);
        if (length < 2)
        {
            Session.Notify("No room between those captions.");
            return;
        }
        var item = new CaptionTrackItem { Position = at, Length = length };
        Track.Items.Add(item);
        Session.CommitEdit("Add caption");
        FocusRow(item);
    }

    private sealed record Job(string Text, int From, int To, IReadOnlyList<MediaTrackItem>? Items);

    private async void FromScript()
    {
        Session.FinishTyping();
        var jobs = new List<Job>();
        var chosen = Session.Selection.OfType<MediaTrackItem>().Where(i => Project.ClipOf(i)?.Info.HasAudio == true).OrderBy(i => i.Position).ToList();
        if (chosen.Count > 0)
        {
            // What is said in those clips. The rundown may already have it.
            int from = chosen[0].Position, to = chosen.Max(i => i.EndPosition);
            var known = string.Join("\n\n", Project.Rundown.Where(p => p.IsPlaced && !p.IsFloated && p.Script.Length > 0 && p.StartFrame < to && p.EndFrame > from).Select(p => p.Script));
            if (AskScript(known, chosen.Count == 1 ? $"Script for “{chosen[0].DisplayName}”" : "Script for those clips") is not { Length: > 0 } text)
                return;
            jobs.Add(new Job(text, from, to, chosen));
        }
        else
        {
            jobs.AddRange(Project.Rundown.Where(p => p.IsPlaced && !p.IsFloated && p.Script.Trim().Length > 0 && p.Kind != SegmentKind.Graphic).Select(p => new Job(p.Script, p.StartFrame!.Value, p.EndFrame!.Value, null)));
            if (jobs.Count == 0)
            {
                if (Project.DurationFrames == 0)
                {
                    Session.Notify("Place the voice on the timeline first.");
                    return;
                }
                var known = string.Join("\n\n", Project.Rundown.Where(p => RundownTimes.IsCounted(p) && p.Script.Length > 0).Select(p => p.Script));
                if (AskScript(known, "Script") is not { Length: > 0 } text)
                    return;
                jobs.Add(new Job(text, 0, Project.DurationFrames, null));
            }
        }

        var project = Project;
        var made = new List<CaptionTrackItem>();
        int silent = 0;
        try
        {
            foreach (var job in jobs)
            {
                var speech = await ScriptAligner.SpeechAsync(project, Session.Sound, job.From, job.To, job.Items);
                if (project != Project)
                    return;
                if (speech.Count == 0)
                {
                    silent++;
                    continue;
                }
                made.AddRange(ScriptAligner.Align(job.Text, speech).Select(s => ToItem(s, job.To)));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            Log.Error("Captions from the script", ex);
            Session.Notify($"Can't read the voice: {ex.Message}", NoticeKind.Error);
            return;
        }
        if (made.Count == 0)
        {
            Session.Notify("No voice found.", NoticeKind.Warning);
            return;
        }
        Place(made, "Captions from the script");
        Session.Notify($"{made.Count} captions synced. Check them once." + (silent > 0 ? $" {silent} parts have no voice yet." : ""), NoticeKind.Good);
    }

    private CaptionTrackItem ToItem(Subtitle s, int end = int.MaxValue)
    {
        int from = Math.Max(0, FrameRates.ToFrames(s.Start, Fps)), to = Math.Min(end, FrameRates.ToFrames(s.End, Fps));
        return new CaptionTrackItem { Text = s.Text, Position = from, Length = Math.Max(1, to - from) };
    }

    /// <summary>Puts captions on their track in the place of the ones that were there.</summary>
    private void Place(List<CaptionTrackItem> items, string name)
    {
        items = items.OrderBy(i => i.Position).ToList();
        for (int i = 0; i + 1 < items.Count; i++)
            items[i].Length = Math.Max(1, Math.Min(items[i].Length, items[i + 1].Position - items[i].Position));
        var track = Track;
        foreach (var old in track.Items.Where(o => items.Any(i => i.Overlaps(o.Position, o.EndPosition))).ToList())
            track.Items.Remove(old);
        foreach (var item in items)
            track.Items.Add(item);
        Project.CaptionStyle.IsVisible = true;
        Session.CommitEdit(name);
    }

    private string? AskScript(string known, string title) =>
        Dialogs.Dialogs.AskParagraph(Window.GetWindow(this), title, "Paste the words as spoken", known, "Sync");

    // ── Files ───────────────────────────────────────────────────────────────

    public void Import(string file)
    {
        List<Subtitle> read;
        try
        {
            read = SubtitleFile.Read(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            Session.Notify($"Can't read the captions: {ex.Message}", NoticeKind.Error);
            return;
        }
        if (read.Count == 0)
        {
            Session.Notify("No captions in that file.", NoticeKind.Warning);
            return;
        }
        Place(read.Select(s => ToItem(s)).ToList(), "Import captions");
        Session.Notify($"{read.Count} captions imported.", NoticeKind.Good);
    }

    private void AskImport()
    {
        var dialog = new OpenFileDialog { Filter = SubtitleFile.DialogFilter, Title = "Import captions" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            Import(dialog.FileName);
    }

    private void Export()
    {
        var dialog = new SaveFileDialog { Filter = "SubRip (*.srt)|*.srt|WebVTT (*.vtt)|*.vtt", FileName = MainWindow.SafeName(Session.Title), DefaultExt = ".srt", Title = "Export captions" };
        if (Session.FilePath is { } path) dialog.InitialDirectory = Path.GetDirectoryName(path);
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;
        SubtitleFile.Write(dialog.FileName, SubtitleFile.From(Project));
        Session.Notify("Captions exported.", NoticeKind.Good, "Show in folder", () => MainWindow.Reveal(dialog.FileName));
    }

    private void ShowMenu(UIElement button)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        void Add(string name, IconKind icon, Action action, bool isEnabled = true)
        {
            var item = new MenuItem { Header = name, IsEnabled = isEnabled };
            Look.SetIcon(item, icon);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Import SRT or VTT…", IconKind.Import, AskImport);
        Add("Export SRT or VTT…", IconKind.Export, Export, _items.Count > 0);
        menu.Items.Add(new Separator());
        Add("Copy the text", IconKind.Copy, () => Session.CopyText(string.Join(" ", _items.Select(c => c.Text.ReplaceLineEndings(" "))), "Text copied."), _items.Count > 0);
        Add("Balance lines", IconKind.Captions, () =>
        {
            foreach (var caption in _items) caption.Text = CaptionRules.Balance(caption.Text);
            Session.Commit("Balance lines");
        }, _items.Count > 0);
        Add("Remove all", IconKind.Trash, () =>
        {
            foreach (var track in Project.Tracks.Where(t => t.Type == TimelineTrackType.Caption)) track.Items.Clear();
            Session.CommitEdit("Remove captions");
        }, _items.Count > 0);
        menu.Items.Add(new Separator());
        var help = new MenuItem { Header = "Ctrl+Enter: split · Ctrl+Space: listen", IsEnabled = false };
        menu.Items.Add(help);
        menu.IsOpen = true;
    }
}
