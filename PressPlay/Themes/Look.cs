using System.Windows;
using System.Windows.Media;
using PressPlay.Icons;

namespace PressPlay.Themes;

/// <summary>Extra properties that the control templates understand.</summary>
public static class Look
{
    /// <summary>Icon shown before the text of a button or menu entry.</summary>
    public static readonly DependencyProperty IconProperty = Register(nameof(IconProperty), IconKind.None);
    public static IconKind GetIcon(DependencyObject o) => (IconKind)o.GetValue(IconProperty);
    public static void SetIcon(DependencyObject o, IconKind value) => o.SetValue(IconProperty, value);

    public static readonly DependencyProperty IconSizeProperty = Register(nameof(IconSizeProperty), 17.0);
    public static double GetIconSize(DependencyObject o) => (double)o.GetValue(IconSizeProperty);
    public static void SetIconSize(DependencyObject o, double value) => o.SetValue(IconSizeProperty, value);

    /// <summary>Icon of a toggle button while it is on, if it is a different one.</summary>
    public static readonly DependencyProperty CheckedIconProperty = DependencyProperty.RegisterAttached("CheckedIcon", typeof(IconKind), typeof(Look),
        new FrameworkPropertyMetadata(IconKind.None, (o, e) => Controls.Flags.SetHasCheckedIcon(o, (IconKind)e.NewValue != IconKind.None)));
    public static IconKind GetCheckedIcon(DependencyObject o) => (IconKind)o.GetValue(CheckedIconProperty);
    public static void SetCheckedIcon(DependencyObject o, IconKind value) => o.SetValue(CheckedIconProperty, value);

    /// <summary>Colour of a toggle button while it is on.</summary>
    public static readonly DependencyProperty CheckedBrushProperty = Register<Brush>(nameof(CheckedBrushProperty), Palette.Text);
    public static Brush GetCheckedBrush(DependencyObject o) => (Brush)o.GetValue(CheckedBrushProperty);
    public static void SetCheckedBrush(DependencyObject o, Brush value) => o.SetValue(CheckedBrushProperty, value);

    /// <summary>What to write, shown in a text box while it is empty.</summary>
    public static readonly DependencyProperty HintProperty = Register(nameof(HintProperty), "");
    public static string GetHint(DependencyObject o) => (string)o.GetValue(HintProperty);
    public static void SetHint(DependencyObject o, string value) => o.SetValue(HintProperty, value);

    /// <summary>Small number on the corner of a panel button. Hidden when it is empty.</summary>
    public static readonly DependencyProperty BadgeProperty = Register(nameof(BadgeProperty), "");
    public static string GetBadge(DependencyObject o) => (string)o.GetValue(BadgeProperty);
    public static void SetBadge(DependencyObject o, string value) => o.SetValue(BadgeProperty, value);

    public static readonly DependencyProperty BadgeBrushProperty = Register<Brush>(nameof(BadgeBrushProperty), Palette.Accent);
    public static Brush GetBadgeBrush(DependencyObject o) => (Brush)o.GetValue(BadgeBrushProperty);
    public static void SetBadgeBrush(DependencyObject o, Brush value) => o.SetValue(BadgeBrushProperty, value);

    /// <summary>What a button is made of.</summary>
    public static readonly DependencyProperty PlateProperty = Register(nameof(PlateProperty), PlateKind.Button);
    public static PlateKind GetPlate(DependencyObject o) => (PlateKind)o.GetValue(PlateProperty);
    public static void SetPlate(DependencyObject o, PlateKind value) => o.SetValue(PlateProperty, value);

    public static readonly DependencyProperty CornerProperty = Register(nameof(CornerProperty), new CornerRadius(4));
    public static CornerRadius GetCorner(DependencyObject o) => (CornerRadius)o.GetValue(CornerProperty);
    public static void SetCorner(DependencyObject o, CornerRadius value) => o.SetValue(CornerProperty, value);

    private static DependencyProperty Register<T>(string field, T value) =>
        DependencyProperty.RegisterAttached(field[..^"Property".Length], typeof(T), typeof(Look), new FrameworkPropertyMetadata(value));
}
