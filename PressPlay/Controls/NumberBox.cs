using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PressPlay.Themes;

namespace PressPlay.Controls;

/// <summary>A number that can be dragged sideways, typed or nudged with the arrow keys.</summary>
public sealed class NumberBox : Border
{
    private readonly TextBlock _label = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontFamily = Palette.Body, Foreground = Palette.Text, FontSize = 12.5 };
    private readonly TextBox _editor = new() { BorderThickness = new Thickness(0), Background = Palette.Clear, MinHeight = 0, Padding = new Thickness(0), FontFamily = Palette.Body, FontSize = 12.5, HorizontalContentAlignment = HorizontalAlignment.Right };
    private Point _start;
    private double _startValue;
    private bool _isPressed, _isDragging, _isEditing;

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(NumberBox),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (o, _) => ((NumberBox)o).ShowValue()));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get; set; } = double.MinValue;
    public double Maximum { get; set; } = double.MaxValue;

    /// <summary>Change per pixel dragged and per press of an arrow key.</summary>
    public double Step { get; set; } = 1;
    public int Decimals { get; set; }

    private string _suffix = "";
    public string Suffix { get => _suffix; set { _suffix = value; ShowValue(); } }

    /// <summary>Another way of writing the value, such as minutes and seconds.</summary>
    public Func<double, string>? Format { get => _format; set { _format = value; ShowValue(); } }
    private Func<double, string>? _format;
    public Func<string, double?>? Parse { get; set; }

    /// <summary>The user is changing the value.</summary>
    public event Action<double>? Changing;

    /// <summary>The user has finished changing it.</summary>
    public event Action? Committed;

    public NumberBox()
    {
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(3);
        Padding = new Thickness(6, 0, 6, 1);
        Height = 26;
        MinWidth = 48;
        Cursor = Cursors.SizeWE;
        Focusable = true;
        FocusVisualStyle = null;
        Child = _label;
        _editor.LostKeyboardFocus += (_, _) => EndEditing(true);
        _editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape or Key.Tab)
            {
                EndEditing(e.Key != Key.Escape);
                e.Handled = e.Key != Key.Tab;
                if (e.Handled)
                    Focus();
            }
        };
        IsKeyboardFocusWithinChanged += (_, _) => InvalidateVisual();
        ShowValue();
    }

    private string TextOf(double value) => Format?.Invoke(value) ?? value.ToString("0." + new string('#', Decimals), CultureInfo.CurrentCulture) + Suffix;

    private void ShowValue()
    {
        _label.Text = TextOf(Value);
        _label.Opacity = IsEnabled ? 1 : 0.4;
    }

    private void Change(double value)
    {
        value = Math.Clamp(Math.Round(value, Math.Max(Decimals, 0)), Minimum, Maximum);
        if (value == Value)
            return;
        Value = value;
        Changing?.Invoke(value);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsEnabledProperty)
            ShowValue();
        else if (e.Property == IsMouseOverProperty)
            InvalidateVisual();
    }

    protected override void OnRender(DrawingContext c)
    {
        c.DrawRectangle(Palette.Clear, null, new Rect(RenderSize));
        Bevel.Field(c, new Rect(RenderSize), CornerRadius, Bevel.Pixel(this), IsMouseOver && IsEnabled, IsKeyboardFocusWithin);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_isEditing)
            return;
        e.Handled = true;
        Focus();
        _start = e.GetPosition(this);
        _startValue = Value;
        _isPressed = CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_isPressed)
            return;
        double moved = e.GetPosition(this).X - _start.X;
        if (!_isDragging && Math.Abs(moved) < 4)
            return;
        _isDragging = true;
        double factor = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 5 : Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 0.2 : 1;
        Change(_startValue + moved * Step * 0.5 * factor);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_isPressed)
            return;
        e.Handled = true;
        _isPressed = false;
        ReleaseMouseCapture();
        if (_isDragging)
            Committed?.Invoke();
        else
            BeginEditing(null);
        _isDragging = false;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_isPressed && _isDragging)
            Committed?.Invoke();
        _isPressed = _isDragging = false;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_isEditing)
            return;
        double step = Step * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1);
        if (e.Key is Key.Up or Key.Down)
        {
            Change(Value + (e.Key == Key.Up ? step : -step));
            Committed?.Invoke();
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.F2)
        {
            BeginEditing(null);
            e.Handled = true;
        }
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        if (!_isEditing && e.Text.Length == 1 && (char.IsDigit(e.Text[0]) || e.Text[0] is '-' or '.' or ','))
        {
            BeginEditing(e.Text);
            e.Handled = true;
        }
    }

    private void BeginEditing(string? text)
    {
        if (!IsEnabled)
            return;
        _isEditing = true;
        Cursor = Cursors.IBeam;
        _editor.Text = text ?? Format?.Invoke(Value) ?? Value.ToString("0." + new string('#', Decimals), CultureInfo.CurrentCulture);
        Child = _editor;
        _editor.Focus();
        if (text is null) _editor.SelectAll();
        else _editor.CaretIndex = text.Length;
    }

    private void EndEditing(bool accept)
    {
        if (!_isEditing)
            return;
        _isEditing = false;
        Cursor = Cursors.SizeWE;
        Child = _label;
        if (accept && Read(_editor.Text) is { } value)
        {
            double before = Value;
            Change(value);
            if (Value != before)
                Committed?.Invoke();
        }
        ShowValue();
    }

    private double? Read(string text)
    {
        if (Parse is not null)
            return Parse(text);
        text = text.Replace(Suffix.Trim().Length > 0 ? Suffix.Trim() : "\0", "").Trim().Replace(',', '.');
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// <summary>Lets screen readers and test programs read and set the number.</summary>
    private sealed class Peer(NumberBox owner) : FrameworkElementAutomationPeer(owner), IValueProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Spinner;
        protected override string GetClassNameCore() => nameof(NumberBox);
        public override object? GetPattern(PatternInterface pattern) => pattern == PatternInterface.Value ? this : base.GetPattern(pattern);
        public bool IsReadOnly => !owner.IsEnabled;
        public string Value => owner.TextOf(owner.Value);
        public void SetValue(string value)
        {
            if (owner.Read(value) is not { } number)
                return;
            owner.Change(number);
            owner.Committed?.Invoke();
        }
    }
}
