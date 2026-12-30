using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PressPlay.Commands;
using PressPlay.Editing;
using PressPlay.Models;
using PressPlay.Playback;

namespace PressPlay.Views.Outline;

/// <summary>
/// The step outline (escaleta) as a sheet: a row for each part, headings of blocks with their subtotal, and cells that
/// are written straight on it as in a spreadsheet. What nobody has written is taken from the timeline.
/// </summary>
public sealed partial class OutlineTable : Grid
{
    private const double RowHeight = 26, HeadHeight = 25, FootHeight = 30;

    private readonly EditorSession _session;
    private readonly CommandSet _commands;

    /// <summary>In the side panel: few columns, rows chosen whole, and the letters go on being shortcuts.</summary>
    private readonly bool _isCompact;

    private readonly List<OutlineColumn> _columns;
    private readonly Surface _head, _body;
    private readonly Surface? _foot;
    private readonly Canvas _desk = new() { ClipToBounds = true };
    private readonly ScrollBar _down = new() { Orientation = Orientation.Vertical }, _across = new() { Orientation = Orientation.Horizontal };
    private readonly HashSet<Guid> _folded = new(), _chosen = new();
    private readonly List<Row> _rows = new();
    private RundownTimes _times;
    private double _x, _y, _frozen, _total;
    private Guid? _current, _anchor;
    private int _index = -1;
    private bool _isOnNew;
    private OutlineField _field = OutlineField.Title;
    private Guid? _playing;

    private Project Project => _session.Project;

    /// <summary>Another row is the one being worked on.</summary>
    public event Action? CurrentChanged;

    /// <summary>The user wants to see a frame of the story.</summary>
    public event Action<int>? GoRequested;

    /// <summary>The user wants to write the text of the row.</summary>
    public event Action? ScriptRequested;

    public OutlineTable(EditorSession session, CommandSet commands, bool isCompact)
    {
        (_session, _commands, _isCompact) = (session, commands, isCompact);
        _columns = isCompact
            ? new() { new(OutlineField.Number, 32, 28), new(OutlineField.Kind, 66), new(OutlineField.Status, 24, 20), new(OutlineField.Title, 60), new(OutlineField.Planned, 50) }
            : new()
            {
                new(OutlineField.Number, 42, 34), new(OutlineField.Kind, 82, 60), new(OutlineField.Status, 26, 22), new(OutlineField.Title, 210, 80), new(OutlineField.Planned, 64), new(OutlineField.Actual, 64), new(OutlineField.Start, 70),
                new(OutlineField.Pictures, 142), new(OutlineField.Graphics, 130), new(OutlineField.OutWords, 140), new(OutlineField.Speaker, 104), new(OutlineField.Notes, 140)
            };
        if (!isCompact) RecallColumns();
        _times = RundownTimes.Of(Project);

        _head = new Surface(PaintHead) { Height = HeadHeight };
        _body = new Surface(PaintBody) { Focusable = true, FocusVisualStyle = null, AllowDrop = true, Keys = Owns, Peer = s => new Peer(s, this) };
        if (!isCompact) _foot = new Surface(PaintFoot) { Height = FootHeight };

        foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            RowDefinitions.Add(new RowDefinition { Height = height });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Put(UIElement element, int row, int column, int columns = 1)
        {
            SetRow(element, row);
            SetColumn(element, column);
            SetColumnSpan(element, columns);
            Children.Add(element);
        }
        Put(_head, 0, 0, 2);
        Put(_body, 1, 0);
        Put(_desk, 1, 0);
        Put(_down, 1, 1);
        if (_foot is not null) Put(_foot, 2, 0, 2);
        Put(_across, 3, 0);

        _down.Scroll += (_, e) => ScrollTo(_x, e.NewValue);
        _across.Scroll += (_, e) => ScrollTo(e.NewValue, _y);
        _body.SizeChanged += (_, _) => Arrange();
        MakeEditor();
        ConnectMouse();
        ConnectKeys();

        Loaded += (_, _) =>
        {
            Attach(false);
            Attach(true);
            Refresh();
        };
        Unloaded += (_, _) => Attach(false);
    }

    private void Attach(bool isOn)
    {
        if (isOn)
        {
            _session.Changed += Refresh;
            _session.PropertyChanged += OnSession;
            _session.Programme.PropertyChanged += OnPlayback;
        }
        else
        {
            _session.Changed -= Refresh;
            _session.PropertyChanged -= OnSession;
            _session.Programme.PropertyChanged -= OnPlayback;
        }
    }

