using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using PressPlay.Audio;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Export;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views.Dialogs;

/// <summary>Where the story goes. Several destinations can be made at once.</summary>
public sealed class ExportDialog : ChromeWindow
{
    private sealed class Row
    {
        public required Delivery Delivery;
        public required CheckBox Box;
        public required TextBlock Detail, Size, Warning;
        public required Plate Card;
        public string? EncoderLabel;
    }

    private readonly EditorSession _session;
    private readonly Action _showPreflight;
    private readonly List<Row> _rows = new();
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 6, 12) };
    private readonly TextBox _name = new(), _folder = new();
    private readonly ComboBox _engine = new();
    private readonly TextBlock _total = Ui.Text("", "Small"), _range = Ui.Text("", "Small"), _engineHelp = Ui.Text("", "Small", wraps: true);
    private readonly Image _picture = new() { Stretch = System.Windows.Media.Stretch.Uniform };
    private readonly Button _export;
    private readonly HashSet<string> _chosen;
    private IReadOnlyList<VideoEncoder> _encoders = Array.Empty<VideoEncoder>();
    private bool _usesMarks, _isFilling;
    private int _round;

    private Project Project => _session.Project;
    private AppSettings Settings => _session.Settings;

    public ExportDialog(EditorSession session, Action showPreflight)
    {
        (_session, _showPreflight) = (session, showPreflight);
        (Title, Width, Height, MinWidth, MinHeight, IsDialog, WindowStartupLocation) = ("Export", 980, 690, 860, 520, true, WindowStartupLocation.CenterOwner);
        _chosen = new HashSet<string>(Settings.LastDeliveries.Count > 0 ? Settings.LastDeliveries : new List<string> { "web" });
        _export = Ui.Button("Export", Export, IconKind.Export, "Primary");
        (_export.MinWidth, _export.IsDefault) = (124, true);
        // While something is being exported this window shows how it goes.
        if (session.Export is { } job) ShowJob(job);
        else ShowChoices();
    }

    /// <summary>What was chosen, to come back to it.</summary>
    private object? _choices;

    private void ShowJob(ExportJob job)
    {
        _choices = Content;
        (MinHeight, Height, Width) = (320, 430, 640);
        Content = new ExportProgressPage(_session, job, this, () =>
        {
            _session.Export = null;
            (Width, Height, MinHeight) = (980, 690, 520);
            if (_choices is null) ShowChoices();
            else Content = _choices;
        });
    }

    private bool HasMarks => Project is { MarkIn: { } a, MarkOut: { } b } && b > a;
    private (int From, int To) Range => _usesMarks && HasMarks ? (Project.MarkIn!.Value, Math.Min(Project.MarkOut!.Value, Project.DurationFrames)) : (0, Project.DurationFrames);
    private double Seconds => FrameRates.ToSeconds(Range.To - Range.From, Project.Fps);

    private void ShowChoices()
    {
        _usesMarks = HasMarks;
        var project = Project;
        var name = Path.GetFileNameWithoutExtension(Exporter.FileNameFor(project, new Delivery { Id = "", Name = "" }));
        _name.Text = name;
        _folder.Text = Directory.Exists(Settings.LastExportFolder) ? Settings.LastExportFolder : _session.FilePath is { } path ? Path.GetDirectoryName(path)! : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

        FillList();
        var add = Ui.Button("New preset…", () => EditDelivery(null), IconKind.Plus);
        var left = new DockPanel { Margin = new Thickness(22, 16, 10, 0) };
        var title = Ui.Text("Destinations", "PanelTitle");
        DockPanel.SetDock(title.Margin(0, 0, 0, 8), Dock.Top);
        left.Children.Add(title);
        var scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        left.Children.Add(scroll);
        _list.Children.Add(Ui.Row(add).Margin(0, 12, 0, 0));

        // ── The right-hand side ──
        var frame = new Plate { Kind = PlateKind.Well, Height = 172, CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 4, 4, 5), Child = _picture };
        var whole = new RadioButton { Style = Ui.Style("Segment"), Content = "Whole story", GroupName = "Range", IsChecked = !_usesMarks };
        var marks = new RadioButton { Style = Ui.Style("Segment"), Content = "In to out", GroupName = "Range", IsChecked = _usesMarks, IsEnabled = HasMarks };
        whole.Checked += (_, _) => { _usesMarks = false; Update(); };
        marks.Checked += (_, _) => { _usesMarks = true; Update(); };
        var both = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() } };
        Grid.SetColumn(marks, 1);
        both.Children.Add(whole);
        both.Children.Add(marks);
        AutomationProperties.SetName(_name, "Name of the files");
        AutomationProperties.SetName(_folder, "Folder");
        AutomationProperties.SetName(_engine, "Encode with");
        _name.TextChanged += (_, _) => Update();
        _folder.TextChanged += (_, _) => Update();
        _engine.SelectionChanged += (_, _) =>
        {
            if (_isFilling || _engine.SelectedItem is not ComboBoxItem { Tag: string choice })
                return;
            Settings.VideoEncoder = choice;
            Update();
        };
        var right = Ui.Column(12, frame, Ui.Column(4, new Border { Style = Ui.Style("SegmentBar"), Child = both }, _range),
            Ui.Column(3, Ui.Text("Name", "Label"), _name),
            Ui.Column(3, Ui.Text("Folder", "Label"), Ui.Columns("*,4,Auto", _folder, null, Ui.Button(null, ChooseFolder, IconKind.Folder, tip: "Browse"))),
            Ui.Column(3, Ui.Text("Encode with", "Label"), _engine, _engineHelp),
            PreflightCard());
        var side = new Plate { Kind = PlateKind.Panel, Margin = new Thickness(0, -1, -1, -1), Padding = new Thickness(18, 16, 18, 0), Child = new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false } };

        Content = Dialogs.Page(Ui.Columns("*,330", left, side), _total, Ui.Button("Cancel", Close).With(b => b.IsCancel = true), _export);
        FillEngines();
        Update();
        Loaded += async (_, _) =>
        {
            _picture.Source = await _session.GrabAsync(source: false, 640);
            await LoadEnginesAsync();
        };
    }

    private void ChooseFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Folder for the exported files" };
        if (Directory.Exists(_folder.Text)) dialog.InitialDirectory = _folder.Text;
        if (dialog.ShowDialog(this) == true) _folder.Text = dialog.FolderName;
    }

    private UIElement? PreflightCard()
    {
        var found = Preflight.Check(_session.Editor, Settings, DateTime.Now);
        int blockers = found.Count(f => f.Severity == Severity.Blocker), warnings = found.Count(f => f.Severity == Severity.Warning);
        if (blockers + warnings == 0)
            return Ui.Row(Ui.Icon(IconKind.Done, 16, Palette.Good), Ui.Text("Preflight check passed", "Small", wraps: true).With(t => t.MaxWidth = 250));
        var words = blockers > 0 ? blockers == 1 ? "1 blocker" : $"{blockers} blockers" : warnings == 1 ? "1 warning" : $"{warnings} warnings";
        var first = found[0];
        return Ui.Card(Ui.Columns("Auto,*", Ui.Icon(blockers > 0 ? IconKind.Error : IconKind.Warning, 20, blockers > 0 ? Palette.Bad : Palette.Warn, new Thickness(0, 1, 11, 0)).With(i => i.VerticalAlignment = VerticalAlignment.Top),
            Ui.Column(4, Ui.Text(words, wraps: true).With(t => t.FontWeight = FontWeights.SemiBold), Ui.Text(first.Title + (found.Count > 1 ? "…" : ""), "Small", wraps: true), Ui.Row(Ui.Button("Review", () =>
            {
                Close();
                _showPreflight();
            })).Margin(0, 3, 0, 0))));
    }

    // ── Destinations ────────────────────────────────────────────────────────

    internal static IconKind IconOf(Delivery d) => d.Id switch
    {
        "tv-xdcam" => IconKind.Television, "tv-dvbt2" => IconKind.Antenna, "tv-exchange" => IconKind.Refresh, "web" => IconKind.Globe, "youtube" => IconKind.Play, "vertical" => IconKind.Phone,
        "square" => IconKind.SquareFrame, "x" => IconKind.Chat, "message" => IconKind.Chat, "review" => IconKind.Eye, "archive" => IconKind.Archive, "radio" => IconKind.Ambience, "podcast" => IconKind.Voice,
        _ => d.HasVideo ? IconKind.Film : IconKind.Audio
    };

    private void FillList()
    {
        var own = _list.Children.Count > 0 ? _list.Children[^1] : null;
        _list.Children.Clear();
        _rows.Clear();
        foreach (var (group, name) in new[] { (DeliveryGroup.Custom, "My presets"), (DeliveryGroup.Web, "Web and social"), (DeliveryGroup.Broadcast, "Television"), (DeliveryGroup.Newsroom, "Newsroom") })
        {
            var deliveries = (group == DeliveryGroup.Custom ? Settings.OwnDeliveries : Delivery.Standard.Where(d => d.Group == group)).ToList();
            if (deliveries.Count == 0)
                continue;
            _list.Children.Add(Ui.Text(name, "Label").Margin(2, _list.Children.Count == 0 ? 0 : 12, 0, 5));
            foreach (var delivery in deliveries)
                _list.Children.Add(RowOf(delivery));
        }
        if (own is not null) _list.Children.Add(own);
    }

    private UIElement RowOf(Delivery delivery)
    {
        var box = new CheckBox { IsChecked = _chosen.Contains(delivery.Id), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        AutomationProperties.SetName(box, delivery.Name);
        var name = Ui.Text(delivery.Name);
        name.FontWeight = FontWeights.SemiBold;
        var detail = Ui.Text(delivery.Description, "Small");
        var size = Ui.Text("", "Figures", Palette.TextFaint);
        size.VerticalAlignment = VerticalAlignment.Center;
        var warning = Ui.Text("", "Small", Palette.Warn, wraps: true);
        var more = Ui.Button(null, ShowMore, IconKind.More, "SmallTool", "More");
        more.Focusable = false;
        var card = new Plate { Kind = PlateKind.Card, CornerRadius = new CornerRadius(4), Padding = new Thickness(11, 7, 6, 8), Margin = new Thickness(0, 0, 4, 3), Cursor = Cursors.Hand };
        card.MouseEnter += (_, _) => card.IsHot = true;
        card.MouseLeave += (_, _) => card.IsHot = false;
        card.Child = Ui.Columns("Auto,Auto,*,Auto,Auto", box, Ui.Icon(IconOf(delivery), 22, Palette.AccentLight, new Thickness(4, 0, 13, 0)), Ui.Column(1, name, detail, warning), size.Margin(10, 0, 4, 0), more);
        var row = new Row { Delivery = delivery, Box = box, Detail = detail, Size = size, Warning = warning, Card = card };
        _rows.Add(row);
        void Toggle()
        {
            if (box.IsChecked == true) _chosen.Add(delivery.Id);
            else _chosen.Remove(delivery.Id);
            Update();
        }
        box.Click += (_, _) => Toggle();
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (Ui.ParentOf<System.Windows.Controls.Primitives.ButtonBase>(e.OriginalSource as DependencyObject) is not null)
                return;
            box.IsChecked = box.IsChecked != true;
            Toggle();
        };
        void ShowMore(Button button)
        {
            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            void Add(string text, IconKind icon, Action action)
            {
                var item = new MenuItem { Header = text };
                Look.SetIcon(item, icon);
                item.Click += (_, _) => action();
                menu.Items.Add(item);
            }
            bool isOwn = delivery.Group == DeliveryGroup.Custom;
            Add("Only this", IconKind.Target, () =>
            {
                _chosen.Clear();
                _chosen.Add(delivery.Id);
                foreach (var r in _rows) r.Box.IsChecked = r.Delivery.Id == delivery.Id;
                Update();
            });
            if (isOwn) Add("Edit…", IconKind.Edit, () => EditDelivery(delivery));
            Add(isOwn ? "Duplicate…" : "New preset from this…", IconKind.Duplicate, () => EditDelivery(delivery with { Id = "", Name = $"{delivery.Name} (own)", Group = DeliveryGroup.Custom }));
            if (isOwn)
                Add("Delete", IconKind.Trash, () =>
                {
                    Settings.OwnDeliveries.RemoveAll(d => d.Id == delivery.Id);
                    _chosen.Remove(delivery.Id);
                    FillList();
                    Update();
                });
            menu.IsOpen = true;
        }
        return card;
    }

    private void EditDelivery(Delivery? delivery)
    {
        var editor = new DeliveryEditor(delivery, _encoders) { Owner = this };
        editor.ShowDialog();
        if (editor.Result is not { } made)
            return;
        int at = Settings.OwnDeliveries.FindIndex(d => d.Id == made.Id);
        if (at >= 0) Settings.OwnDeliveries[at] = made;
        else Settings.OwnDeliveries.Add(made);
        Settings.Save();
        _chosen.Add(made.Id);
        FillList();
        Update();
    }

    // ── Encoders ────────────────────────────────────────────────────────────

    private void FillEngines(IReadOnlyDictionary<string, bool>? works = null)
    {
        _isFilling = true;
        _engine.Items.Clear();
        void Add(string text, string tag, bool isEnabled = true, string? tip = null) => _engine.Items.Add(new ComboBoxItem { Content = text, Tag = tag, IsEnabled = isEnabled, ToolTip = tip });
        void Head(string text) => _engine.Items.Add(new ComboBoxItem { Content = Ui.Text(text, "Label"), IsEnabled = false, Margin = new Thickness(0, 6, 0, 0) });
        Add("Automatic (GPU if available)", "auto");
        Add("Software (CPU)", "software", tip: "Slower, best quality for the size");
        if (works is not null)
        {
            var usable = _encoders.Where(e => e.IsHardware && works.GetValueOrDefault(e.Name)).ToList();
            if (usable.Count > 0) Head("GPU");
            foreach (var e in usable) Add(e.Label, e.Name, tip: $"{e.Name}: {e.Description}");
            Head("CPU");
            var usual = new[] { "libx264", "libx265", "libsvtav1", "libvpx-vp9", "prores_ks", "dnxhd" };
            foreach (var e in _encoders.Where(e => !e.IsHardware).OrderBy(e => Array.IndexOf(usual, e.Name) is >= 0 and var i ? i : 99).ThenBy(e => e.CodecLabel))
                Add($"{e.CodecLabel} · {e.Name}", e.Name, tip: e.Description);
            var not = _encoders.Where(e => e.IsHardware && !works.GetValueOrDefault(e.Name)).ToList();
            if (not.Count > 0) Head("Not available on this PC");
            foreach (var e in not) Add(e.Label, e.Name, isEnabled: false);
        }
        else if (Settings.VideoEncoder is not ("auto" or "software"))
            Add(Settings.VideoEncoder, Settings.VideoEncoder);
        _engine.SelectedItem = _engine.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.IsEnabled && (string?)i.Tag == Settings.VideoEncoder) ?? _engine.Items[0];
        _isFilling = false;
    }

    private async Task LoadEnginesAsync()
    {
        try
        {
            _encoders = await EncoderCatalog.ListAsync();
            var hardware = _encoders.Where(e => e.IsHardware).ToList();
            var results = await Task.WhenAll(hardware.Select(EncoderCatalog.WorksAsync));
            if (!IsLoaded)
                return;
            FillEngines(hardware.Zip(results).ToDictionary(p => p.First.Name, p => p.Second));
            Update();
        }
        catch (Exception ex) when (ex is IOException or Media.FFmpegException or Win32Exception)
        {
            Log.Warn("Encoders", ex);
        }
    }

    /// <summary>The delivery as it will be made with the chosen encoder.</summary>
    private Delivery Actual(Delivery delivery) => _encoders.FirstOrDefault(e => e.Name == Settings.VideoEncoder) is { } chosen ? delivery.With(chosen) : delivery;

    // ── What is going to happen ─────────────────────────────────────────────

    private List<Delivery> Chosen => _rows.Where(r => r.Box.IsChecked == true).Select(r => Actual(r.Delivery)).ToList();

    private string FileFor(Delivery d) => Path.Combine(_folder.Text.Trim(), $"{MainWindow.SafeName(_name.Text)}{(d.Suffix.Length > 0 ? "_" + d.Suffix : "")}.{d.Container}");

    private async void Update()
    {
        if (_rows.Count == 0)
            return;
        double total = 0;
        foreach (var row in _rows)
        {
            var d = Actual(row.Delivery);
            var plan = EncoderArguments.Plan(d, Project.Width, Project.Height, Project.Fps, Seconds);
            bool isChosen = row.Box.IsChecked == true;
            row.Size.Text = plan.Megabytes is { } mb && Seconds > 0 ? SizeText(mb) : "";
            if (isChosen) total += plan.Megabytes ?? 0;
            bool isLong = d.MaxSeconds > 0 && Seconds > d.MaxSeconds + 0.5;
            row.Warning.Text = isLong ? $"Limit is {TimeCode.FormatShort(d.MaxSeconds)}; the story lasts {TimeCode.FormatShort(Seconds)}" : "";
            row.Warning.Visibility = isLong ? Visibility.Visible : Visibility.Collapsed;
            row.Detail.Text = Describe(row, d);
            row.Card.IsOn = isChosen;
        }
        int count = _rows.Count(r => r.Box.IsChecked == true);
        _range.Text = $"{TimeCode.FormatShort(Seconds)}, {Project.Width}×{Project.Height} at {FrameRates.ToLabel(Project.Fps)}";
        _total.Text = count == 0 ? "No destination selected" : (count == 1 ? "1 file" : $"{count} files") + (total > 0.5 ? $", about {SizeText(total)}" : "");
        _export.IsEnabled = count > 0 && Seconds > 0 && _name.Text.Trim().Length > 0 && _folder.Text.Trim().Length > 0;
        _engineHelp.Text = Settings.VideoEncoder switch
        {
            "auto" => "",
            "software" => "Slower, most compatible",
            _ => "TV formats keep their own encoder"
        };

        // Which encoder each one ends up with isn't known until they have been tried.
        if (_encoders.Count == 0)
            return;
        int round = ++_round;
        foreach (var row in _rows.Where(r => r.Delivery.HasVideo).ToList())
        {
            try
            {
                var d = Actual(row.Delivery);
                var encoder = await EncoderCatalog.ForAsync(d, Settings.VideoEncoder);
                if (round != _round)
                    return;
                row.EncoderLabel = encoder.IsHardware ? $"{encoder.CodecLabel} on {encoder.EngineLabel}" : encoder.Label;
                row.Detail.Text = Describe(row, d);
            }
            catch (Exception ex) when (ex is IOException or Media.FFmpegException or Win32Exception)
            {
                row.EncoderLabel = null;
            }
        }
    }

    private static string Describe(Row row, Delivery actual)
    {
        var text = actual.Codec != row.Delivery.Codec ? $"{actual.Container.ToUpperInvariant()} · {EncoderCatalog.CodecName(actual.Codec)}" : row.Delivery.Description.Length > 0 ? row.Delivery.Description : DeliveryEditor.Describe(row.Delivery);
        row.Detail.ToolTip = row.EncoderLabel is null ? text : $"{text}\nEncoder: {row.EncoderLabel}";
        return row.EncoderLabel is null || row.Box.IsChecked != true ? text : $"{text} · {row.EncoderLabel}";
    }

    internal static string SizeText(double megabytes) => megabytes >= 1000 ? $"{megabytes / 1000:0.0} GB" : megabytes >= 10 ? $"{megabytes:0} MB" : $"{megabytes:0.0} MB";

    private async void Export()
    {
        var targets = Chosen.Select(d => new ExportTarget(d, FileFor(d))).ToList();
        // Two of your own may have the same ending.
        for (int i = 0; i < targets.Count; i++)
            for (int n = 2; targets.Take(i).Any(t => string.Equals(t.File, targets[i].File, StringComparison.OrdinalIgnoreCase)); n++)
                targets[i] = targets[i] with { File = Path.Combine(_folder.Text.Trim(), $"{Path.GetFileNameWithoutExtension(FileFor(targets[i].Delivery))} {n}.{targets[i].Delivery.Container}") };
        try
        {
            Directory.CreateDirectory(_folder.Text.Trim());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Dialogs.Tell(this, "That folder can't be used", ex.Message, IconKind.Warning);
            return;
        }
        if (targets.Select(t => t.File).FirstOrDefault(f => Project.Clips.Any(c => string.Equals(c.FilePath, f, StringComparison.OrdinalIgnoreCase))) is { } source)
        {
            Dialogs.Tell(this, "That would overwrite a source file", $"{Path.GetFileName(source)} is used in this story. Choose another name or folder.", IconKind.Error);
            return;
        }
        var existing = targets.Where(t => File.Exists(t.File)).ToList();
        if (existing.Count > 0)
        {
            int answer = Dialogs.Ask(this, existing.Count == 1 ? "The file already exists" : $"{existing.Count} files already exist", string.Join("\n", existing.Take(5).Select(t => Path.GetFileName(t.File))), IconKind.Warning, "Replace", "Keep both", "Cancel");
            if (answer is not (0 or 1))
                return;
            if (answer == 1) targets = targets.Select(t => File.Exists(t.File) ? t with { File = FreeName(t.File) } : t).ToList();
        }

        Settings.LastExportFolder = _folder.Text.Trim();
        Settings.LastDeliveries = _rows.Where(r => r.Box.IsChecked == true).Select(r => r.Delivery.Id).ToList();
        Settings.Save();
        var (from, to) = Range;
        var job = new ExportJob(new ExportRequest { Project = Project, Targets = targets, From = from, To = to, Encoder = Settings.VideoEncoder });
        _session.Export = job;
        ShowJob(job);
        await job.RunAsync(new Exporter(_session.Sound));
    }

    private static string FreeName(string file)
    {
        for (int n = 2; ; n++)
        {
            var other = Path.Combine(Path.GetDirectoryName(file)!, $"{Path.GetFileNameWithoutExtension(file)} {n}{Path.GetExtension(file)}");
            if (!File.Exists(other))
                return other;
        }
    }
}

