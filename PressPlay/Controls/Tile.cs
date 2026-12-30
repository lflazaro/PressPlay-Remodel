using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PressPlay.Themes;
using PressPlay.Timeline;

namespace PressPlay.Controls;

/// <summary>A picture with a name under it, to be clicked or dragged to the timeline.</summary>
public sealed class Tile : ContentControl
{
    private readonly Plate _frame = new() { Kind = PlateKind.Button, CornerRadius = new CornerRadius(4), Padding = new Thickness(TileGrid.Mount, TileGrid.Mount, TileGrid.Mount, 1) };
    private readonly Image _picture = new() { Stretch = Stretch.UniformToFill };
    private Point? _pressed;

    public Tile(string name, string? tip, FrameworkElement? drawing = null)
    {
        Focusable = true;
        FocusVisualStyle = Ui.Style("FocusRing");
        Cursor = Cursors.Hand;
        ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(this, name);
        var text = new Engraved { Text = name, FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 1, 1) };
        var bar = new Border { Height = TileGrid.NameHeight, Child = text };
        var page = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        page.Children.Add(bar);
        page.Children.Add(new Border { BorderBrush = Palette.LineStrong, BorderThickness = new Thickness(1), Background = Palette.Bg0, ClipToBounds = true, Child = drawing ?? _picture });
        _frame.Child = page;
        Content = _frame;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        MouseEnter += (_, _) => _frame.IsHot = true;
        MouseLeave += (_, _) => _frame.IsHot = false;
    }

    public ImageSource? Picture
    {
        get => _picture.Source;
        set => _picture.Source = value;
    }

    private bool _isChosen;

    /// <summary>It is what the selection has now.</summary>
    public bool IsChosen
    {
        get => _isChosen;
        set
        {
            _isChosen = value;
            _frame.Kind = value ? PlateKind.Accent : PlateKind.Button;
        }
    }

    public event Action? Clicked;

    /// <summary>What travels to the timeline if it is dragged.</summary>
    public Func<TimelineDrag>? Drag { get; init; }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _pressed = e.GetPosition(this);
        Focus();
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_pressed is not { } start || Drag is null || e.LeftButton != MouseButtonState.Pressed)
            return;
        var moved = e.GetPosition(this) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        _pressed = null;
        ReleaseMouseCapture();
        DragDrop.DoDragDrop(this, Drag().ToData(), DragDropEffects.Copy);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        bool isClick = _pressed is not null && IsMouseOver;
        _pressed = null;
        ReleaseMouseCapture();
        e.Handled = true;
        if (isClick) Clicked?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space))
            return;
        e.Handled = true;
        Clicked?.Invoke();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(Tile owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        public override object? GetPattern(PatternInterface pattern) => pattern == PatternInterface.Invoke ? this : base.GetPattern(pattern);
        public void Invoke() => owner.Dispatcher.BeginInvoke(() => owner.Clicked?.Invoke());
    }
}

/// <summary>Lays tiles out in columns of the same width.</summary>
public sealed class TileGrid : Panel
{
    internal const double Mount = 4, NameHeight = 20;
    private const double Gap = 6;

    public int Columns { get; set; } = 2;
    public double Aspect { get; set; } = 16.0 / 9;

    private Size CellOf(double width)
    {
        double cell = Math.Max(20, (width - Gap * (Columns - 1)) / Columns);
        return new Size(cell, (cell - 2 * Mount) / Aspect + Mount + NameHeight + 1);
    }

    protected override Size MeasureOverride(Size available)
    {
        var cell = CellOf(double.IsInfinity(available.Width) ? 280 : available.Width);
        foreach (UIElement child in InternalChildren)
            child.Measure(cell);
        int rows = (InternalChildren.Count + Columns - 1) / Columns;
        return new Size(double.IsInfinity(available.Width) ? 280 : available.Width, Math.Max(0, rows * (cell.Height + Gap) - Gap));
    }

    protected override Size ArrangeOverride(Size size)
    {
        var cell = CellOf(size.Width);
        for (int i = 0; i < InternalChildren.Count; i++)
            InternalChildren[i].Arrange(new Rect(new Point(i % Columns * (cell.Width + Gap), i / Columns * (cell.Height + Gap)), cell));
        return size;
    }
}
