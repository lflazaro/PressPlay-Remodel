using System.Text;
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

namespace PressPlay.Views.Panels;

/// <summary>Notes pinned to the story: things to verify, good soundbites, chapters.</summary>
public sealed class MarkersPanel : PanelBase
{
    private readonly StackPanel _list = new() { Margin = new Thickness(7, 0, 6, 12) };
    private readonly List<Marker> _shown = new();
    private readonly Dictionary<Marker, TextBox> _boxes = new();
    private bool _isEmptyShown;

    public MarkersPanel(EditorSession session, CommandSet commands) : base(session, commands, "Markers")
    {
        Actions.Children.Add(Ui.Button(null, () => ShowMenu((UIElement)Actions.Children[0]), IconKind.More, "Tool", "More"));
        Top(Ui.Row(Ui.Button("Note", () => Add(MarkerKind.Note), IconKind.Marker, tip: "Note  (M)"), Ui.Button("To verify", () => Add(MarkerKind.FactCheck), IconKind.Search, tip: "Fact to check  (Shift+M)"),
            Ui.Button(null, () => Add(MarkerKind.Soundbite), IconKind.Soundbite, tip: "Good soundbite"), Ui.Button(null, () => Add(MarkerKind.Chapter), IconKind.BulletList, tip: "Web chapter")));
        Scroll.Content = _list;
    }

    private void Add(MarkerKind kind)
    {
        var marker = new Marker { Frame = Session.Programme.Position, Kind = kind };
        Project.Markers.Add(marker);
        Session.Commit("Marker");
        Edit(marker);
    }

    /// <summary>Puts the cursor in the text of a marker.</summary>
    public void Edit(Marker marker)
    {
        UpdateNow();
        UpdateLayout();
        if (!_boxes.TryGetValue(marker, out var box))
            return;
        box.BringIntoView();
        box.Focus();
        box.SelectAll();
    }

    protected override void Update()
    {
        var markers = Project.Markers.OrderBy(m => m.Frame).ToList();
        if (markers.Count > 0 != _isEmptyShown && _shown.SequenceEqual(markers))
        {
            Rows.Refresh();
            return;
        }
        Rows.Clear();
        _boxes.Clear();
        _shown.Clear();
        _shown.AddRange(markers);
        _list.Children.Clear();
        _isEmptyShown = markers.Count == 0;
        if (_isEmptyShown)
            _list.Children.Add(Empty(IconKind.Marker, "No markers yet", "Press M while watching to leave a note."));
        foreach (var marker in markers)
            _list.Children.Add(CardOf(marker));
    }

