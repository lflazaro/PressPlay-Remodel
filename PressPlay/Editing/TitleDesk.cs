using System.Windows.Threading;
using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Editing;

/// <summary>A design being drawn: its pieces, the ones selected and what can be undone.</summary>
public sealed class TitleDesk : IEdits
{
    private sealed record Step(string Name, string Content, string[] Selected);

    private readonly List<Step> _steps = new();
    private readonly List<TitleLayer> _selection = new();
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private static string? _clipboard;
    private string? _typingName;
    private int _at;

    public TitleDesign Design { get; private set; }

    /// <summary>The last one is the one with the handles.</summary>
    public IReadOnlyList<TitleLayer> Selection => _selection;
    public TitleLayer? Primary => _selection.Count > 0 ? _selection[^1] : null;

    public bool CanUndo => _at > 0;
    public bool CanRedo => _at < _steps.Count - 1;
    public bool IsChanged => _steps[_at].Content != _steps[0].Content;
    public bool CanPaste => _clipboard is not null;

    /// <summary>It has to be drawn again.</summary>
    public event Action? Changed;

    /// <summary>Other pieces, or other selected ones: the lists and fields have to be made again.</summary>
    public event Action? Rearranged;

    public TitleDesk(TitleDesign design)
    {
        Design = design.Copy();
        Measure();
        _steps.Add(new Step("", Design.ToJson(), Array.Empty<string>()));
        _typing.Tick += (_, _) => FinishTyping();
    }

    /// <summary>The height of a text comes from what is written in it.</summary>
    private void Measure()
    {
        foreach (var text in Design.Layers.Where(l => l.Kind == TitleLayerKind.Text))
            text.Height = TitlePainter.HeightOf(text);
    }

    // ── Changes ─────────────────────────────────────────────────────────────

    public void Touch()
    {
        Measure();
        Changed?.Invoke();
    }

    public bool Commit(string name)
    {
        FinishTyping();
        bool changed = Record(name);
        Changed?.Invoke();
        return changed;
    }

    public bool CommitEdit(string name)
    {
        bool changed = Commit(name);
        Rearranged?.Invoke();
        return changed;
    }

    public void CommitSoon(string name)
    {
        if (_typingName is not null && _typingName != name) FinishTyping();
        _typingName = name;
        _typing.Stop();
        _typing.Start();
        Touch();
    }

    public void FinishTyping()
    {
        _typing.Stop();
        if (_typingName is not { } name)
            return;
        _typingName = null;
        Record(name);
    }

    private bool Record(string name)
    {
        Measure();
        var content = Design.ToJson();
        if (content == _steps[_at].Content)
            return false;
        _steps.RemoveRange(_at + 1, _steps.Count - _at - 1);
        _steps.Add(new Step(name, content, _selection.Select(l => l.Id).ToArray()));
        if (_steps.Count > 200) _steps.RemoveAt(1);
        _at = _steps.Count - 1;
        return true;
    }

    public void Undo()
    {
        FinishTyping();
        if (!CanUndo)
            return;
        var selected = _steps[_at].Selected;
        _at--;
        Restore(selected);
    }

    public void Redo()
    {
        FinishTyping();
        if (!CanRedo)
            return;
        _at++;
        Restore(_steps[_at].Selected);
    }

    private void Restore(string[] selected)
    {
        Design = TitleDesign.Parse(_steps[_at].Content);
        _selection.Clear();
        _selection.AddRange(selected.Select(id => Design.Layers.FirstOrDefault(l => l.Id == id)).OfType<TitleLayer>());
        Changed?.Invoke();
        Rearranged?.Invoke();
    }

    /// <summary>Starts from another design. It can be undone.</summary>
    public void Use(TitleDesign design, string name)
    {
        FinishTyping();
        Design = design.Copy();
        _selection.Clear();
        CommitEdit(name);
    }

    // ── Selection ───────────────────────────────────────────────────────────

    public void Select(TitleLayer? layer, bool adds = false)
    {
        if (!adds)
        {
            if (_selection.Count <= 1 && Primary == layer)
                return;
            _selection.Clear();
            if (layer is not null) _selection.Add(layer);
        }
        else if (layer is not null && !_selection.Remove(layer))
            _selection.Add(layer);
        FinishTyping();
        Changed?.Invoke();
        Rearranged?.Invoke();
    }

    public void SelectAll()
    {
        _selection.Clear();
        _selection.AddRange(Design.Layers.Where(l => l is { IsHidden: false, IsLocked: false }));
        Changed?.Invoke();
        Rearranged?.Invoke();
    }

    // ── Pieces ──────────────────────────────────────────────────────────────

    public void Add(TitleLayer layer)
    {
        Design.Layers.Add(layer);
        _selection.Clear();
        _selection.Add(layer);
        CommitEdit($"Add {(layer.Name.Length > 0 ? layer.Name : layer.Kind.ToString()).ToLowerInvariant()}");
    }

    public void Delete()
    {
        if (_selection.Count == 0)
            return;
        foreach (var layer in _selection) Design.Layers.Remove(layer);
        _selection.Clear();
        CommitEdit("Delete");
    }

