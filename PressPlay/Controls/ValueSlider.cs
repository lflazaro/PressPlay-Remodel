using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PressPlay.Themes;

namespace PressPlay.Controls;

/// <summary>
/// A slider that fills from its usual value, so what has been changed can be seen at a glance. It goes with a
/// <see cref="NumberBox"/>, which is the one that takes the keyboard.
/// </summary>
public sealed class ValueSlider : FrameworkElement
{
    private double _value;
    private bool _isDragging, _hasChanged;

    public double Minimum { get; set; }
    public double Maximum { get; set; } = 1;

    /// <summary>The value nobody has touched, marked with a small line.</summary>
    public double Usual { get; set; }

    /// <summary>Uneven scales, such as speeds, where 50 % and 200 % are at the same distance from 100 %.</summary>
    public Func<double, double>? ToScale { get; set; }
    public Func<double, double>? FromScale { get; set; }

    public double Value
    {
        get => _value;
        set
        {
            if (value == _value)
                return;
            _value = value;
            InvalidateVisual();
        }
    }

    public event Action<double>? Changing;
    public event Action? Committed;

    public ValueSlider()
    {
        Height = 24;
        MinWidth = 40;
        Cursor = Cursors.Hand;
    }

    private double Scale(double value) => ToScale?.Invoke(value) ?? value;

    private double X(double value)
    {
        double from = Scale(Minimum), to = Scale(Maximum);
        return 6 + Math.Clamp((Scale(value) - from) / (to - from), 0, 1) * Math.Max(1, ActualWidth - 12);
    }

    protected override void OnRender(DrawingContext c)
    {
        double middle = Math.Round(ActualHeight / 2), x = X(_value), usual = X(Usual);
        c.DrawRectangle(Palette.Clear, null, new Rect(RenderSize));
        c.PushOpacity(IsEnabled ? 1 : 0.35);
        double px = Bevel.Pixel(this);
        if (Usual > Minimum && Usual < Maximum)
        {
            Bevel.Groove(c, new Point(Math.Round(usual) - 1, middle - 8), 4, true, px);
            Bevel.Groove(c, new Point(Math.Round(usual) - 1, middle + 5), 4, true, px);
        }
        Bevel.Hollow(c, new Rect(4, middle - 2.5, Math.Max(0, ActualWidth - 8), 6), new CornerRadius(2.5), Bevel.Well, px, 3);
        if (Math.Abs(x - usual) > 0.6)
            Bevel.Shape(c, Bevel.Accent.Body, null, new Rect(Math.Min(x, usual), middle - 1.5, Math.Abs(x - usual), 3), new CornerRadius(1));
        Bevel.Knob(c, new Point(x, middle), 6.5, IsMouseOver || _isDragging, px);
        c.Pop();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsMouseOverProperty || e.Property == IsEnabledProperty)
            InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            Move(Usual);
            Finish();
            return;
        }
        _isDragging = CaptureMouse();
        // Taking the knob must not move it; pressing somewhere else brings it there.
        if (Math.Abs(e.GetPosition(this).X - X(_value)) > 7)
            Move(At(e));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_isDragging)
            Move(At(e));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        e.Handled = true;
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _isDragging = false;
        Finish();
        InvalidateVisual();
    }

    private double At(MouseEventArgs e)
    {
        double from = Scale(Minimum), to = Scale(Maximum), x = e.GetPosition(this).X;
        // The usual value is easy to go back to.
        if (Usual > Minimum && Usual < Maximum && Math.Abs(x - X(Usual)) < 4)
            return Usual;
        double scaled = from + Math.Clamp((x - 6) / Math.Max(1, ActualWidth - 12), 0, 1) * (to - from);
        return Math.Clamp(FromScale?.Invoke(scaled) ?? scaled, Minimum, Maximum);
    }

    private void Move(double value)
    {
        if (value == _value)
            return;
        Value = value;
        _hasChanged = true;
        Changing?.Invoke(value);
    }

    private void Finish()
    {
        if (!_hasChanged)
            return;
        _hasChanged = false;
        Committed?.Invoke();
    }
}
