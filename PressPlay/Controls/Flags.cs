using System.Windows;
using PressPlay.Icons;
using PressPlay.Themes;

namespace PressPlay.Controls;

/// <summary>States worked out for the triggers of the templates, which can only compare with fixed values.</summary>
public static class Flags
{
    /// <summary>The button changes its icon while it is on. Set on its own by <see cref="Look.CheckedIconProperty"/>.</summary>
    public static readonly DependencyProperty HasCheckedIconProperty = DependencyProperty.RegisterAttached("HasCheckedIcon", typeof(bool), typeof(Flags), new PropertyMetadata(false));
    public static bool GetHasCheckedIcon(DependencyObject o) => (bool)o.GetValue(HasCheckedIconProperty);
    public static void SetHasCheckedIcon(DependencyObject o, bool value) => o.SetValue(HasCheckedIconProperty, value);
}