/// <summary>How the export goes, and what came out of it.</summary>
internal sealed class ExportProgressPage : Border
{
    private readonly EditorSession _session;
    private readonly ExportJob _job;
    private readonly Window _window;
    private readonly Action _again;

    /// <param name="again">The user wants to export something else.</param>
    public ExportProgressPage(EditorSession session, ExportJob job, Window window, Action again)
    {
        (_session, _job, _window, _again) = (session, job, window, again);
        Padding = new Thickness(26, 20, 26, 20);
        job.PropertyChanged += Follow;
        window.Closed += (_, _) =>
        {
            job.PropertyChanged -= Follow;
            // Once its result has been seen, the next time starts from the beginning.
            if (job.State != ExportState.Running && session.Export == job) session.Export = null;
        };
        Show();
    }

    private TextBlock? _stage, _percent, _detail;
    private ProgressBar? _bar;

    private void Follow(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ExportJob.State)) Show();
        else Refresh();
    }

    private void Refresh()
    {
        if (_bar is null)
            return;
        _bar.Value = _job.Fraction;
        _percent!.Text = $"{_job.Fraction * 100:0} %";
        _stage!.Text = _job.Stage;
        _detail!.Text = _job.Detail;
    }

    private void Show()
    {
        _bar = null;
        Child = _job.State switch { ExportState.Running => Running(), ExportState.Done => Done(), ExportState.Cancelled => Ended(IconKind.Close, Palette.TextSoft, "Export cancelled", "Unfinished files were removed."), _ => Failed() };
        if (_bar is not null) Refresh();
    }

    private static UIElement Page(UIElement top, UIElement buttons)
    {
        var page = new DockPanel();
        ((FrameworkElement)buttons).HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(buttons, Dock.Bottom);
        page.Children.Add(buttons);
        page.Children.Add(top);
        return page;
    }

    private UIElement Running()
    {
        _percent = Ui.Text("", "Figures");
        _percent.FontSize = 40;
        _stage = Ui.Text("", "Label");
        _stage.VerticalAlignment = VerticalAlignment.Bottom;
        _stage.Margin = new Thickness(14, 0, 0, 8);
        _bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 18 };
        _detail = Ui.Text("", "Small");
        var files = Ui.Column(4, _job.Request.Targets.Select(t => (UIElement)Ui.Columns("Auto,*", Ui.Icon(ExportDialog.IconOf(t.Delivery), 17, Palette.TextSoft, new Thickness(0, 0, 10, 0)), Ui.Text(Path.GetFileName(t.File), "Label"))).ToArray());
        return Page(Ui.Column(10, Ui.Columns("Auto,*", _percent, _stage), _bar, _detail, new ScrollViewer { Content = files, MaxHeight = 170, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false }.Margin(0, 10, 0, 0)),
            Ui.Row(Ui.Button("Cancel", _job.Cancel), Ui.Button("Run in background", _window.Close, style: "Primary", tip: "New edits won't be in this export")));
    }

    private UIElement Done()
    {
        var result = _job.Result!;
        var files = Ui.Column(6, result.Files.Select(f =>
        {
            var detail = ExportDialog.SizeText(f.Bytes / 1e6) + (f.Encoder is { } e ? $" · {e.Label}" : "") + (f.Loudness is { } l && double.IsFinite(l.Integrated) ? $" · {Decibels.Lufs(l.Integrated)}" : "") + (f.CaptionFile is not null ? " · SRT" : "");
            return (UIElement)Ui.Card(Ui.Columns("Auto,*,Auto", Ui.Icon(ExportDialog.IconOf(f.Delivery), 20, Palette.AccentLight, new Thickness(0, 0, 12, 0)), Ui.Column(1, Ui.Text(Path.GetFileName(f.File)).With(t => t.ToolTip = f.File), Ui.Text(detail, "Small")),
                Ui.Button(null, () => Open(f.File), IconKind.Play, "Tool", "Play")), new Thickness(12, 8, 8, 8));
        }).ToArray());
        var notes = result.Notes.Select(n => (UIElement)Ui.Text(n, "Small", Palette.Warn, wraps: true)).ToArray();
        return Page(Ui.Column(12, Heading(IconKind.Done, Palette.Good, "Done", $"{TimeCode.FormatShort(result.ProgrammeSeconds)} exported in {TimeCode.FormatShort(Math.Max(1, result.Elapsed.TotalSeconds))} ({result.Speed:0.0}× real time)"),
                Ui.Column(4, notes), new ScrollViewer { Content = files, MaxHeight = 210, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false }),
            Ui.Row(Ui.Button("Export again…", _again), Ui.Button("Show in folder", () => MainWindow.Reveal(result.Files[0].File), IconKind.Folder), Ui.Button("Close", _window.Close, style: "Primary")));
    }

    private static void Open(string file) => Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });

    private UIElement Failed()
    {
        var log = new TextBox { Style = Ui.Style("Paragraph"), Text = _job.ErrorLog, IsReadOnly = true, Height = 130, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 11.5 };
        var details = new Expander { Header = Ui.Text("Technical details", "Label"), Content = log };
        return Page(Ui.Column(12, Heading(IconKind.Error, Palette.Bad, "Export failed", _job.Error), details),
            Ui.Row(Ui.Button("Copy details", () => _session.CopyText($"{_job.Error}\n\n{_job.ErrorLog}", "Copied"), IconKind.Copy), Ui.Button("Try again…", _again), Ui.Button("Close", _window.Close, style: "Primary")));
    }

    private UIElement Ended(IconKind icon, System.Windows.Media.Brush brush, string title, string text) => Page(Heading(icon, brush, title, text), Ui.Row(Ui.Button("Close", _window.Close, style: "Primary")));

    private static UIElement Heading(IconKind icon, System.Windows.Media.Brush brush, string title, string text) =>
        Ui.Columns("Auto,*", Ui.Icon(icon, 34, brush, new Thickness(0, 2, 16, 0)).With(i => i.VerticalAlignment = VerticalAlignment.Top), Ui.Column(4, Ui.Text(title, "PanelTitle"), Ui.Text(text, "Label", wraps: true)));
}
