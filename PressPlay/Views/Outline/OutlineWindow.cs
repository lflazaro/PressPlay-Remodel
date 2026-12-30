using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PressPlay.Commands;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views.Outline;

/// <summary>The step outline at full size, next to the editing: heading, table and the text of each row.</summary>
public sealed class OutlineWindow : ChromeWindow
{
    /// <summary>Shortcuts of the program that also make sense here. The others act on the timeline, which isn't in front.</summary>
    private static readonly HashSet<string> Shared = new()
    {
        "save", "save-as", "undo", "redo", "play", "shuttle-back", "stop", "shuttle-forward", "frame-back", "frame-forward", "second-back", "second-forward",
        "cut-previous", "cut-next", "start", "end", "teleprompter", "outline", "shortcuts", "preflight"
    };

    private readonly EditorSession _session;
    private readonly CommandSet _commands;
    private readonly OutlineTable _table;
    private readonly OutlineReadout _readout = new();
    private readonly PropertyRows _facts;
    private readonly OutlineMenus _menus;
    private readonly FrameworkElement _start;
    private readonly List<UIElement> _needRow = new(), _needPart = new();
    private readonly ToggleButton _float, _clock;
    private readonly Button _place, _go;

    /// <summary>The user wants to see a frame of the story.</summary>
    public event Action<int>? GoRequested;

