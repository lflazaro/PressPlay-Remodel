using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PressPlay.Icons;
using PressPlay.Serialization;
using PressPlay.Themes;

namespace PressPlay.Controls;

/// <summary>Shows a colour and opens a picker to change it.</summary>
public sealed class ColorButton : Button
{
    private readonly Border _swatch = new() { CornerRadius = new CornerRadius(2), Height = 15, BorderBrush = Palette.LineStrong, BorderThickness = new Thickness(1), Child = new Border { CornerRadius = new CornerRadius(1), Background = Bevel.Shine } };
    private Popup? _popup;
    private Color _color = Colors.White;

    public Color Color
    {
        get => _color;
        set
        {
            _color = value;
            _swatch.Background = Palette.Make(value);
            ToolTip = ProjectJson.ColorToHex(value);
        }
    }

    /// <summary>Colours offered at the bottom of the picker, such as the station's.</summary>
    public IReadOnlyList<Color> Suggestions { get; set; } = Array.Empty<Color>();
    public bool HasOpacity { get; set; }

    public event Action<Color>? Changing;
    public event Action? Committed;

    /// <summary>The user wants to take the colour from the picture. The button only shows if somebody listens.</summary>
    public event Action? PickRequested;

    public ColorButton()
    {
        SetResourceReference(StyleProperty, "Tool");
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Padding = new Thickness(4);
        Width = 48;
        _swatch.Width = 38;
        Content = _swatch;
        Color = Colors.White;
    }

    protected override void OnClick()
    {
        base.OnClick();
        var before = Color;
        var picker = new ColorPicker(Color, Suggestions, HasOpacity, PickRequested is not null);
        picker.Changed += c =>
        {
            Color = c;
            Changing?.Invoke(c);
        };
        _popup = new Popup { Child = picker, PlacementTarget = this, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade, VerticalOffset = 3 };
        picker.PickRequested += () =>
        {
            _popup.IsOpen = false;
            PickRequested?.Invoke();
        };
        _popup.Closed += (_, _) =>
        {
            if (Color != before)
                Committed?.Invoke();
        };
        _popup.IsOpen = true;
    }
}

