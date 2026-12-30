using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PressPlay.Controls;
using PressPlay.Icons;
using PressPlay.Themes;

namespace PressPlay.Views.Dialogs;

/// <summary>Short questions and messages.</summary>
public static class Dialogs
{
    /// <summary>
    /// Asks something with several possible answers. The first one is the one for Enter. Returns the number of
    /// the answer, or -1 if the window was closed without choosing.
    /// </summary>
    public static int Ask(Window? owner, string title, string text, IconKind icon, params string[] answers)
    {
        int chosen = -1;
        var window = Frame(owner, "PressPlay");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = answers.Length - 1; i >= 0; i--)
        {
            int number = i;
            var button = Ui.Button(answers[i], () =>
            {
                chosen = number;
                window.Close();
            }, style: i == 0 ? "Primary" : null);
            button.MinWidth = 88;
            button.Margin = new Thickness(8, 0, 0, 0);
            button.IsDefault = i == 0;
            buttons.Children.Add(button);
        }

        var words = new StackPanel { Margin = new Thickness(16, 0, 0, 0), MaxWidth = 440 };
        words.Children.Add(Ui.Text(title, "PanelTitle", wraps: true));
        if (text.Length > 0)
            words.Children.Add(Ui.Text(text, "Label", margin: new Thickness(0, 8, 0, 0), wraps: true));
        var top = Ui.Columns("Auto,*", new Icon { Kind = icon, Size = 30, Foreground = BrushOf(icon), VerticalAlignment = VerticalAlignment.Top }, words);
        window.Content = Body(top, buttons);
        window.ShowDialog();
        return chosen;
    }

    public static void Tell(Window? owner, string title, string text = "", IconKind icon = IconKind.Info) => Ask(owner, title, text, icon, "OK");

    /// <summary>Asks for a line of text. Null if it was cancelled.</summary>
    public static string? AskText(Window? owner, string title, string label, string text = "", string accept = "OK")
    {
        string? result = null;
        var window = Frame(owner, title);
        var box = new TextBox { Text = text, MinWidth = 380 };
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        var ok = Ui.Button(accept, () =>
        {
            result = box.Text.Trim();
            window.Close();
        }, style: "Primary");
        ok.IsDefault = true;
        ok.MinWidth = 88;
        var cancel = Ui.Button("Cancel", window.Close);
        var buttons = Ui.Row(cancel, ok);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        window.Content = Body(Ui.Column(6, Ui.Text(label, "Label"), box), buttons);
        window.Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        window.ShowDialog();
        return result;
    }

    /// <summary>Asks for a longer text. Null if it was cancelled.</summary>
    public static string? AskParagraph(Window? owner, string title, string? label, string text = "", string accept = "OK")
    {
        string? result = null;
        var window = Frame(owner, "PressPlay");
        var box = new TextBox { Style = Ui.Style("Paragraph"), Text = text, Width = 560, Height = 260 };
        System.Windows.Automation.AutomationProperties.SetName(box, title);
        var ok = Ui.Button(accept, () =>
        {
            result = box.Text.Trim();
            window.Close();
        }, style: "Primary");
        var buttons = Ui.Row(Ui.Button("Cancel", window.Close).With(b => b.IsCancel = true), ok);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        window.Content = Body(Ui.Column(10, Ui.Text(title, "PanelTitle", wraps: true), label is null ? null : Ui.Text(label, "Label", wraps: true).With(t => t.MaxWidth = 560), box), buttons);
        window.Loaded += (_, _) => box.Focus();
        window.ShowDialog();
        return result;
    }

    // ── Pieces shared by the larger windows ─────────────────────────────────

    /// <summary>A page with its buttons in a bar underneath.</summary>
    internal static Grid Page(UIElement content, UIElement? remark, params UIElement?[] buttons)
    {
        var row = Ui.Row(buttons);
        row.HorizontalAlignment = HorizontalAlignment.Right;
        if (remark is FrameworkElement element) element.VerticalAlignment = VerticalAlignment.Center;
        var bar = new Plate { Kind = PlateKind.Bar, Padding = new Thickness(20, 10, 16, 12), Child = Ui.Columns("*,Auto", remark, row) };
        var page = new Grid { RowDefinitions = { new RowDefinition(), new RowDefinition { Height = GridLength.Auto } } };
        Grid.SetRow(bar, 1);
        page.Children.Add(content);
        page.Children.Add(bar);
        return page;
    }

    /// <summary>A control with its name on the left and, if it needs it, an explanation below.</summary>
    internal static FrameworkElement Field(string name, FrameworkElement control, string? help = null, double width = 150)
    {
        if (System.Windows.Automation.AutomationProperties.GetName(control).Length == 0)
            System.Windows.Automation.AutomationProperties.SetName(control, name);
        var label = Ui.Text(name, "Label", wraps: true);
        (label.Margin, label.VerticalAlignment) = (new Thickness(0, 6, 10, 0), VerticalAlignment.Top);
        return Ui.Columns($"{width.ToString(System.Globalization.CultureInfo.InvariantCulture)},*", label, help is null ? control : Ui.Column(3, control, Ui.Text(help, "Small", wraps: true)));
    }

    private static ChromeWindow Frame(Window? owner, string title) => new()
    {
        Title = title, IsDialog = true, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
        Owner = owner is { IsLoaded: true } ? owner : null, WindowStartupLocation = owner is { IsLoaded: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
    };

    private static Grid Body(UIElement top, UIElement buttons)
    {
        var grid = new Grid { Margin = new Thickness(22, 18, 22, 18), MinWidth = 340 };
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ((FrameworkElement)buttons).Margin = new Thickness(0, 22, 0, 0);
        Grid.SetRow(buttons, 1);
        grid.Children.Add(top);
        grid.Children.Add(buttons);
        return grid;
    }

    private static Brush BrushOf(IconKind icon) => icon switch
    {
        IconKind.Warning => Palette.Warn,
        IconKind.Error => Palette.Bad,
        IconKind.Done => Palette.Good,
        _ => Palette.AccentLight
    };
}
