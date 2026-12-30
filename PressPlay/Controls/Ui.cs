using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using PressPlay.Icons;
using PressPlay.Themes;

namespace PressPlay.Controls;

/// <summary>Short ways of making the pieces that are created from code.</summary>
public static class Ui
{
    public static Style Style(string key) => (Style)Application.Current.FindResource(key);

    public static TextBlock Text(string text, string? style = null, Brush? brush = null, Thickness? margin = null, bool wraps = false)
    {
        var block = new TextBlock { Text = text, Margin = margin ?? default, TextWrapping = wraps ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wraps ? TextTrimming.None : TextTrimming.CharacterEllipsis };
        if (style is not null) block.Style = Style(style);
        if (brush is not null) block.Foreground = brush;
        return block;
    }

    public static Icon Icon(IconKind kind, double size = 16, Brush? brush = null, Thickness? margin = null) =>
        new() { Kind = kind, Size = size, Foreground = brush ?? Palette.TextSoft, Margin = margin ?? default, VerticalAlignment = VerticalAlignment.Center };

    public static Button Button(string? text, Action onClick, IconKind icon = IconKind.None, string? style = null, string? tip = null) => Button(text, _ => onClick(), icon, style, tip);

    /// <summary>
    /// For what needs the button itself, such as a menu that opens next to it. The click ends here, for buttons
    /// inside of something that can be clicked too: a second handler added to Click would never be called.
    /// </summary>
    public static Button Button(string? text, Action<Button> onClick, IconKind icon = IconKind.None, string? style = null, string? tip = null)
    {
        var button = new Button { Content = text, ToolTip = tip };
        if (style is not null) button.Style = Style(style);
        Dress(button, icon, text ?? tip);
        button.Click += (_, e) =>
        {
            e.Handled = true;
            onClick(button);
        };
        return button;
    }

    public static ToggleButton Toggle(IconKind icon, string tip, bool isOn, Action<bool> onChange, string style = "SmallToggle", string? text = null)
    {
        var button = new ToggleButton { Style = Style(style), IsChecked = isOn, ToolTip = tip, Content = text };
        if (text is not null) button.Padding = new Thickness(8, 0, 9, 0);
        Dress(button, icon, tip);
        button.Click += (_, e) =>
        {
            e.Handled = true;
            onChange(button.IsChecked == true);
        };
        return button;
    }

    private static void Dress(ButtonBase button, IconKind icon, string? name)
    {
        if (icon != IconKind.None) Look.SetIcon(button, icon);
        if (name is not null) AutomationProperties.SetName(button, name.Split('\n')[0]);
    }

    public static CheckBox Check(string text, bool isOn, Action<bool> onChange, string? tip = null, bool isSwitch = false)
    {
        var box = new CheckBox { Content = text, IsChecked = isOn, ToolTip = tip };
        if (isSwitch) box.Style = Style("Switch");
        box.Click += (_, _) => onChange(box.IsChecked == true);
        return box;
    }

    public static ComboBox Choice<T>(IEnumerable<T> values, T selected, Func<T, string> name, Action<T> onChange, string? tip = null)
    {
        var box = new ComboBox { ToolTip = tip };
        foreach (var value in values)
            box.Items.Add(new ComboBoxItem { Content = name(value), Tag = value, IsSelected = EqualityComparer<T>.Default.Equals(value, selected) });
        if (tip is not null) AutomationProperties.SetName(box, tip);
        box.SelectionChanged += (_, e) =>
        {
            e.Handled = true;
            if (box.SelectedItem is ComboBoxItem { Tag: T value })
                onChange(value);
        };
        return box;
    }

    /// <summary>A text field that reports every change, and once more when the user leaves it.</summary>
    public static TextBox Field(string text, Action<string> onChange, string? hint = null, bool isParagraph = false, string? name = null)
    {
        var box = new TextBox { Text = text };
        if (isParagraph) box.Style = Style("Paragraph");
        if (hint is not null) Look.SetHint(box, hint);
        if ((name ?? hint) is { } label) AutomationProperties.SetName(box, label);
        box.TextChanged += (_, _) => onChange(box.Text);
        return box;
    }

    public static StackPanel Row(params UIElement?[] children) => Stack(Orientation.Horizontal, 6, children);

    /// <summary>One after another, going on in the next line when they don't fit.</summary>
    public static WrapPanel Wrap(double gap, params UIElement[] children)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 0, 0, -gap) };
        foreach (var child in children)
        {
            if (child is FrameworkElement element) element.Margin = new Thickness(0, 0, gap, gap);
            panel.Children.Add(child);
        }
        return panel;
    }

    public static StackPanel Column(double gap, params UIElement?[] children) => Stack(Orientation.Vertical, gap, children);

    private static StackPanel Stack(Orientation orientation, double gap, UIElement?[] children)
    {
        var panel = new StackPanel { Orientation = orientation };
        foreach (var child in children)
        {
            if (child is null)
                continue;
            if (panel.Children.Count > 0 && child is FrameworkElement element)
            {
                var m = element.Margin;
                element.Margin = orientation == Orientation.Horizontal ? new Thickness(m.Left + gap, m.Top, m.Right, m.Bottom) : new Thickness(m.Left, m.Top + gap, m.Right, m.Bottom);
            }
            if (orientation == Orientation.Horizontal && child is FrameworkElement { VerticalAlignment: VerticalAlignment.Stretch } inRow)
                inRow.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(child);
        }
        return panel;
    }

    /// <summary>Several things side by side; the widths are as in XAML: "Auto,*,60".</summary>
    public static Grid Columns(string widths, params UIElement?[] children)
    {
        var grid = new Grid();
        foreach (var width in widths.Split(','))
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = (GridLength)new GridLengthConverter().ConvertFromInvariantString(width)! });
        for (int i = 0; i < children.Length; i++)
            if (children[i] is { } child)
            {
                Grid.SetColumn(child, i);
                grid.Children.Add(child);
            }
        return grid;
    }

    public static Plate Card(UIElement child, Thickness? padding = null)
    {
        return new Plate { Kind = PlateKind.Card, CornerRadius = new CornerRadius(4), Padding = padding ?? new Thickness(10, 9, 10, 10), Child = child };
    }

    public static T With<T>(this T element, Action<T> change)
    {
        change(element);
        return element;
    }

    public static T Margin<T>(this T element, double left, double top, double right, double bottom) where T : FrameworkElement
    {
        element.Margin = new Thickness(left, top, right, bottom);
        return element;
    }

    public static void Bind(FrameworkElement target, DependencyProperty property, object source, string path, BindingMode mode = BindingMode.Default) =>
        target.SetBinding(property, new Binding(path) { Source = source, Mode = mode });

    /// <summary>First element of a kind among the parents of another.</summary>
    public static T? ParentOf<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null and not T)
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        return element as T;
    }
}