    private void OnSession(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EditorSession.CurrentPart) && _session.CurrentPart is { } part && part.Id != _current)
            Show(part);
    }

    private void OnPlayback(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackEngine.Position) && FindPlaying())
            _body.InvalidateVisual();
    }

    private bool FindPlaying()
    {
        var playing = _session.Outline.At(_session.Programme.Position)?.Id;
        if (playing == _playing)
            return false;
        _playing = playing;
        return true;
    }

    // ── The rows ────────────────────────────────────────────────────────────

    /// <summary>A row that can be seen, with what its cells say.</summary>
    private sealed class Row(Project project, RundownLine line)
    {
        private readonly Dictionary<OutlineField, (string Text, bool IsOwn)> _cells = new();

        public RundownLine Line => line;
        public RundownSegment Part => line.Part;

        /// <summary>What a cell says, and whether somebody has written it or it has been worked out.</summary>
        public (string Text, bool IsOwn) Cell(OutlineField field)
        {
            if (!_cells.TryGetValue(field, out var cell))
                _cells[field] = cell = (RundownSheet.TextOf(project, line, field), field switch
                {
                    OutlineField.Planned => line.Part.IsBlock || line.Part.PlannedSeconds > 0,
                    OutlineField.Pictures => line.Part.Pictures.Trim().Length > 0,
                    OutlineField.Graphics => line.Part.Graphics.Trim().Length > 0,
                    OutlineField.OutWords => line.Part.OutWords.Trim().Length > 0,
                    OutlineField.Speaker => line.Part.Speaker.Trim().Length > 0,
                    _ => true
                });
            return cell;
        }
    }

    /// <summary>Works everything out again after a change.</summary>
    private void Refresh()
    {
        _times = RundownTimes.Of(Project);
        _rows.Clear();
        bool isHidden = false;
        foreach (var line in _times.Lines)
        {
            if (line.Part.IsBlock) isHidden = _folded.Contains(line.Part.Id);
            else if (isHidden) continue;
            _rows.Add(new Row(Project, line));
        }
        var before = _current;
        int at = _current is { } id ? _rows.FindIndex(r => r.Part.Id == id) : -1;
        // The row that has gone leaves its place to the one that comes after it. To begin with, the one on the viewer.
        if (at < 0 && !_isOnNew && _rows.Count > 0) at = _index >= 0 ? Math.Min(_index, _rows.Count - 1) : FirstRow();
        if (_editing is { } editing && _rows.All(r => r.Part.Id != editing.Id)) EndEdit(false);
        _index = _isOnNew ? _rows.Count : at;
        _current = at >= 0 ? _rows[at].Part.Id : null;
        _chosen.RemoveWhere(c => _rows.All(r => r.Part.Id != c));
        if (_chosen.Count == 0 && _current is { } only) _chosen.Add(only);
        FindPlaying();
        Arrange();
        if (before != _current) TellCurrent(isChosen: before is not null);
    }

    private int FirstRow()
    {
        var part = _session.CurrentPart ?? _session.Outline.At(_session.Programme.Position);
        return Math.Max(0, _rows.FindIndex(r => r.Part == part));
    }

    public RundownSegment? Current => _index >= 0 && _index < _rows.Count && !_isOnNew ? _rows[_index].Part : null;

    /// <summary>The chosen rows, in the order of the outline.</summary>
    public IReadOnlyList<RundownSegment> Chosen => _rows.Where(r => _chosen.Contains(r.Part.Id)).Select(r => r.Part).ToList();

    public RundownTimes Times => _times;

    private void TellCurrent(bool isChosen = true)
    {
        if (isChosen && Current is { } part) _session.CurrentPart = part;
        CurrentChanged?.Invoke();
        (UIElementAutomationPeer.FromElement(_body) as Peer)?.TellName();
    }

    /// <summary>Goes to a row and makes sure that it can be seen.</summary>
    public void Show(RundownSegment part)
    {
        if (Project.Rundown.Contains(part) && _rows.All(r => r.Part != part))
        {
            var block = Project.Rundown.TakeWhile(r => r != part).LastOrDefault(r => r.IsBlock);
            if (block is not null) _folded.Remove(block.Id);
            Refresh();
        }
        Select(_rows.FindIndex(r => r.Part == part));
    }

    /// <summary>Chooses a row; with <paramref name="extend"/>, all those from the first one chosen.</summary>
    private void Select(int index, bool extend = false)
    {
        if (index >= _rows.Count)
        {
            // The empty row at the end.
            (_isOnNew, _index, _current) = (true, _rows.Count, null);
            _chosen.Clear();
        }
        else if (index >= 0)
        {
            var id = _rows[index].Part.Id;
            (_isOnNew, _index, _current) = (false, index, id);
            int from = extend && _anchor is { } anchor ? _rows.FindIndex(r => r.Part.Id == anchor) : -1;
            _chosen.Clear();
            if (from < 0) (_anchor, from) = (id, index);
            for (int i = Math.Min(from, index); i <= Math.Max(from, index); i++) _chosen.Add(_rows[i].Part.Id);
        }
        else
            return;
        Reveal();
        Paint();
        TellCurrent();
    }

    /// <summary>Chooses rows that have just been added or moved.</summary>
    private void SelectAll(IEnumerable<RundownSegment> parts, RundownSegment? current = null)
    {
        Refresh();
        var ids = parts.Select(p => p.Id).ToHashSet();
        int at = _rows.FindIndex(r => current is null ? ids.Contains(r.Part.Id) : r.Part == current);
        if (at < 0)
            return;
        Select(at);
        _chosen.UnionWith(_rows.Select(r => r.Part.Id).Where(ids.Contains));
        Paint();
    }

    private void Fold(RundownSegment block, bool isFolded)
    {
        if (isFolded ? _folded.Add(block.Id) : _folded.Remove(block.Id))
            Refresh();
    }

    // ── Places ──────────────────────────────────────────────────────────────

    private IEnumerable<OutlineColumn> Seen => _columns.Where(c => c.IsVisible);

    private OutlineColumn? ColumnOf(OutlineField field) => _columns.FirstOrDefault(c => c.Field == field && c.IsVisible);

    /// <summary>Shares out the width and brings the scroll bars up to date.</summary>
    private void Arrange()
    {
        double width = _body.ActualWidth, height = _body.ActualHeight;
        if (width <= 0)
            return;
        var seen = Seen.ToList();
        double wanted = seen.Sum(c => c.Width), spare = Math.Max(0, width - wanted), left = 0;
        // What is left over goes to the notes, which are what needs it most.
        var wide = _isCompact ? ColumnOf(OutlineField.Title) : ColumnOf(OutlineField.Notes) ?? ColumnOf(OutlineField.Title);
        foreach (var column in seen)
        {
            (column.Left, column.Actual) = (left, column.Width + (column == wide ? spare : 0));
            left += column.Actual;
        }
        _total = left;
        double still = seen.TakeWhile(c => c.IsFrozen).Sum(c => c.Actual);
        _frozen = _total > width + 0.5 && still < width * 0.6 ? still : 0;

        double tall = (_rows.Count + 1) * RowHeight;
        _x = Math.Clamp(_x, 0, Math.Max(0, _total - width));
        _y = Math.Clamp(_y, 0, Math.Max(0, tall - height));
        Dress(_down, tall - height, height, _y, RowHeight);
        Dress(_across, _total - width, width, _x, 40);
        PlaceEditor();
        Paint();
    }

    private static void Dress(ScrollBar bar, double hidden, double seen, double value, double step)
    {
        bar.Visibility = hidden > 0.5 ? Visibility.Visible : Visibility.Collapsed;
        (bar.Maximum, bar.ViewportSize, bar.LargeChange, bar.SmallChange) = (Math.Max(0, hidden), Math.Max(1, seen), Math.Max(1, seen * 0.85), step);
        bar.Value = value;
    }

    private void ScrollTo(double x, double y)
    {
        EndEdit(true);
        (_x, _y) = (x, y);
        Arrange();
    }

    private void Paint()
    {
        _head.InvalidateVisual();
        _body.InvalidateVisual();
        _foot?.InvalidateVisual();
    }

    private bool IsStill(OutlineColumn column) => _frozen > 0 && column.IsFrozen;

    private double LeftOf(OutlineColumn column) => IsStill(column) ? column.Left : column.Left - _x;

    private Rect CellOf(int index, OutlineColumn column) => new(LeftOf(column), index * RowHeight - _y, column.Actual, RowHeight);

    private void Reveal()
    {
        double height = _body.ActualHeight, top = Math.Max(0, _index) * RowHeight;
        if (height <= 0)
            return;
        if (top < _y) _y = top;
        else if (top + RowHeight > _y + height) _y = top + RowHeight - height;
        if (!_isCompact && ColumnOf(_field) is { } column && !IsStill(column))
        {
            if (column.Left - _x < _frozen) _x = column.Left - _frozen;
            else if (column.Left + column.Actual - _x > _body.ActualWidth) _x = Math.Min(column.Left - _frozen, column.Left + column.Actual - _body.ActualWidth);
        }
        Arrange();
    }

    /// <summary>What is under a point of the sheet. The row can be the empty one at the end, or none (-1).</summary>
    private (int Index, OutlineColumn? Column) At(Point p)
    {
        int index = (int)Math.Floor((p.Y + _y) / RowHeight);
        return (index < 0 || index > _rows.Count ? -1 : index, ColumnAt(p.X));
    }

    private OutlineColumn? ColumnAt(double x) => (x < _frozen ? Seen.Where(IsStill) : Seen.Where(c => !IsStill(c))).FirstOrDefault(c => x >= LeftOf(c) && x < LeftOf(c) + c.Actual);

    // ── What is remembered of the columns ───────────────────────────────────

    private void RecallColumns()
    {
        foreach (var column in _columns)
            if (_session.Settings.OutlineColumns.TryGetValue(column.Field.ToString(), out double width) && double.IsFinite(width))
                (column.IsVisible, column.Width) = (width > 0 || column.Field is OutlineField.Number or OutlineField.Title, width > 0 ? Math.Clamp(width, column.Least, 900) : column.Usual);
    }

    private void KeepColumns()
    {
        var kept = _session.Settings.OutlineColumns;
        kept.Clear();
        foreach (var column in _columns)
            if (!column.IsVisible) kept[column.Field.ToString()] = 0;
            else if (Math.Abs(column.Width - column.Usual) > 0.5) kept[column.Field.ToString()] = Math.Round(column.Width);
    }

    /// <summary>Times of the day instead of times from zero. It needs to know when the piece goes out.</summary>
    private bool IsClock => _session.Settings.OutlineClock && Project.Story.AirDate is { TimeOfDay.Ticks: > 0 };

    private string StartOf(RundownLine line)
    {
        if (!IsClock)
            return line.IsCounted || line.Part.IsBlock ? TimeCode.FormatShort(line.Start) : "";
        return line.Part.IsFloated ? "" : ClockOf(line.Airs);
    }

    private string ClockOf(double seconds) => (Project.Story.AirDate!.Value + TimeSpan.FromSeconds(Math.Round(seconds))).ToString("H:mm:ss");

    /// <summary>One of the parts that paint themselves.</summary>
    private sealed class Surface(Action<DrawingContext, Size> paint) : FrameworkElement, IOwnKeys
    {
        public Func<Shortcut, bool>? Keys { get; init; }
        public Func<Surface, AutomationPeer>? Peer { get; init; }

        public bool Owns(Shortcut key) => Keys?.Invoke(key) ?? false;

        protected override void OnRender(DrawingContext c)
        {
            if (RenderSize.Width <= 0 || RenderSize.Height <= 0)
                return;
            c.PushClip(new RectangleGeometry(new Rect(RenderSize)));
            paint(c, RenderSize);
            c.Pop();
        }

        protected override HitTestResult HitTestCore(PointHitTestParameters hit) => new PointHitTestResult(this, hit.HitPoint);
        protected override AutomationPeer OnCreateAutomationPeer() => Peer?.Invoke(this) ?? new FrameworkElementAutomationPeer(this);
    }

    /// <summary>What a screen reader says: the cell in use.</summary>
    private sealed class Peer(FrameworkElement surface, OutlineTable table) : FrameworkElementAutomationPeer(surface)
    {
        private string _said = "";

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.DataGrid;
        protected override bool IsControlElementCore() => true;
        protected override string GetNameCore() => _said = table.Say();

        public void TellName()
        {
            var before = _said;
            if (GetNameCore() != before) RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, before, _said);
        }
    }

    private string Say()
    {
        if (_isOnNew || Current is not { } part)
            return _rows.Count == 0 ? "Step outline, empty" : "Step outline, new row";
        var line = _rows[_index].Line;
        var row = part.IsBlock ? $"Block {line.Number}, {part.Title}" : $"Row {line.Number}, {RundownNames.NameOf(part.Kind)}, {RundownNames.TitleOf(part)}";
        return _isCompact || ColumnOf(_field) is not { Field: not (OutlineField.Number or OutlineField.Title or OutlineField.Kind) } column ? $"{row}, {TimeCode.FormatShort(line.Seconds)}" : $"{row}. {column.Name}: {_rows[_index].Cell(_field).Text}";
    }
}
