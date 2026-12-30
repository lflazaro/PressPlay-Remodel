using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PressPlay.Commands;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Serialization;
using PressPlay.Themes;
using PressPlay.Timeline;

namespace PressPlay.Views.Outline;

public sealed partial class OutlineTable
{
    /// <summary>The box that opens over a cell to write in it. All that it can use is its own.</summary>
    private sealed class CellBox : TextBox, IOwnKeys
    {
        public CellBox() => SetResourceReference(StyleProperty, typeof(TextBox));

        public bool Owns(Shortcut key) => key.IsTyping || key.IsEditing || key.Key is Key.Enter or Key.Escape or Key.Tab or Key.Up or Key.Down;
    }

    private const string Format = "PressPlay.Outline";

    private readonly CellBox _box = new() { Visibility = Visibility.Collapsed, FontSize = 12, Padding = new Thickness(4, 1, 4, 1), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 190 };
    private (Guid Id, OutlineField Field)? _editing;

    /// <summary>Editing began by typing: the arrows go on to another cell instead of moving inside the text.</summary>
    private bool _isQuick;

    // ── Writing in a cell ───────────────────────────────────────────────────

    private void MakeEditor()
    {
        _desk.Children.Add(_box);
        _box.LostKeyboardFocus += (_, _) =>
        {
            // Its own menu, to paste for example, isn't leaving.
            if (_box.ContextMenu?.IsOpen != true) EndEdit(true);
        };
        _box.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
            e.Handled = true;
            switch (key)
            {
                case Key.Enter when (alt || shift) && ColumnOf(_field) is { IsText: true }:
                    _box.SelectedText = "\n";
                    _box.CaretIndex += 1;
                    break;
                case Key.Enter: Leave(() => Step(1, false)); break;
                case Key.Tab when _isCompact: Leave(() => { }); break;
                case Key.Tab: Leave(() => NextCell(shift ? -1 : 1)); break;
                case Key.Escape: Leave(() => { }, false); break;
                case Key.Up or Key.Down when _isQuick: Leave(() => Step(key == Key.Up ? -1 : 1, false)); break;
                case Key.Left or Key.Right when _isQuick && !shift && Keyboard.Modifiers == ModifierKeys.None: Leave(() => StepAcross(key == Key.Left ? -1 : 1)); break;
                default: e.Handled = false; break;
            }
        };
    }

    private void Leave(Action then, bool keep = true)
    {
        EndEdit(keep);
        _body.Focus();
        then();
    }

    /// <summary>Opens the current cell. With <paramref name="typed"/>, what is typed takes the place of what there was.</summary>
    internal void BeginEdit(string? typed)
    {
        EndEdit(true);
        if (_isOnNew || _rows.Count == 0)
        {
            AddRow(field: ColumnOf(_field) is { IsWritten: true } ? _field : OutlineField.Title, typed: typed);
            return;
        }
        if (Current is not { } part)
            return;
        if (part.IsBlock && _field is not (OutlineField.Title or OutlineField.Notes) || ColumnOf(_field) is not { } column || !column.IsWritten && !column.IsListed)
        {
            _field = OutlineField.Title;
            column = ColumnOf(_field)!;
        }
        if (column.IsListed)
        {
            if (typed is null) OpenList(column);
            else ChooseByLetter(column, typed);
            return;
        }
        _editing = (part.Id, column.Field);
        _isQuick = typed is not null;
        _box.AcceptsReturn = false;
        _box.TextWrapping = column.IsText || column.Field == OutlineField.Title ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _box.Text = typed ?? Given(part, column.Field);
        AutomationProperties.SetName(_box, column.Name);
        Reveal();
        PlaceEditor();
        _box.Visibility = Visibility.Visible;
        _box.UpdateLayout();
        _box.Focus();
        if (typed is null) _box.SelectAll();
        else _box.CaretIndex = _box.Text.Length;
        _body.InvalidateVisual();
    }

    private void PlaceEditor()
    {
        if (_editing is not { } editing || ColumnOf(editing.Field) is not { } column || _rows.FindIndex(r => r.Part.Id == editing.Id) is not (>= 0 and var index))
            return;
        var cell = CellOf(index, column);
        // A narrow column isn't enough to write in.
        double width = column.IsFigure ? Math.Max(cell.Width, 58) : Math.Max(cell.Width, Math.Min(230, _body.ActualWidth)), left = Math.Clamp(cell.X, 0, Math.Max(0, _body.ActualWidth - width));
        (_box.Width, _box.MinHeight) = (width + 1, RowHeight + 1);
        Canvas.SetLeft(_box, left - 1);
        Canvas.SetTop(_box, cell.Y - 1);
    }

    private void EndEdit(bool keep)
    {
        if (_editing is not { } editing)
            return;
        _editing = null;
        var text = _box.Text;
        bool hadKeys = _box.IsKeyboardFocusWithin;
        _box.Visibility = Visibility.Collapsed;
        if (hadKeys) _body.Focus();
        if (keep && Project.Rundown.FirstOrDefault(p => p.Id == editing.Id) is { } part) Take(part, editing.Field, text);
        _body.InvalidateVisual();
    }

    /// <summary>What the user has written in a cell, without what has been worked out.</summary>
    private static string Given(RundownSegment part, OutlineField field) => field switch
    {
        OutlineField.Title => part.Title,
        OutlineField.Planned => part.PlannedSeconds > 0 ? TimeCode.FormatShort(part.PlannedSeconds) : "",
        OutlineField.Pictures => part.Pictures,
        OutlineField.Graphics => part.Graphics,
        OutlineField.OutWords => part.OutWords,
        OutlineField.Speaker => part.Speaker,
        OutlineField.Notes => part.Notes,
        _ => ""
    };

    private void Take(RundownSegment part, OutlineField field, string text)
    {
        text = text.Trim();
        switch (field)
        {
            case OutlineField.Title: part.Title = text; break;
            case OutlineField.Planned when TimeCode.TryParseLength(MinutesOf(text), out double seconds): part.PlannedSeconds = Math.Min(seconds, 24 * 3600); break;
            case OutlineField.Pictures: part.Pictures = text; break;
            case OutlineField.Graphics: part.Graphics = text; break;
            case OutlineField.OutWords: part.OutWords = text; break;
            case OutlineField.Speaker: part.Speaker = text; break;
            case OutlineField.Notes: part.Notes = text; break;
        }
        _session.Commit($"Edit {RundownSheet.NameOf(field).ToLowerInvariant()}");
    }

    /// <summary>In an outline 1.30 is a minute and a half: nobody plans hundredths of a second.</summary>
    private static string MinutesOf(string text) => text.Length > 3 && text[^3] is '.' or ',' && text.Count(c => !char.IsAsciiDigit(c)) == 1 ? $"{text[..^3]}:{text[^2..]}" : text;

    // ── Cells with a list ───────────────────────────────────────────────────

    /// <summary>The next kind or state whose name begins with a letter.</summary>
    private void ChooseByLetter(OutlineColumn column, string letter)
    {
        if (Current is not { IsBlock: false } part)
            return;
        bool Begins(string name) => name.StartsWith(letter, StringComparison.CurrentCultureIgnoreCase);
        T? Next<T>(IReadOnlyList<T> all, T now, Func<T, string> name) where T : struct
        {
            int from = all.ToList().IndexOf(now);
            for (int i = 1; i <= all.Count; i++)
                if (Begins(name(all[(from + i) % all.Count])))
                    return all[(from + i) % all.Count];
            return null;
        }
        if (column.Field == OutlineField.Kind && Next(RundownNames.Kinds, part.Kind, RundownNames.CodeOf) is { } kind) SetKind(kind);
        else if (column.Field == OutlineField.Status && Next(Enum.GetValues<SegmentStatus>(), part.Status, RundownNames.NameOf) is { } status) SetStatus(status);
    }

    private void OpenList(OutlineColumn column)
    {
        if (Current is not { IsBlock: false })
            return;
        var menu = new ContextMenu { PlacementTarget = _body, Placement = PlacementMode.Bottom, PlacementRectangle = CellOf(_index, column) };
        foreach (var item in column.Field == OutlineField.Kind ? KindEntries() : StatusEntries()) menu.Items.Add(item);
        menu.IsOpen = true;
    }

    private IEnumerable<MenuItem> KindEntries() => RundownNames.Kinds.Select(kind => Entry(RundownNames.NameOf(kind), RundownNames.IconOf(kind), () => SetKind(kind), RundownNames.CodeOf(kind), Current?.Kind == kind));

    private IEnumerable<MenuItem> StatusEntries() => Enum.GetValues<SegmentStatus>().Select(status => Entry(RundownNames.NameOf(status), IconKind.None, () => SetStatus(status), isOn: Current?.Status == status));

    private static MenuItem Entry(string name, IconKind icon, Action action, string keys = "", bool isOn = false, bool isEnabled = true)
    {
        var item = new MenuItem { Header = name, InputGestureText = keys, IsChecked = isOn, IsEnabled = isEnabled };
        Look.SetIcon(item, icon);
        item.Click += (_, _) => action();
        return item;
    }

    private void Change(string step, Action<RundownSegment> change)
    {
        foreach (var part in Chosen.Where(p => !p.IsBlock)) change(part);
        _session.Commit(step);
    }

    public void SetKind(SegmentKind kind) => Change("Type of row", p => p.Kind = kind);

    public void SetStatus(SegmentStatus status) => Change("Status", p => p.Status = status);

    public bool IsFloated => Current is { IsFloated: true };

    /// <summary>Leaves the rows out of the piece without taking them away, or puts them back.</summary>
    public void Float()
    {
        bool isOut = !IsFloated;
        Change(isOut ? "Float" : "Unfloat", p => p.IsFloated = isOut);
    }

    // ── Rows ────────────────────────────────────────────────────────────────

    /// <summary>Adds a row of the kind that usually comes next.</summary>
    public void AddRow(bool above = false, OutlineField field = OutlineField.Title, string? typed = null) =>
        Add(_session.Outline.KindAfter(_isOnNew ? Project.Rundown.LastOrDefault() : Current), above, field, typed);

    /// <summary>Adds a row after the current one, ready to be written.</summary>
    public void Add(SegmentKind kind, bool above = false, OutlineField field = OutlineField.Title, string? typed = null)
    {
        EndEdit(true);
        var part = _session.Outline.Add(kind, _isOnNew ? null : Current, above);
        _session.Commit(kind == SegmentKind.Block ? "Add block" : "Add row");
        Refresh();
        _field = field;
        Show(part);
        _body.Focus();
        BeginEdit(typed);
    }

    public void Duplicate()
    {
        if (Chosen.Count == 0)
            return;
        var copies = _session.Outline.Duplicate(Chosen);
        _session.Commit("Duplicate rows");
        SelectAll(copies);
    }

    public void Remove()
    {
        var gone = Chosen;
        if (gone.Count == 0)
            return;
        // A folded block goes with what it hides; an open one leaves its rows to the block before it.
        _session.Outline.Remove(gone.SelectMany(p => _folded.Contains(p.Id) ? _session.Outline.HeldBy(p).Prepend(p) : new[] { p }));
        _session.Commit(gone.Count == 1 ? "Delete row" : "Delete rows");
        _chosen.Clear();
        Refresh();
    }

    /// <summary>The Delete key: the rows if they are chosen whole, and otherwise what the cell says.</summary>
    private void Clear()
    {
        if (Current is not { } part)
            return;
        if (_isCompact || _chosen.Count > 1 || _field is OutlineField.Number or OutlineField.Kind || part.IsBlock && _field != OutlineField.Title)
            Remove();
        else if (_field == OutlineField.Status) SetStatus(SegmentStatus.ToDo);
        else if (ColumnOf(_field) is { IsWritten: true }) Take(part, _field, "");
    }

    public void Nudge(bool down)
    {
        var moving = Chosen;
        var current = Current;
        if (moving.Count == 0 || !_session.Outline.Nudge(moving, down))
            return;
        _session.Commit(down ? "Move down" : "Move up");
        SelectAll(moving, current);
    }

    /// <summary>A clip dropped on a row is what will be seen in it.</summary>
    private void Give(int index, MediaDrag media)
    {
        if (media.Clips.Count == 0)
            return;
        var part = index < _rows.Count ? _rows[index].Part : _session.Outline.Add(media.Clips[0].Speaker.Length > 0 ? SegmentKind.Soundbite : SegmentKind.VoiceOver, null);
        var names = media.Clips.Select(c => System.IO.Path.GetFileNameWithoutExtension(c.DisplayName));
        part.Pictures = string.Join(", ", (part.Pictures.Trim().Length > 0 ? new[] { part.Pictures.Trim() } : Array.Empty<string>()).Concat(names).Distinct());
        if (media.Clips.Count == 1)
        {
            if (part.Speaker.Length == 0 && part.Kind == SegmentKind.Soundbite) part.Speaker = media.Clips[0].Speaker;
            if (part is { PlannedSeconds: <= 0, Script.Length: 0 } && media is { From: { } from, To: { } to } && to > from) part.PlannedSeconds = Math.Round(to - from);
        }
        _session.Commit("Give pictures to a row");
        Show(part);
    }

    // ── The clipboard ───────────────────────────────────────────────────────

    private DataObject DataOf(IReadOnlyList<RundownSegment> parts)
    {
        var wanted = parts.ToHashSet();
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, RundownSheet.Write(Project, _times.Lines.Where(l => wanted.Contains(l.Part))));
        data.SetData(Format, JsonSerializer.Serialize(parts, ProjectJson.Full));
        return data;
    }

    public bool Copy()
    {
        var parts = _session.Outline.Whole(Chosen);
        if (parts.Count == 0)
            return false;
        try
        {
            Clipboard.SetDataObject(DataOf(parts), true);
            return true;
        }
        catch (ExternalException)
        {
            _session.Notify(Common.TextClipboard.Busy, NoticeKind.Warning);
            return false;
        }
    }

    public void Cut()
    {
        if (Copy()) Remove();
    }

    public void Paste()
    {
        try
        {
            if (Clipboard.GetDataObject() is { } data) Paste(data);
        }
        catch (ExternalException)
        {
            _session.Notify(Common.TextClipboard.Busy, NoticeKind.Warning);
        }
    }

    /// <summary>Rows of an outline, of a spreadsheet, or a script.</summary>
    internal void Paste(IDataObject data)
    {
        var text = data.GetData(DataFormats.UnicodeText) as string ?? "";
        List<RundownSegment> parts;
        if (data.GetData(Format) is string own && JsonSerializer.Deserialize<List<RundownSegment>>(own, ProjectJson.Full) is { Count: > 0 } rows)
            // What was cut comes back as it was; what was copied is something new.
            parts = rows.Select(r => Project.Rundown.Any(p => p.Id == r.Id) ? r.Copy() : r).ToList();
        else if (text.Contains('\t')) parts = RundownSheet.Read(RundownSheet.CellsOf(text));
        else if (!_isCompact && Current is { } part && ColumnOf(_field) is { IsWritten: true } && text.Trim() is { Length: > 0 } line && !line.Contains('\n'))
        {
            Take(part, _field, line);
            return;
        }
        else parts = RundownText.Parse(text);
        AddAll(parts, "Paste rows");
    }

    /// <summary>Adds rows brought from somewhere else after the current one.</summary>
    internal void AddAll(IReadOnlyList<RundownSegment> parts, string step)
    {
        if (parts.Count == 0)
        {
            _session.Notify("Copy rows, a spreadsheet or a script first.");
            return;
        }
        _session.Outline.Insert(parts, _isOnNew ? null : Current);
        _session.Commit(step);
        SelectAll(parts);
        if (parts.Count > 1) _session.Notify($"{parts.Count} rows added.", NoticeKind.Good, "Undo", () => _session.UndoStep());
    }

    // ── The timeline ────────────────────────────────────────────────────────

    public bool HasStretch => _session.Selection.Count > 0 || Project is { MarkIn: { } from, MarkOut: { } to } && to > from;

    /// <summary>The row covers the clips that are selected or, if there are none, what is between the in and out points.</summary>
    public void Place()
    {
        if (Current is not { IsBlock: false } part)
            return;
        var clips = _session.Selection;
        if (clips.Count > 0) OutlineEditor.Place(part, clips.Min(c => c.Position), clips.Max(c => c.EndPosition));
        else if (Project is { MarkIn: { } from, MarkOut: { } to } && to > from) OutlineEditor.Place(part, from, to);
        else
        {
            _session.Notify("Select its clips on the timeline, or mark in and out.");
            return;
        }
        _session.Commit("Set time from the timeline");
    }

    public void Unplace()
    {
        foreach (var part in Chosen) OutlineEditor.Unplace(part);
        _session.Commit("Take off the timeline");
    }

    public void LayOut()
    {
        _session.Outline.LayOut();
        _session.Commit("Lay the outline out");
    }

    public void GoToCurrent()
    {
        if (Current is not { } part)
            return;
        var placed = part.IsBlock ? _session.Outline.HeldBy(part).FirstOrDefault(p => p.IsPlaced) : part;
        if (placed is { IsPlaced: true }) GoRequested?.Invoke(placed.StartFrame!.Value);
        else _session.Notify("Not on the timeline yet.");
    }

    /// <summary>A double click: the text of a cell, or else its moment on the timeline.</summary>
    private void Open(RundownSegment part, OutlineColumn? column)
    {
        if (column is { Field: OutlineField.Number or OutlineField.Actual or OutlineField.Start } && !part.IsBlock) GoToCurrent();
        else if (column is not { IsListed: true }) BeginEdit(null);
        else if (!part.IsBlock) OpenList(column);
    }

    // ── Menus ───────────────────────────────────────────────────────────────

    private void OpenMenu(bool atCell)
    {
        var part = Current;
        bool isRow = part is { IsBlock: false };
        var menu = new ContextMenu();
        void Add(string name, IconKind icon, Action action, string keys = "", bool isEnabled = true, bool isOn = false) => menu.Items.Add(Entry(name, icon, action, keys, isOn, isEnabled));
        void Cut() => menu.Items.Add(new Separator());
        void Sub(string name, IconKind icon, IEnumerable<MenuItem> entries)
        {
            var sub = new MenuItem { Header = name, IsEnabled = isRow };
            Look.SetIcon(sub, icon);
            foreach (var entry in entries) sub.Items.Add(entry);
            menu.Items.Add(sub);
        }
        Add("Insert row", IconKind.RowAdd, () => AddRow(), "Ins");
        Add("Insert row above", IconKind.None, () => AddRow(true), "Shift+Ins", part is not null);
        Add("Insert block", IconKind.RowBlock, () => this.Add(SegmentKind.Block));
        Cut();
        Sub("Type", part is null ? IconKind.None : RundownNames.IconOf(part.Kind), KindEntries());
        Sub("Status", IconKind.Done, StatusEntries());
        Add("Float", IconKind.Float, Float, isEnabled: isRow, isOn: IsFloated);
        Cut();
        Add("Cut", IconKind.Cut, this.Cut, "Ctrl+X", part is not null);
        Add("Copy", IconKind.Copy, () => Copy(), "Ctrl+C", part is not null);
        Add("Paste", IconKind.Paste, Paste, "Ctrl+V");
        Add("Duplicate", IconKind.Duplicate, Duplicate, "Ctrl+D", part is not null);
        Cut();
        Add("Move up", IconKind.RowUp, () => Nudge(false), "Alt+↑", part is not null);
        Add("Move down", IconKind.RowDown, () => Nudge(true), "Alt+↓", part is not null);
        Cut();
        Add("Show on timeline", IconKind.Play, GoToCurrent, isEnabled: part is { IsPlaced: true } or { IsBlock: true });
        Add("Set time from selection", IconKind.MarkIn, Place, isEnabled: isRow && HasStretch);
        Add("Take off timeline", IconKind.ClearMarks, Unplace, isEnabled: part is { IsPlaced: true });
        Add("Record voice-over", IconKind.Voice, () => _commands.Run("show-voice"), isEnabled: isRow);
        Cut();
        Add("Delete", IconKind.Trash, Remove, "Ctrl+Del", part is not null);
        if (atCell && _index >= 0)
            (menu.PlacementTarget, menu.Placement, menu.PlacementRectangle) = (_body, PlacementMode.Bottom, CellOf(_index, ColumnOf(_field) ?? _columns[0]));
        menu.IsOpen = true;
    }

    /// <summary>Which columns are seen.</summary>
    public void OpenColumnsMenu(UIElement target)
    {
        if (_isCompact)
            return;
        var menu = new ContextMenu { PlacementTarget = target, Placement = target == _head ? PlacementMode.MousePoint : PlacementMode.Bottom };
        foreach (var column in _columns.Where(c => c.Field is not (OutlineField.Number or OutlineField.Title)))
        {
            var item = Entry(column.Name, IconKind.None, () =>
            {
                column.IsVisible = !column.IsVisible;
                KeepColumns();
                Arrange();
            }, isOn: column.IsVisible);
            item.StaysOpenOnClick = true;
            item.IsCheckable = true;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Entry("Reset columns", IconKind.Reset, () =>
        {
            foreach (var column in _columns) (column.IsVisible, column.Width) = (true, column.Usual);
            KeepColumns();
            Arrange();
        }));
        menu.IsOpen = true;
    }

    /// <summary>The column in use.</summary>
    internal OutlineField LastField => _field;

    public void Focus(OutlineField field)
    {
        _field = field;
        _body.Focus();
        Paint();
    }
}
