using System.Windows;
using System.Windows.Controls;
using PressPlay.Controls;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views.Outline;

/// <summary>The times of the outline on the display of a machine: planned, on the timeline, agreed, and what is left over.</summary>
internal sealed class OutlineReadout : Grid
{
    private sealed record Figure(TextBlock Name, LcdClock Clock, FrameworkElement Whole);

    private readonly Figure _planned = Make("Planned"), _placed = Make("Actual"), _target = Make("Target"), _excess = Make("Over");

    public OutlineReadout()
    {
        VerticalAlignment = VerticalAlignment.Center;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var figure in new[] { _planned, _placed, _target, _excess }) row.Children.Add(figure.Whole);
        Children.Add(new Plate { Kind = PlateKind.Screen, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 6, 6, 8), Child = row });
    }

    private static Figure Make(string name)
    {
        var words = Ui.Text(name.ToUpperInvariant(), "Small", Palette.Display);
        (words.FontSize, words.Opacity, words.HorizontalAlignment, words.TextWrapping) = (8.5, 0.75, HorizontalAlignment.Right, TextWrapping.NoWrap);
        var clock = new LcdClock { Size = 16, HorizontalAlignment = HorizontalAlignment.Right };
        return new Figure(words, clock, Ui.Column(4, words, clock).With(c => (c.MinWidth, c.Margin) = (52, new Thickness(7, 0, 7, 0))));
    }

    public void Show(RundownTimes times)
    {
        _planned.Clock.Text = TimeCode.FormatShort(times.Planned);
        _placed.Clock.Text = TimeCode.FormatShort(times.Placed);
        _target.Clock.Text = TimeCode.FormatShort(times.Target);
        _target.Whole.Visibility = _excess.Whole.Visibility = times.Target > 0 ? Visibility.Visible : Visibility.Collapsed;
        _excess.Name.Text = times.Excess >= 0.5 ? "OVER" : times.Excess <= -0.5 ? "UNDER" : "ON TIME";
        _excess.Clock.Text = TimeCode.FormatShort(Math.Abs(times.Excess));
        _excess.Name.Foreground = _excess.Clock.Ink = times.IsOver ? Palette.Warn : Palette.Display;
    }
}