    private UIElement CardOf(Marker marker)
    {
        var icon = Ui.Icon(RundownNames.IconOf(marker.Kind), 17, Palette.Of(marker.Kind), new Thickness(0, 7, 9, 0));
        icon.VerticalAlignment = VerticalAlignment.Top;
        var box = Rows.Text(() => marker.Text, v => marker.Text = v, "Marker text", RundownNames.NameOf(marker.Kind));
        (box.TextWrapping, box.AcceptsReturn, box.Background, box.BorderThickness) = (TextWrapping.Wrap, false, Palette.Clear, new Thickness(0));
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape))
                return;
            e.Handled = true;
            Finish();
        };
        _boxes[marker] = box;
        var time = Ui.Button("", () => GoTo(marker.Frame), style: "Quiet", tip: "Go there");
        (time.FontFamily, time.FontSize, time.Padding, time.Width, time.Height, time.VerticalAlignment) = (Palette.Body, 12.5, new Thickness(2, 0, 2, 0), 42, 28, VerticalAlignment.Top);
        var solved = marker.Kind == MarkerKind.FactCheck ? Ui.Check("Verified", marker.IsResolved, isOn =>
        {
            marker.IsResolved = isOn;
            Session.Commit(isOn ? "Verified" : "Not verified");
        }) : null;
        var kind = Ui.Button(null, b => MarkerMenu(marker, b).IsOpen = true, IconKind.More, "SmallTool", "Marker type");
        kind.VerticalAlignment = VerticalAlignment.Top;
        Rows.Follow(() =>
        {
            time.Content = Time(marker.Frame);
            if (solved is not null) solved.IsChecked = marker.IsResolved;
            box.Foreground = marker.IsResolved ? Palette.TextFaint : Palette.Text;
            (icon.Kind, icon.Foreground) = (marker.IsResolved ? IconKind.Done : RundownNames.IconOf(marker.Kind), marker.IsResolved ? Palette.Good : Palette.Of(marker.Kind));
        });
        var card = new Plate { Kind = PlateKind.Card, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 2, 4, 3), Margin = new Thickness(0, 0, 0, 3), Child = Ui.Columns("Auto,Auto,*,Auto", icon, time, Ui.Column(2, box, solved?.Margin(8, 0, 0, 5)), kind) };
        AutomationProperties.SetName(card, $"{RundownNames.NameOf(marker.Kind)}, {Time(marker.Frame)}");
        return card;
    }

    private ContextMenu MarkerMenu(Marker marker, UIElement button)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var kind in Enum.GetValues<MarkerKind>())
        {
            var item = new MenuItem { Header = RundownNames.NameOf(kind), IsChecked = marker.Kind == kind };
            Look.SetIcon(item, RundownNames.IconOf(kind));
            item.Click += (_, _) =>
            {
                marker.Kind = kind;
                _shown.Clear();
                Session.Commit("Marker type");
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var move = new MenuItem { Header = "Move to playhead" };
        Look.SetIcon(move, IconKind.Target);
        move.Click += (_, _) =>
        {
            marker.Frame = Session.Programme.Position;
            Session.Commit("Move marker");
        };
        menu.Items.Add(move);
        var remove = new MenuItem { Header = "Remove" };
        Look.SetIcon(remove, IconKind.Trash);
        remove.Click += (_, _) =>
        {
            Project.Markers.Remove(marker);
            Session.Commit("Remove marker");
        };
        menu.Items.Add(remove);
        return menu;
    }

    private void ShowMenu(UIElement button)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        void Add(string name, IconKind icon, bool isEnabled, Action action)
        {
            var item = new MenuItem { Header = name, IsEnabled = isEnabled };
            Look.SetIcon(item, icon);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Copy list", IconKind.Copy, Project.Markers.Count > 0, () => Session.CopyText(ListOf(Project), "List copied."));
        Add("Copy chapters for YouTube", IconKind.BulletList, Project.Markers.Any(m => m.Kind == MarkerKind.Chapter), () => Session.CopyText(ChaptersOf(Project), "Paste them in the video description."));
        menu.Items.Add(new Separator());
        Add("Remove verified", IconKind.Done, Project.Markers.Any(m => m.IsResolved), () =>
        {
            foreach (var marker in Project.Markers.Where(m => m.IsResolved).ToList())
                Project.Markers.Remove(marker);
            Session.Commit("Remove verified markers");
        });
        menu.IsOpen = true;
    }

    internal static string ListOf(Project project)
    {
        var text = new StringBuilder();
        foreach (var marker in project.Markers.OrderBy(m => m.Frame))
            text.AppendLine($"{TimeCode.FormatShort(FrameRates.ToSeconds(marker.Frame, project.Fps))}\t{RundownNames.NameOf(marker.Kind)}{(marker.IsResolved ? " (done)" : "")}\t{marker.Text}");
        return text.ToString().TrimEnd();
    }

    /// <summary>Chapters as YouTube reads them: one per line and the first one at 0:00.</summary>
    internal static string ChaptersOf(Project project)
    {
        var chapters = project.Markers.Where(m => m.Kind == MarkerKind.Chapter).OrderBy(m => m.Frame).Select((m, i) => (m.Frame, Text: m.Text.Length > 0 ? m.Text : $"Chapter {i + 1}")).ToList();
        if (chapters.Count > 0 && chapters[0].Frame > 0)
            chapters.Insert(0, (0, project.Story.Headline.Length > 0 ? project.Story.Headline : "Start"));
        return string.Join(Environment.NewLine, chapters.Select(c => $"{TimeCode.FormatShort(FrameRates.ToSeconds(c.Frame, project.Fps))} {c.Text}"));
    }
}
