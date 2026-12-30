using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using PressPlay.Commands;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views.Panels;

/// <summary>What the panels on the left have in common: a title, some buttons, a page that scrolls, and only working while they are in view.</summary>
public abstract class PanelBase : UserControl
{
    protected EditorSession Session { get; }
    protected CommandSet Commands { get; }
    protected PropertyRows Rows { get; }
    protected StackPanel Actions { get; } = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    protected ScrollViewer Scroll { get; } = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

    /// <summary>What stays in place above and below what scrolls.</summary>
    protected StackPanel Above { get; } = new();
    protected StackPanel Below { get; } = new();

    protected Project Project => Session.Project;
    protected double Fps => Project.Fps;

    private bool _isWaiting, _isStale = true;

    protected PanelBase(EditorSession session, CommandSet commands, string title)
    {
        (Session, Commands) = (session, commands);
        Rows = new PropertyRows(session);
        AutomationProperties.SetName(this, title);
        var words = Ui.Text(title, "PanelTitle");
        words.VerticalAlignment = VerticalAlignment.Center;
        var head = new Plate { Kind = PlateKind.Header, CornerRadius = new CornerRadius(3, 3, 0, 0), Height = 36, Padding = new Thickness(12, 0, 6, 0), Child = Ui.Columns("*,Auto", words, Actions) };
        var page = new DockPanel();
        foreach (var (part, side) in new (UIElement, Dock)[] { (head, Dock.Top), (Above, Dock.Top), (Below, Dock.Bottom) })
        {
            DockPanel.SetDock(part, side);
            page.Children.Add(part);
        }
        page.Children.Add(Scroll);
        Content = page;

        session.Changed += Invalidate;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && _isStale) Invalidate();
        };
    }

    /// <summary>Brings the panel up to date, at most once per change and only if it can be seen.</summary>
    protected void Invalidate()
    {
        _isStale = true;
        if (_isWaiting || !IsVisible)
            return;
        _isWaiting = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _isWaiting = false;
            if (IsVisible)
                UpdateNow();
        });
    }

    protected void UpdateNow()
    {
        _isStale = false;
        Update();
    }

    protected abstract void Update();

    protected Button Command(string id, string? text = null, string? style = null)
    {
        var button = new Button { Content = text };
        if (style is not null) button.Style = Ui.Style(style);
        return Commands.Bind(button, id);
    }

    /// <summary>What goes under the title and doesn't scroll.</summary>
    protected void Top(params UIElement?[] rows) => Above.Children.Add(Ui.Column(8, rows).Margin(12, 10, 12, 10));

    /// <summary>The bar at the foot of the panel.</summary>
    protected void Foot(params UIElement?[] rows) => Below.Children.Add(new Plate { Kind = PlateKind.Bar, CornerRadius = new CornerRadius(0, 0, 3, 3), Padding = new Thickness(12, 9, 12, 10), Child = Ui.Column(7, rows) });

    protected static Expander Section(string title, bool isOpen, params UIElement?[] rows) => Section(title, isOpen, null, rows);

    protected static Expander Section(string title, bool isOpen, UIElement? action, UIElement?[] rows)
    {
        var words = Ui.Text(title, "Subtitle");
        words.VerticalAlignment = VerticalAlignment.Center;
        var section = new Expander { Header = action is null ? words : Ui.Columns("*,Auto", words, action), Content = Ui.Column(8, rows).Margin(12, 10, 12, 14), IsExpanded = isOpen };
        AutomationProperties.SetName(section, title);
        return section;
    }

    protected static TextBlock Remark(string text) => Ui.Text(text, "Small", wraps: true);

    /// <summary>What a panel says when it has nothing to show.</summary>
    protected static StackPanel Empty(IconKind icon, string title, string text, params UIElement?[] actions)
    {
        var picture = Ui.Icon(icon, 40, Palette.TextFaint);
        picture.HorizontalAlignment = HorizontalAlignment.Center;
        var name = Ui.Text(title, "Subtitle", wraps: true);
        var words = Remark(text);
        name.TextAlignment = words.TextAlignment = TextAlignment.Center;
        var buttons = Ui.Column(6, actions);
        buttons.HorizontalAlignment = HorizontalAlignment.Center;
        return Ui.Column(8, picture, name, words, buttons).Margin(24, 30, 24, 20);
    }

    protected string Time(int frame) => TimeCode.FormatShort(FrameRates.ToSeconds(frame, Fps));

    protected void GoTo(int frame)
    {
        Commands.Run("stop");
        Session.Programme.Seek(Math.Clamp(frame, 0, Math.Max(0, Project.DurationFrames - 1)));
        GoneTo?.Invoke(frame);
    }

    /// <summary>The user has been taken to a frame: the timeline should show it.</summary>
    public event Action<int>? GoneTo;

    /// <summary>The user has finished writing: the keys go back to the timeline.</summary>
    public event Action? Finished;

    protected void Finish()
    {
        Session.FinishTyping();
        Finished?.Invoke();
    }
}
