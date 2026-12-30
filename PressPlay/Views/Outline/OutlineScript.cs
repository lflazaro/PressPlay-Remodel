using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PressPlay.Commands;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views.Outline;

/// <summary>The text of the row being worked on, and how long it takes to read.</summary>
public sealed class OutlineScript : DockPanel
{
    private readonly EditorSession _session;
    private readonly OutlineTable _table;
    private readonly TextBlock _code = Ui.Text("", "Small", Brushes.White), _title = Ui.Text("", "Subtitle"), _length = Ui.Text("", "Small");
    private readonly Border _chip;
    private readonly TextBox _text = new() { Style = Ui.Style("Paragraph"), MinHeight = 40, FontSize = 13.5 };
    private readonly TextBox? _speaker, _notes;
    private readonly Button _place, _go, _record;
    private RundownSegment? _part;
    private bool _isFilling;

    /// <summary>The user has finished writing: back to the table.</summary>
    public event Action? Left;

    /// <param name="withFields">Also who speaks and the notes, which have no column in the side panel.</param>
    public OutlineScript(EditorSession session, CommandSet commands, OutlineTable table, bool withFields)
    {
        (_session, _table) = (session, table);
        (_code.FontSize, _code.FontWeight, _code.VerticalAlignment, _code.HorizontalAlignment) = (10, FontWeights.Bold, VerticalAlignment.Center, HorizontalAlignment.Center);
        (_title.VerticalAlignment, _length.VerticalAlignment) = (VerticalAlignment.Center, VerticalAlignment.Center);
        _length.TextWrapping = TextWrapping.NoWrap;
        _chip = new Border { CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), BorderBrush = Palette.LineStrong, MinWidth = 38, Padding = new Thickness(6, 1, 6, 2), Child = _code, VerticalAlignment = VerticalAlignment.Center };
        Button Tool(IconKind icon, string tip, Action action) => Ui.Button(null, action, icon, "SmallTool", tip).With(b => b.Focusable = false);
        _place = Tool(IconKind.MarkIn, "Set time from the clips selected on the timeline", table.Place);
        _go = Tool(IconKind.Play, "Show on timeline", table.GoToCurrent);
        _record = Tool(IconKind.Voice, "Record voice-over", () => commands.Run("show-voice"));
        var head = new Plate
        {
            Kind = PlateKind.Section, Height = 28, Padding = new Thickness(8, 0, 5, 0),
            Child = Ui.Columns("Auto,*,Auto,Auto,Auto,Auto", _chip, _title.Margin(8, 0, 8, 0), _length.Margin(0, 0, 6, 0), _go, _place, _record)
        };
        SetDock(head, Dock.Top);
        Children.Add(head);

        if (withFields)
        {
            _speaker = Field("Who speaks", (p, v) => p.Speaker = v, "Who");
            _notes = Field("Notes", (p, v) => p.Notes = v, "Notes");
            var fields = Ui.Columns("*,1.4*", _speaker.Margin(0, 0, 5, 0), _notes).Margin(8, 0, 8, 8);
            SetDock(fields, Dock.Bottom);
            Children.Add(fields);
        }
        Look.SetHint(_text, "Script");
        AutomationProperties.SetName(_text, "Script");
        Connect(_text, (p, v) => p.Script = v, "Script");
        Children.Add(_text.Margin(8, 7, 8, 7));

        Loaded += (_, _) =>
        {
            Attach(false);
            Attach(true);
            Show();
        };
        Unloaded += (_, _) => Attach(false);
    }

    private void Attach(bool isOn)
    {
        if (isOn)
        {
            _table.CurrentChanged += Show;
            _session.Changed += Show;
            _session.SelectionChanged += Show;
        }
        else
        {
            _table.CurrentChanged -= Show;
            _session.Changed -= Show;
            _session.SelectionChanged -= Show;
        }
    }

    private TextBox Field(string hint, Action<RundownSegment, string> set, string name)
    {
        var box = new TextBox();
        Look.SetHint(box, hint);
        AutomationProperties.SetName(box, hint);
        Connect(box, set, name);
        return box;
    }

    private void Connect(TextBox box, Action<RundownSegment, string> set, string step)
    {
        box.TextChanged += (_, _) =>
        {
            if (_isFilling || _part is null)
                return;
            set(_part, box.Text);
            _session.CommitSoon(step);
        };
        box.LostKeyboardFocus += (_, _) => _session.FinishTyping();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape && !(e.Key == Key.Enter && (box != _text || Keyboard.Modifiers.HasFlag(ModifierKeys.Control))))
                return;
            e.Handled = true;
            _session.FinishTyping();
            Left?.Invoke();
        };
    }

    public void Write()
    {
        _text.Focus();
        _text.CaretIndex = _text.Text.Length;
    }

    private void Show()
    {
        var part = _table.Current;
        bool isOther = part != _part;
        if (isOther) _session.FinishTyping();
        _part = part;
        bool isRow = part is { IsBlock: false };
        _isFilling = true;
        foreach (var (box, value) in new[] { (_text, part?.Script), (_speaker, part?.Speaker), (_notes, part?.Notes) })
        {
            if (box is null)
                continue;
            box.IsEnabled = box == _notes ? part is not null : isRow;
            // Never under the user's fingers: it would throw the cursor to the start.
            if (box.Text != (value ?? "") && (isOther || !box.IsKeyboardFocusWithin)) box.Text = value ?? "";
        }
        _isFilling = false;

        _chip.Visibility = part is null ? Visibility.Collapsed : Visibility.Visible;
        _title.Text = part is null ? "" : RundownNames.TitleOf(part);
        _length.Text = "";
        _go.IsEnabled = part is { IsPlaced: true };
        _place.IsEnabled = isRow && _table.HasStretch;
        _record.IsEnabled = part is { IsBlock: false, Kind: not (SegmentKind.Soundbite or SegmentKind.NaturalSound) };
        if (part is null)
            return;
        _code.Text = RundownNames.CodeOf(part.Kind);
        _chip.Background = Bevel.Of(Palette.Of(part.Kind).Color).Body;
        if (part.WordCount == 0)
            return;
        double seconds = part.ReadingSeconds(_session.Project.Story.WordsPerMinute), over = part.PlannedSeconds > 0 ? seconds - part.PlannedSeconds : 0;
        bool isLong = over > Math.Max(1, part.PlannedSeconds * 0.1);
        _length.Text = $"{part.WordCount} words · {TimeCode.FormatShort(seconds)}" + (isLong ? $" · {TimeCode.FormatShort(over)} over" : "");
        _length.Foreground = isLong ? Palette.Warn : Palette.TextSoft;
    }
}
