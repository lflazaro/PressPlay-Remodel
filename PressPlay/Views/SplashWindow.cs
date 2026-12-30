using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using PressPlay.Controls;
using PressPlay.Themes;

namespace PressPlay.Views;

/// <summary>Logo and version while the program starts.</summary>
public sealed class SplashWindow : Window
{
    public static string Version => typeof(SplashWindow).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";

    public SplashWindow()
    {
        Title = "PressPlay";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = Palette.Body;
        UseLayoutRounding = true;

        var words = new StackPanel { Margin = new Thickness(26, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Wordmark(44));
        words.Children.Add(new TextBlock { Text = "Video editor for journalism", Foreground = Palette.TextSoft, FontSize = 14, Margin = new Thickness(2, 2, 0, 0) });
        words.Children.Add(new TextBlock { Text = $"Version {Version}", Foreground = Palette.TextFaint, FontSize = 12, Margin = new Thickness(2, 14, 0, 0) });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new LogoMark { Size = 132 });
        row.Children.Add(words);
        Content = new Plate { Kind = PlateKind.Splash, CornerRadius = new CornerRadius(7), Padding = new Thickness(38, 34, 58, 36), Child = row };
    }

    /// <summary>The name of the program as it is always written.</summary>
    public static TextBlock Wordmark(double size)
    {
        var name = new TextBlock { FontFamily = Palette.Body, FontSize = size, Foreground = Palette.Text };
        name.Inlines.Add(new Run("Press") { FontWeight = FontWeights.Bold, Foreground = Palette.AccentLight });
        name.Inlines.Add(new Run("Play") { FontWeight = FontWeights.Light });
        return name;
    }
}
