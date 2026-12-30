using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using PressPlay.Commands;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;
using PressPlay.Views.Outline;

namespace PressPlay.Views.Panels;

/// <summary>The step outline (escaleta) next to the picture: its rows in brief and the text of the one being worked on.</summary>
public sealed class OutlinePanel : PanelBase
{
    private readonly OutlineTable _table;
    private readonly OutlineBar _bar = new() { Height = 16 };
    private readonly LcdClock _length = new() { Size = 17 }, _target = new() { Size = 11, VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0.8 };
    private readonly TextBlock _verdict = Ui.Text("", "Small");
    private readonly FrameworkElement _summary, _body, _start;

    public OutlinePanel(EditorSession session, CommandSet commands) : base(session, commands, "Step outline")
    {
        _table = new OutlineTable(session, commands, isCompact: true);
        var menus = new OutlineMenus(session, commands, _table, this);
        var script = new OutlineScript(session, commands, _table, withFields: true);

        Actions.Children.Add(Command("outline", style: "Tool"));
        Actions.Children.Add(Command("teleprompter", style: "Tool"));
        Actions.Children.Add(Ui.Button(null, b => menus.OpenMore(b, PlacementMode.Bottom), IconKind.More, "Tool", "More"));

        (_verdict.HorizontalAlignment, _verdict.VerticalAlignment) = (HorizontalAlignment.Right, VerticalAlignment.Center);
        _bar.PartClicked += Edit;
        _summary = Ui.Column(6, new Plate { Kind = PlateKind.Screen, CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 7, 10, 9), Child = Ui.Columns("Auto,Auto,*", _length, _target.Margin(9, 0, 0, 0), _verdict) }, _bar).Margin(8, 8, 8, 0);
        Above.Children.Add(_summary);

        _table.GoRequested += GoTo;
        _table.ScriptRequested += script.Write;
        script.Left += () => _table.Focus(OutlineField.Title);
        var sheet = new Plate { Kind = PlateKind.Well, CornerRadius = new CornerRadius(3), Padding = new Thickness(1, 1, 1, 2), Margin = new Thickness(8, 8, 8, 4), Child = _table };
        var text = new Plate { Kind = PlateKind.Card, CornerRadius = new CornerRadius(3), Padding = new Thickness(1, 1, 1, 2), Margin = new Thickness(8, 4, 8, 8), Child = script };
        var splitter = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ResizeDirection = GridResizeDirection.Rows, Focusable = false };
        var body = new Grid { RowDefinitions = { new RowDefinition { MinHeight = 110 }, new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = new GridLength(0.8, GridUnitType.Star), MinHeight = 120 } } };
        foreach (var (piece, row) in new (UIElement, int)[] { (sheet, 0), (splitter, 1), (text, 2) })
        {
            Grid.SetRow(piece, row);
            body.Children.Add(piece);
        }
        (_body, _start) = (body, menus.Start(1));
        // The table has scroll bars of its own.
        Scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Scroll.Content = new Grid { Children = { _body, _start } };

        var bring = Ui.Button("Import", b => menus.OpenImport(b, PlacementMode.Top), IconKind.Import);
        Foot(Ui.Row(Ui.Button("Row", () => _table.AddRow(), IconKind.RowAdd, tip: "Insert row  (Ins)"), Ui.Button("Block", () => _table.Add(SegmentKind.Block), IconKind.RowBlock, tip: "Insert block"), bring));
    }

    /// <summary>Goes to a row to work on it.</summary>
    public void Edit(RundownSegment part) => _table.Show(part);

    internal OutlineTable Table => _table;

    protected override void Update()
    {
        bool isEmpty = Project.Rundown.Count == 0;
        _start.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        _summary.Visibility = _body.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        var times = RundownTimes.Of(Project);
        _bar.Show(times);
        _length.Text = TimeCode.FormatShort(times.Expected);
        _length.Ink = times.IsOver ? Palette.Warn : Palette.Display;
        _target.Text = TimeCode.FormatShort(times.Target);
        _target.Visibility = times.Target > 0 ? Visibility.Visible : Visibility.Collapsed;
        _verdict.Foreground = times.IsOver ? Palette.Warn : Palette.Display;
        _verdict.Text = times.Target <= 0 ? "" : times.IsOver ? $"{TimeCode.FormatShort(times.Excess)} over" : times.IsUnder ? $"{TimeCode.FormatShort(-times.Excess)} under" : "On time";
    }
}
