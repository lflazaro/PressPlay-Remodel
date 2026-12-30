using System.Windows;
using System.Windows.Controls;
using PressPlay.Commands;
using PressPlay.Controls;
using PressPlay.Icons;
using PressPlay.Themes;

namespace PressPlay.Views.Dialogs;

/// <summary>Everything that can be done from the keyboard, with a search.</summary>
public sealed class ShortcutsDialog : ChromeWindow
{
    private readonly CommandSet _commands;
    private readonly TextBox _search;
    private readonly StackPanel[] _columns = { new(), new(), new() };
    private readonly TextBlock _nothing = Ui.Text("Nothing is called that.", "Label");

    public ShortcutsDialog(CommandSet commands)
    {
        _commands = commands;
        (Title, Width, Height, MinWidth, IsDialog, WindowStartupLocation) = ("Keyboard shortcuts", 1000, 700, 760, true, WindowStartupLocation.CenterOwner);
        _search = Ui.Field("", _ => Fill(), "Search a command or a key", name: "Search");
        Look.SetIcon(_search, IconKind.Search);
        var top = Ui.Column(6, _search, null).Margin(24, 12, 24, 10);
        var grid = Ui.Columns("*,22,*,22,*", _columns[0], null, _columns[1], null, _columns[2]);
        grid.Margin = new Thickness(24, 4, 18, 20);
        _nothing.Margin = new Thickness(24, 20, 24, 20);
        var page = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_nothing, Dock.Top);
        page.Children.Add(top);
        page.Children.Add(_nothing);
        page.Children.Add(new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        Content = page;
        Fill();
        Loaded += (_, _) => _search.Focus();
    }

    private void Fill()
    {
        foreach (var column in _columns)
            column.Children.Clear();
        var words = _search.Text.Trim();
        // Without a search only what has a key: the rest is in the menus.
        var found = _commands.Where(c => words.Length == 0 ? c.Keys.Count > 0 : Matches(c, words)).ToList();
        _nothing.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var heights = new double[_columns.Length];
        foreach (var group in found.GroupBy(c => c.Group))
        {
            int at = Array.IndexOf(heights, heights.Min());
            heights[at] += 46 + group.Count() * 27;
            var rows = group.Select(c => (UIElement)Ui.Columns("*,Auto", Ui.Text(c.Name, wraps: true).With(t => t.ToolTip = c.Help.Length > 0 ? c.Help : null).With(t => t.VerticalAlignment = VerticalAlignment.Center), KeysOf(c)).With(g => g.MinHeight = 25)).ToArray();
            _columns[at].Children.Add(new Plate { Kind = PlateKind.Section, Height = 25, Padding = new Thickness(9, 0, 9, 1), Child = Ui.Text(group.Key, "Subtitle").With(t => t.VerticalAlignment = VerticalAlignment.Center) }.Margin(0, _columns[at].Children.Count == 0 ? 0 : 14, 0, 6));
            _columns[at].Children.Add(Ui.Column(2, rows));
        }
    }

    private static bool Matches(AppCommand command, string words) =>
        command.Keys.Any(k => string.Equals(k.ToString().Replace("−", "-"), words.Replace(" ", "").Replace("−", "-"), StringComparison.OrdinalIgnoreCase))
        || words.Length > 1 && words.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => $"{command.Name} {command.Help} {command.Group}".Contains(w, StringComparison.CurrentCultureIgnoreCase));

    private static StackPanel KeysOf(AppCommand command)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < command.Keys.Count; i++)
        {
            if (i > 0) row.Children.Add(Ui.Text("or", "Small", margin: new Thickness(5, 3, 5, 0)));
            var text = command.Keys[i].ToString();
            // The + between keys isn't the key +.
            foreach (var key in text.EndsWith("++") ? text[..^2].Split('+').Append("+") : text == "+" ? new[] { "+" } : text.Split('+'))
                row.Children.Add(Cap(key).Margin(row.Children.Count > 0 ? 3 : 0, 0, 0, 0));
        }
        return row;
    }

    /// <summary>A key of the keyboard.</summary>
    internal static Plate Cap(string key) => new()
    {
        Kind = PlateKind.Button, MinWidth = 22, Height = 22, Padding = new Thickness(6, 0, 6, 1), CornerRadius = new CornerRadius(3),
        Child = new TextBlock { Text = key, FontSize = 11, Foreground = Palette.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
    };
}