    public void Copy()
    {
        if (_selection.Count > 0)
            _clipboard = new TitleDesign { Layers = Design.Layers.Where(_selection.Contains).Select(l => l.Copy()).ToList() }.ToJson();
    }

    public void Paste()
    {
        if (_clipboard is null)
            return;
        Insert(TitleDesign.Parse(_clipboard).Layers, "Paste");
    }

    public void Duplicate() => Insert(Design.Layers.Where(_selection.Contains).Select(l => l.Copy()).ToList(), "Duplicate");

    private void Insert(List<TitleLayer> layers, string name)
    {
        if (layers.Count == 0)
            return;
        _selection.Clear();
        foreach (var layer in layers)
        {
            layer.Id = new TitleLayer().Id;
            // A little to the side, so it can be seen that there are two.
            if (Design.Layers.Any(l => Math.Abs(l.X - layer.X) < 1 && Math.Abs(l.Y - layer.Y) < 1)) (layer.X, layer.Y) = (layer.X + 24, layer.Y + 24);
            Design.Layers.Add(layer);
            _selection.Add(layer);
        }
        CommitEdit(name);
    }

    /// <summary>One place towards the front, or towards the back with -1.</summary>
    public void Raise(int by)
    {
        var order = by > 0 ? _selection.OrderByDescending(Design.Layers.IndexOf) : _selection.OrderBy(Design.Layers.IndexOf);
        foreach (var layer in order.ToList())
        {
            int from = Design.Layers.IndexOf(layer), to = from + Math.Sign(by);
            if (to < 0 || to >= Design.Layers.Count || _selection.Contains(Design.Layers[to]))
                continue;
            (Design.Layers[from], Design.Layers[to]) = (Design.Layers[to], Design.Layers[from]);
        }
        CommitEdit("Order");
    }

    public void MoveBy(double x, double y)
    {
        foreach (var layer in _selection.Where(l => !l.IsLocked)) (layer.X, layer.Y) = (layer.X + x, layer.Y + y);
        Touch();
    }

    /// <summary>Space around the selected pieces, as if they weren't turned when there is only one.</summary>
    public (double Left, double Top, double Right, double Bottom)? BoundsOfSelection()
    {
        if (_selection.Count == 0)
            return null;
        var boxes = _selection.Select(BoundsOf).ToList();
        return (boxes.Min(b => b.Left), boxes.Min(b => b.Top), boxes.Max(b => b.Right), boxes.Max(b => b.Bottom));
    }

    /// <summary>The upright box around a piece, turned or not.</summary>
    public static (double Left, double Top, double Right, double Bottom) BoundsOf(TitleLayer l)
    {
        double angle = l.Rotation * Math.PI / 180, cos = Math.Abs(Math.Cos(angle)), sin = Math.Abs(Math.Sin(angle));
        double w = (l.Width * cos + l.Height * sin) / 2, h = (l.Width * sin + l.Height * cos) / 2;
        var (x, y) = l.Center;
        return (x - w, y - h, x + w, y + h);
    }

    /// <summary>
    /// Lines up what is selected: with the frame if it is a single piece, with each other if there are several.
    /// 0 is the left or the top, 0.5 the middle and 1 the right or the bottom.
    /// </summary>
    public void Align(double? horizontal, double? vertical)
    {
        if (BoundsOfSelection() is not { } around)
            return;
        // The edge of the frame is where televisions may cut: a margin of 5 % is kept.
        double mx = Design.Width * 0.05, my = Design.Height * 0.05;
        var area = _selection.Count > 1 ? around : (Left: mx, Top: my, Right: Design.Width - mx, Bottom: Design.Height - my);
        foreach (var layer in _selection)
        {
            var box = BoundsOf(layer);
            if (horizontal is { } h) layer.X += area.Left + (area.Right - area.Left - (box.Right - box.Left)) * h - box.Left;
            if (vertical is { } v) layer.Y += area.Top + (area.Bottom - area.Top - (box.Bottom - box.Top)) * v - box.Top;
        }
        CommitEdit("Line up");
    }

    /// <summary>The same distance between three or more pieces.</summary>
    public void Distribute(bool isVertical)
    {
        if (_selection.Count < 3)
            return;
        var pieces = _selection.Select(l => (Layer: l, Box: BoundsOf(l))).OrderBy(p => isVertical ? p.Box.Top : p.Box.Left).ToList();
        double Size((double Left, double Top, double Right, double Bottom) b) => isVertical ? b.Bottom - b.Top : b.Right - b.Left;
        double start = isVertical ? pieces[0].Box.Top : pieces[0].Box.Left, end = isVertical ? pieces[^1].Box.Bottom : pieces[^1].Box.Right;
        double gap = (end - start - pieces.Sum(p => Size(p.Box))) / (pieces.Count - 1), at = start;
        foreach (var (layer, box) in pieces)
        {
            if (isVertical) layer.Y += at - box.Top;
            else layer.X += at - box.Left;
            at += Size(box) + gap;
        }
        CommitEdit("Same distance");
    }
}
