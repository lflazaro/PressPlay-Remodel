using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PressPlay.Commands;
using PressPlay.Controls;
using PressPlay.Models;
using PressPlay.Themes;
using PressPlay.Timeline;

namespace PressPlay.Views.Outline;

public sealed partial class OutlineTable
{
    private enum Grab { None, Edge, Rows, Sweep }

    private Grab _grab;
    private Point _pressed;
    private OutlineColumn? _edge;
    private double _edgeWidth;
    private bool _hasMoved, _wasChosen;

    /// <summary>Block whose arrow has been pressed: it folds on letting go, because it could also be dragged from there.</summary>
    private RundownSegment? _folding;

    /// <summary>Row before which the dragged ones would go, and row that something is held over; −1 for none.</summary>
    private int _drop = -1, _over = -1;

    private readonly DispatcherTimer _drift = new() { Interval = TimeSpan.FromMilliseconds(40) }, _hover = new() { Interval = TimeSpan.FromMilliseconds(550) };
    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse, HorizontalOffset = 4, VerticalOffset = 4, MaxWidth = 380 };
    private (int, OutlineField) _hovered = (-1, default);

    // ── Keys ────────────────────────────────────────────────────────────────

    /// <summary>The space bar and what isn't here go on meaning the same as in the rest of the program.</summary>
    private bool Owns(Shortcut s)
    {
        var (key, with) = (s.Key, s.Modifiers);
        if (key == Key.Space)
            return false;
        if (with == ModifierKeys.Alt)
            return key is Key.Up or Key.Down;
        if (with.HasFlag(ModifierKeys.Control))
            return key is Key.C or Key.X or Key.V or Key.D or Key.A && with == ModifierKeys.Control || key is Key.Home or Key.End or Key.Enter or Key.Delete;
        if (key is Key.Left or Key.Right)
            return !_isCompact || Current is { IsBlock: true };
        return key is Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Enter or Key.F2 or Key.Insert or Key.Delete or Key.Back or Key.Tab || !_isCompact && s.IsTyping;
    }

    private void ConnectKeys()
    {
        _body.KeyDown += OnKey;
        _body.TextInput += (_, e) =>
        {
            if (_isCompact || e.Text.Length == 0 || char.IsControl(e.Text[0]) || e.Text == " ")
                return;
            e.Handled = true;
            BeginEdit(e.Text);
        };
        _body.GotKeyboardFocus += (_, _) =>
        {
            if (_index < 0 && _rows.Count > 0) Select(0);
            Paint();
        };
        _body.LostKeyboardFocus += (_, _) => Paint();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var with = Keyboard.Modifiers;
        bool control = with.HasFlag(ModifierKeys.Control), shift = with.HasFlag(ModifierKeys.Shift), alt = with.HasFlag(ModifierKeys.Alt);
        int page = Math.Max(1, (int)(_body.ActualHeight / RowHeight) - 1);
        e.Handled = true;
        switch (key)
        {
            case Key.Up when alt: Nudge(false); break;
            case Key.Down when alt: Nudge(true); break;
            case Key.Up: Step(-1, shift); break;
            case Key.Down: Step(1, shift); break;
            case Key.PageUp: Step(-page, shift); break;
            case Key.PageDown: Step(page, shift); break;
            case Key.Home when control || _isCompact: Select(0, shift); break;
            case Key.End when control || _isCompact: Select(_rows.Count - 1, shift); break;
            case Key.Home: GoTo(Seen.First().Field); break;
            case Key.End: GoTo(Seen.Last().Field); break;
            case Key.Left or Key.Right when _isCompact:
                if (Current is { IsBlock: true } block) Fold(block, key == Key.Left);
                else e.Handled = false;
                break;
            case Key.Left or Key.Right: StepAcross(key == Key.Left ? -1 : 1); break;
            case Key.Tab when !_isCompact: NextCell(shift ? -1 : 1); break;
            case Key.Enter when control: ScriptRequested?.Invoke(); break;
            case Key.Enter or Key.F2: BeginEdit(null); break;
            case Key.Insert: AddRow(shift); break;
            case Key.Delete when control: Remove(); break;
            case Key.Delete or Key.Back: Clear(); break;
            case Key.C when control: Copy(); break;
            case Key.X when control: Cut(); break;
            case Key.V when control: Paste(); break;
            case Key.D when control: Duplicate(); break;
            case Key.A when control: SelectAll(_rows.Select(r => r.Part), Current); break;
            case Key.Apps: OpenMenu(true); break;
            case Key.F10 when shift: OpenMenu(true); break;
            default: e.Handled = false; break;
        }
    }

    private void Step(int by, bool extend)
    {
        int last = extend ? _rows.Count - 1 : _rows.Count, from = _isOnNew ? _rows.Count : _index;
        Select(Math.Clamp(from + by, 0, Math.Max(0, last)), extend);
    }

    private void GoTo(OutlineField field)
    {
        _field = field;
        Reveal();
        TellCurrent();
    }

    private void StepAcross(int by)
    {
        var seen = Seen.ToList();
        int at = seen.FindIndex(c => c.Field == _field);
        GoTo(seen[Math.Clamp(at + by, 0, seen.Count - 1)].Field);
    }

    /// <summary>The next cell that can be written, going on in the next row.</summary>
    private void NextCell(int by)
    {
        var cells = Seen.Where(c => c.IsWritten || c.IsListed).Select(c => c.Field).ToList();
        int at = cells.IndexOf(_field), row = _isOnNew ? _rows.Count : _index;
        if (at < 0) at = by > 0 ? -1 : 0;
        at += by;
        if (at < 0 || at >= cells.Count)
        {
            if (row + by < 0 || row + by > _rows.Count)
                return;
            _field = by > 0 ? cells[0] : cells[^1];
            Select(row + by);
        }
        else
            GoTo(cells[at]);
    }

    // ── Mouse ───────────────────────────────────────────────────────────────

    private void ConnectMouse()
    {
        _head.MouseMove += (_, e) => OnHeadMove(e.GetPosition(_head));
        _head.MouseLeftButtonDown += OnHeadDown;
        _head.MouseLeftButtonUp += (_, _) => _head.ReleaseMouseCapture();
        _head.LostMouseCapture += (_, _) =>
        {
            if (_edge is not null && !_isCompact) KeepColumns();
            (_grab, _edge) = (Grab.None, null);
        };
        _head.MouseRightButtonUp += (_, _) => OpenColumnsMenu(_head);

        _body.MouseLeftButtonDown += OnDown;
        _body.MouseMove += OnMove;
        _body.MouseLeftButtonUp += OnUp;
        _body.LostMouseCapture += (_, _) =>
        {
            _drift.Stop();
            (_grab, _drop) = (Grab.None, -1);
            Paint();
        };
        _body.MouseRightButtonDown += OnRightDown;
        _body.MouseRightButtonUp += (_, _) => OpenMenu(false);
        _body.MouseLeave += (_, _) => Hover(-1, null);
        _drift.Tick += (_, _) => Drift();
        _hover.Tick += (_, _) => ShowTip();
        MouseWheel += (_, e) =>
        {
            e.Handled = true;
            Hover(-1, null);
            double by = -e.Delta / 120.0 * 3 * RowHeight;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) ScrollTo(_x + by, _y);
            else ScrollTo(_x, _y + by);
        };

        _body.DragOver += (_, e) =>
        {
            e.Handled = true;
            int at = TimelineDrag.In(e.Data) is MediaDrag ? At(e.GetPosition(_body)).Index : -1;
            if (at >= 0 && at < _rows.Count && _rows[at].Part.IsBlock) at = -1;
            e.Effects = at >= 0 ? DragDropEffects.Copy : DragDropEffects.None;
            if (_over == at)
                return;
            _over = at;
            Paint();
        };
        _body.DragLeave += (_, _) =>
        {
            _over = -1;
            Paint();
        };
        _body.Drop += (_, e) =>
        {
            e.Handled = true;
            (int at, _over) = (_over, -1);
            if (at >= 0 && TimelineDrag.In(e.Data) is MediaDrag media) Give(at, media);
            Paint();
        };
        Unloaded += (_, _) => Hover(-1, null);
    }

    private OutlineColumn? EdgeAt(double x) => _isCompact ? null : Seen.LastOrDefault(c => Math.Abs(LeftOf(c) + c.Actual - x) < 5 && (IsStill(c) || LeftOf(c) + c.Actual > _frozen + 1));

    private void OnHeadMove(Point p)
    {
        if (_grab == Grab.Edge && _edge is not null)
        {
            _edge.Width = Math.Clamp(_edgeWidth + p.X - _pressed.X, _edge.Least, 900);
            Arrange();
            return;
        }
        _head.Cursor = EdgeAt(p.X) is null ? null : Cursors.SizeWE;
    }

    private void OnHeadDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        EndEdit(true);
        var p = e.GetPosition(_head);
        if (EdgeAt(p.X) is not { } column)
            return;
        if (e.ClickCount == 2)
        {
            // As wide as the longest thing in it.
            column.Width = Math.Clamp(_rows.Select(r => r.Part.IsBlock && column.IsText ? 0 : Words(column.Field == OutlineField.Start ? StartOf(r.Line) : r.Cell(column.Field).Text, column.Field == OutlineField.Title ? Ink.Strong : Ink.Plain, Palette.Text).Width).DefaultIfEmpty(0).Max() + (column.Field is OutlineField.Title or OutlineField.Status ? 34 : 18), column.Least, 520);
            KeepColumns();
            Arrange();
            return;
        }
        (_grab, _edge, _edgeWidth, _pressed) = (Grab.Edge, column, column.Actual, p);
        _head.CaptureMouse();
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Hover(-1, null);
        EndEdit(true);
        var p = e.GetPosition(_body);
        var (index, column) = At(p);
        _body.Focus();
        if (index < 0)
            return;
        bool wasCurrent = index == (_isOnNew ? _rows.Count : _index) && (_isCompact || column?.Field == _field);
        if (column is not null) _field = column.Field;

        if (index == _rows.Count)
        {
            Select(index);
            if (e.ClickCount == 2 || column?.Field == OutlineField.Number) BeginEdit(null);
            return;
        }
        var part = _rows[index].Part;
        if (part.IsBlock && column?.Field == OutlineField.Number)
        {
            Select(index);
            (_grab, _pressed, _hasMoved, _wasChosen, _folding) = (Grab.Rows, p, false, false, part);
            _body.CaptureMouse();
            return;
        }
        if (e.ClickCount == 2)
        {
            Open(part, column);
            return;
        }

        var keys = Keyboard.Modifiers;
        _wasChosen = _chosen.Contains(part.Id) && _chosen.Count > 1;
        if (keys.HasFlag(ModifierKeys.Shift)) Select(index, true);
        else if (keys.HasFlag(ModifierKeys.Control)) Toggle(index);
        // A press on one of several chosen rows may be the start of dragging them all.
        else if (!_wasChosen) Select(index);
        else MakeCurrent(index);

        // A second press on a lamp or a type opens its list.
        if (column is { IsListed: true } && keys == ModifierKeys.None && (wasCurrent || column.Field == OutlineField.Status && column.Actual < 50))
        {
            OpenList(column);
            return;
        }
        (_grab, _pressed, _hasMoved, _folding) = (_isCompact || column?.Field == OutlineField.Number ? Grab.Rows : Grab.Sweep, p, false, null);
        _body.CaptureMouse();
    }

    private void Toggle(int index)
    {
        var id = _rows[index].Part.Id;
        if (_chosen.Contains(id) && _chosen.Count > 1) _chosen.Remove(id);
        else _chosen.Add(id);
        _anchor = id;
        MakeCurrent(index);
    }

    /// <summary>Works on another row without changing which ones are chosen.</summary>
    private void MakeCurrent(int index)
    {
        (_isOnNew, _index, _current) = (false, index, _rows[index].Part.Id);
        Paint();
        TellCurrent();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(_body);
        if (_grab == Grab.None)
        {
            var (index, column) = At(p);
            _body.Cursor = !_isCompact && column?.Field == OutlineField.Number && index >= 0 && index < _rows.Count ? Cursors.SizeNS : null;
            Hover(index, column);
            return;
        }
        if (!_hasMoved && Math.Abs(p.Y - _pressed.Y) < 5)
            return;
        _hasMoved = true;
        if (p.Y < 0 || p.Y > _body.ActualHeight) _drift.Start();
        else _drift.Stop();
        Follow(p);
    }

    private void Follow(Point p)
    {
        double y = Math.Clamp(p.Y, 0, Math.Max(0, _body.ActualHeight - 1)) + _y;
        if (_grab == Grab.Sweep)
        {
            int index = Math.Clamp((int)(y / RowHeight), 0, Math.Max(0, _rows.Count - 1));
            if (index != _index) Select(index, true);
            return;
        }
        int at = Math.Clamp((int)Math.Round(y / RowHeight), 0, _rows.Count);
        int fits = PlaceOf(_session.Outline.Fit(_session.Outline.Whole(Chosen), RowOf(at)));
        if (fits == _drop)
            return;
        _drop = fits;
        Paint();
    }

    /// <summary>From places among the rows in sight to places in the outline, which also counts those of the folded blocks, and back.</summary>
    private int RowOf(int seen) => seen >= _rows.Count ? Project.Rundown.Count : Project.Rundown.IndexOf(_rows[seen].Part);

    private int PlaceOf(int row) => row >= Project.Rundown.Count ? _rows.Count : _rows.TakeWhile(r => Project.Rundown.IndexOf(r.Part) < row).Count();

    /// <summary>With the mouse beyond an edge, the sheet moves along.</summary>
    private void Drift()
    {
        var p = Mouse.GetPosition(_body);
        double before = _y;
        _y += p.Y < 0 ? -RowHeight / 2 : p.Y > _body.ActualHeight ? RowHeight / 2 : 0;
        Arrange();
        if (_y != before) Follow(p);
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_grab == Grab.None)
            return;
        e.Handled = true;
        var (grab, drop, moved) = (_grab, _drop, _hasMoved);
        _body.ReleaseMouseCapture();
        if (grab == Grab.Rows && moved && drop >= 0)
        {
            var moving = Chosen;
            var current = Current;
            if (!_session.Outline.Move(moving, RowOf(drop)))
                return;
            _session.Commit("Move rows");
            SelectAll(moving, current);
        }
        else if (!moved && _folding is { } block)
            Fold(block, !_folded.Contains(block.Id));
        else if (!moved && _wasChosen && Keyboard.Modifiers == ModifierKeys.None)
            Select(_index);
    }

    private void OnRightDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        EndEdit(true);
        var (index, column) = At(e.GetPosition(_body));
        _body.Focus();
        if (index < 0)
            return;
        if (column is not null) _field = column.Field;
        if (index >= _rows.Count || !_chosen.Contains(_rows[index].Part.Id)) Select(index);
        else MakeCurrent(index);
    }

    // ── What doesn't fit in its cell ────────────────────────────────────────

    private void Hover(int index, OutlineColumn? column)
    {
        var at = (index, column?.Field ?? default);
        if (at == _hovered && index >= 0)
            return;
        _hovered = at;
        _tip.IsOpen = false;
        _hover.Stop();
        if (index >= 0 && index < _rows.Count && column is not null) _hover.Start();
    }

    private void ShowTip()
    {
        _hover.Stop();
        var (index, field) = _hovered;
        if (index < 0 || index >= _rows.Count || !_body.IsMouseOver || ColumnOf(field) is not { } column || TipOf(_rows[index], column) is not { Length: > 0 } text)
            return;
        _tip.Content = Ui.Text(text, wraps: true).With(t => t.Foreground = System.Windows.Media.Brushes.Black);
        _tip.PlacementTarget = _body;
        _tip.IsOpen = true;
    }

    private string TipOf(Row row, OutlineColumn column)
    {
        var part = row.Part;
        var text = column.Field == OutlineField.Start ? StartOf(row.Line) : row.Cell(column.Field).Text;
        switch (column.Field)
        {
            case OutlineField.Kind when !part.IsBlock: return RundownNames.NameOf(part.Kind);
            case OutlineField.Status when column.Actual < 50 && !part.IsBlock: return part.IsFloated ? "Floated" : RundownNames.NameOf(part.Status);
            case OutlineField.Planned when row.Line.IsLong: return $"Planned {TimeCode.FormatShort(row.Line.Planned)}";
            case OutlineField.Title when part.Script.Trim().Length > 0: return part.Script.Trim() is { Length: > 420 } script ? script[..420] + "…" : part.Script.Trim();
        }
        return column.IsText || column.Field == OutlineField.Title ? Words(text, Ink.Strong, Palette.Text).Width > column.Actual - 14 || text.Contains('\n') ? text : "" : "";
    }
}