/// <summary>Colour wheel's simpler cousin: a square of brightness and purity, a strip of hues and the code.</summary>
internal sealed class ColorPicker : Border
{
    private const double Side = 196, Strip = 16;
    private readonly Canvas _square = new() { Width = Side, Height = 140, ClipToBounds = true };
    private readonly Border _hue = StripOf(), _alphaStrip = StripOf();
    private readonly System.Windows.Shapes.Rectangle _base = new() { Width = Side, Height = 140 };
    private readonly System.Windows.Shapes.Ellipse _spot = new() { Width = 13, Height = 13, Stroke = Brushes.White, StrokeThickness = 2, IsHitTestVisible = false };
    private readonly TextBox _hex = new() { Width = 104, FontFamily = Palette.Body };
    private readonly Border _preview = new() { Width = 38, Height = 28, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 8, 0) };
    private double _h, _s, _v;
    private byte _a;
    private bool _isUpdating;

    private static Border StripOf() => new() { Width = Side, Height = Strip, HorizontalAlignment = HorizontalAlignment.Left, BorderBrush = Palette.LineStrong, BorderThickness = new Thickness(1), Child = new Border { Background = Bevel.Shine } };

    public event Action<Color>? Changed;
    public event Action? PickRequested;

    public ColorPicker(Color color, IReadOnlyList<Color> suggestions, bool hasOpacity, bool canPick)
    {
        CornerRadius = new CornerRadius(5);
        Padding = new Thickness(11);
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        (_h, _s, _v) = ToHsv(color);
        _a = color.A;

        _square.Children.Add(_base);
        _square.Children.Add(new System.Windows.Shapes.Rectangle { Width = Side, Height = 140, Fill = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0) });
        _square.Children.Add(new System.Windows.Shapes.Rectangle { Width = Side, Height = 140, Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) });
        _square.Children.Add(_spot);
        Drag(_square, p => { _s = Math.Clamp(p.X / Side, 0, 1); _v = 1 - Math.Clamp(p.Y / 140, 0, 1); });

        var hues = new GradientStopCollection();
        for (int i = 0; i <= 6; i++)
            hues.Add(new GradientStop(FromHsv(i * 60 % 360, 1, 1, 255), i / 6.0));
        _hue.Background = new LinearGradientBrush(hues, 0);
        Drag(_hue, p => _h = Math.Clamp(p.X / Side, 0, 0.9999) * 360);
        Drag(_alphaStrip, p => _a = (byte)Math.Round(Math.Clamp(p.X / Side, 0, 1) * 255));

        _hex.TextChanged += (_, _) =>
        {
            if (_isUpdating || !ProjectJson.TryParseColor(_hex.Text.Trim().StartsWith('#') ? _hex.Text.Trim() : "#" + _hex.Text.Trim(), out var typed))
                return;
            (_h, _s, _v) = ToHsv(typed);
            _a = hasOpacity ? typed.A : (byte)255;
            Update(typing: true);
        };

        var code = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 9, 0, 0) };
        code.Children.Add(_preview);
        code.Children.Add(_hex);
        if (canPick)
        {
            var pick = new Button { ToolTip = "Pick from the picture", Margin = new Thickness(8, 0, 0, 0) };
            pick.SetResourceReference(StyleProperty, "Tool");
            Look.SetIcon(pick, IconKind.Eyedropper);
            pick.Click += (_, _) => PickRequested?.Invoke();
            code.Children.Add(pick);
        }

        var swatches = new WrapPanel { Width = Side + 4, Margin = new Thickness(0, 9, 0, 0) };
        var common = new[] { "#FFFFFF", "#0E1014", "#7C8494", "#E5392C", "#EBAE3F", "#FFE14A", "#45BD8D", "#2E7DD1", "#1B3A6B", "#944AF2" }.Select(h => (Color)ColorConverter.ConvertFromString(h));
        foreach (var c in suggestions.Concat(common).Distinct().Take(20))
        {
            var chip = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(3), Background = Palette.Make(c), BorderBrush = Palette.LineStrong, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 4, 4), Cursor = Cursors.Hand, ToolTip = ProjectJson.ColorToHex(c) };
            chip.MouseLeftButtonDown += (_, _) =>
            {
                (_h, _s, _v) = ToHsv(c);
                _a = c.A;
                Update();
            };
            swatches.Children.Add(chip);
        }

        var column = new StackPanel();
        column.Children.Add(new Border { BorderBrush = Palette.LineStrong, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left, Child = _square });
        _hue.Margin = new Thickness(0, 9, 0, 0);
        column.Children.Add(_hue);
        if (hasOpacity)
        {
            _alphaStrip.Margin = new Thickness(0, 7, 0, 0);
            column.Children.Add(_alphaStrip);
        }
        column.Children.Add(code);
        column.Children.Add(swatches);
        Child = column;
        Update(silent: true);
    }

    protected override void OnRender(DrawingContext c) => Bevel.Plate(c, new Rect(RenderSize), CornerRadius, Bevel.Popup, Bevel.Pixel(this));

    private void Drag(FrameworkElement area, Action<Point> apply)
    {
        area.Cursor = Cursors.Cross;
        area.MouseLeftButtonDown += (_, e) =>
        {
            area.CaptureMouse();
            apply(e.GetPosition(area));
            Update();
            e.Handled = true;
        };
        area.MouseMove += (_, e) =>
        {
            if (!area.IsMouseCaptured)
                return;
            apply(e.GetPosition(area));
            Update();
        };
        area.MouseLeftButtonUp += (_, _) => area.ReleaseMouseCapture();
    }

    private void Update(bool silent = false, bool typing = false)
    {
        var color = FromHsv(_h, _s, _v, _a);
        _base.Fill = Palette.Make(FromHsv(_h, 1, 1, 255));
        Canvas.SetLeft(_spot, _s * Side - 6.5);
        Canvas.SetTop(_spot, (1 - _v) * 140 - 6.5);
        _spot.Stroke = _v > 0.6 && _s < 0.4 ? Brushes.Black : Brushes.White;
        _alphaStrip.Background = new LinearGradientBrush(Color.FromArgb(0, color.R, color.G, color.B), Color.FromRgb(color.R, color.G, color.B), 0);
        _preview.Background = Palette.Make(color);
        if (!typing)
        {
            _isUpdating = true;
            _hex.Text = ProjectJson.ColorToHex(color);
            _isUpdating = false;
        }
        if (!silent)
            Changed?.Invoke(color);
    }

    internal static (double H, double S, double V) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        return (h < 0 ? h + 360 : h, max == 0 ? 0 : d / max, max);
    }

    internal static Color FromHsv(double h, double s, double v, byte a)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = ((int)(h / 60) % 6) switch { 0 => (c, x, 0.0), 1 => (x, c, 0.0), 2 => (0.0, c, x), 3 => (0.0, x, c), 4 => (x, 0.0, c), _ => (c, 0.0, x) };
        static byte B(double value) => (byte)Math.Clamp(Math.Round(value * 255), 0, 255);
        return Color.FromArgb(a, B(r + m), B(g + m), B(b + m));
    }
}