    public OutlineWindow(EditorSession session, CommandSet commands)
    {
        (_session, _commands) = (session, commands);
        var settings = session.Settings;
        (Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation) = ("Step outline", settings.OutlineWidth, settings.OutlineHeight, 860, 460, WindowStartupLocation.CenterOwner);
        _facts = new PropertyRows(session);
        _table = new OutlineTable(session, commands, isCompact: false);
        _menus = new OutlineMenus(session, commands, _table, this);
        var script = new OutlineScript(session, commands, _table, withFields: false);

        // ── What can be done with the rows ──────────────────────────────────
        Button Tool(IconKind icon, string tip, Action action, List<UIElement>? needs = null, string? text = null) => Opener(icon, tip, _ => action(), needs, text);
        Button Opener(IconKind icon, string tip, Action<Button> action, List<UIElement>? needs = null, string? text = null)
        {
            var button = Ui.Button(text, action, icon, text is null ? "Tool" : null, tip);
            button.Focusable = false;
            if (text is not null) (button.Margin, button.Height, button.VerticalAlignment) = (new Thickness(1, 0, 1, 0), 28, VerticalAlignment.Center);
            needs?.Add(button);
            return button;
        }
        FrameworkElement Gap() => new Groove { IsVertical = true, Height = 22, Margin = new Thickness(6, 0, 6, 0) };
        _float = Ui.Toggle(IconKind.Float, "Float: keep the row without counting it", false, _ => _table.Float(), "ToolToggle");
        _clock = Ui.Toggle(IconKind.Clock, "Time of day (needs an air time)", settings.OutlineClock, v =>
        {
            settings.OutlineClock = v;
            session.Touch();
        }, "ToolToggle");
        _float.Focusable = _clock.Focusable = false;
        _needPart.Add(_float);
        _place = Tool(IconKind.MarkIn, "Set time from the clips selected on the timeline", _table.Place);
        _go = Tool(IconKind.Play, "Show on timeline", _table.GoToCurrent);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var piece in new UIElement[]
        {
            Tool(IconKind.RowAdd, "Insert row  (Ins)", () => _table.AddRow(), text: "Row"), Tool(IconKind.RowBlock, "Insert block", () => _table.Add(SegmentKind.Block), text: "Block"), Gap(),
            Tool(IconKind.RowUp, "Move up  (Alt+↑)", () => _table.Nudge(false), _needRow), Tool(IconKind.RowDown, "Move down  (Alt+↓)", () => _table.Nudge(true), _needRow),
            Tool(IconKind.Duplicate, "Duplicate  (Ctrl+D)", _table.Duplicate, _needRow), Tool(IconKind.Trash, "Delete  (Ctrl+Del)", _table.Remove, _needRow), Gap(),
            Tool(IconKind.Cut, "Cut  (Ctrl+X)", _table.Cut, _needRow), Tool(IconKind.Copy, "Copy  (Ctrl+C)", () => _table.Copy(), _needRow), Tool(IconKind.Paste, "Paste  (Ctrl+V)", _table.Paste), Gap(),
            _float, _place, _go
        }) left.Children.Add(piece);
        var columns = Opener(IconKind.Columns, "Columns", b => _table.OpenColumnsMenu(b));
        var bring = Opener(IconKind.Import, "Spreadsheet, script or template", b => _menus.OpenImport(b, PlacementMode.Bottom), text: "Import");
        var take = Opener(IconKind.Export, "Excel, PDF or text", b => _menus.OpenExport(b, PlacementMode.Bottom), text: "Export");
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var piece in new UIElement[] { _clock, columns, Tool(IconKind.Speed, "Reading speed", _menus.AskSpeed), commands.Bind(new Button { Style = Ui.Style("Tool"), Focusable = false }, "teleprompter"), Gap(), bring, take }) right.Children.Add(piece);
        var bar = new Plate { Kind = PlateKind.Bar, Height = 42, Padding = new Thickness(10, 0, 10, 0), Child = Ui.Columns("*,Auto", left, right) };

        // ── The table, and the text under it ────────────────────────────────
        _table.CurrentChanged += UpdateTools;
        _table.GoRequested += frame => GoRequested?.Invoke(frame);
        _table.ScriptRequested += script.Write;
        script.Left += () => _table.Focus(_table.LastField);
        _start = new Plate { Kind = PlateKind.Popup, CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8), Child = _menus.Start(2) };
        var sheet = new Plate { Kind = PlateKind.Well, CornerRadius = new CornerRadius(3), Padding = new Thickness(1, 1, 1, 2), Margin = new Thickness(8, 8, 8, 4), Child = new Grid { Children = { _table, _start } } };
        var body = new Grid
        {
            RowDefinitions = { new RowDefinition { MinHeight = 150 }, new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = new GridLength(158), MinHeight = 90 } }
        };
        var splitter = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ResizeDirection = GridResizeDirection.Rows, Focusable = false };
        var text = new Plate { Kind = PlateKind.Panel, CornerRadius = new CornerRadius(3), Padding = new Thickness(1), Margin = new Thickness(8, 4, 8, 8), Child = script };
        foreach (var (piece, row) in new (UIElement, int)[] { (sheet, 0), (splitter, 1), (text, 2) })
        {
            Grid.SetRow(piece, row);
            body.Children.Add(piece);
        }

        var facts = Facts();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(facts, Dock.Top);
        Content = new DockPanel { Children = { bar, facts, body } };

        session.Changed += Update;
        Loaded += (_, _) =>
        {
            Update();
            _table.Focus(OutlineField.Title);
        };
        Closing += (_, _) =>
        {
            session.FinishTyping();
            if (WindowState == WindowState.Normal) (settings.OutlineWidth, settings.OutlineHeight) = (ActualWidth, ActualHeight);
        };
        Closed += (_, _) => session.Changed -= Update;
    }

    /// <summary>The heading of the outline: what it is, when it goes out and how long it has.</summary>
    private FrameworkElement Facts()
    {
        StoryInfo Story() => _session.Project.Story;
        FrameworkElement Fact(string name, FrameworkElement control) => Ui.Column(2, Ui.Text(name, "Small"), control).With(c => c.Margin = new Thickness(0, 0, 10, 0));
        TextBox Words(string name, Func<string> get, Action<string> set) => _facts.Text(get, set, name).With(b => AutomationProperties.SetName(b, name));
        var date = new DateBox();
        AutomationProperties.SetName(date, "On air");
        date.Changed += () =>
        {
            Story().AirDate = date.Value;
            _session.Commit("Air date");
        };
        var target = new NumberBox { Minimum = 0, Maximum = 6 * 3600, Step = 5, Format = s => s <= 0 ? "Free" : TimeCode.FormatShort(s), Parse = t => TimeCode.TryParseLength(t, out double s) ? s : null };
        AutomationProperties.SetName(target, "Target");
        target.Changing += v =>
        {
            Story().TargetSeconds = v;
            _session.Touch();
        };
        target.Committed += () => _session.Commit("Target");
        _facts.Follow(() => (date.Value, target.Value) = (Story().AirDate, Story().TargetSeconds));
        return new Plate
        {
            Kind = PlateKind.Header, Padding = new Thickness(12, 7, 12, 9),
            Child = Ui.Columns("1.3*,1.1*,212,1*,82,Auto", Fact("Slug", Words("Slug", () => Story().Slug, v => Story().Slug = v)), Fact("Programme", Words("Programme", () => Story().Programme, v => Story().Programme = v)),
                Fact("On air", date), Fact("Reporter", Words("Reporter", () => Story().Reporter, v => Story().Reporter = v)), Fact("Target", target), _readout.Margin(6, 0, 0, 0))
        };
    }

    public void Show(RundownSegment part) => _table.Show(part);

    private void Update()
    {
        _facts.Refresh();
        _readout.Show(RundownTimes.Of(_session.Project));
        _start.Visibility = _session.Project.Rundown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _clock.IsChecked = _session.Settings.OutlineClock;
        UpdateTools();
    }

    private void UpdateTools()
    {
        var part = _table.Current;
        foreach (var button in _needRow) button.IsEnabled = part is not null;
        foreach (var button in _needPart) button.IsEnabled = part is { IsBlock: false };
        _float.IsChecked = part is { IsFloated: true };
        _place.IsEnabled = part is { IsBlock: false } && _table.HasStretch;
        _go.IsEnabled = part is { IsPlaced: true };
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        // What is selected on the timeline may be something else by now.
        UpdateTools();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!e.Handled && _commands.Handle(e, c => Shared.Contains(c.Id)))
            e.Handled = true;
    }
}
