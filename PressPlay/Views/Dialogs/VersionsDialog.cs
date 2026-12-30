using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Serialization;
using PressPlay.Themes;

namespace PressPlay.Views.Dialogs;

/// <summary>The copies kept every time the project was saved.</summary>
public sealed class VersionsDialog : ChromeWindow
{
    private readonly EditorSession _session;
    private readonly ListBox _list = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Button _open;

    /// <summary>The one to go back to, if any.</summary>
    public ProjectVersion? Chosen { get; private set; }

    public VersionsDialog(EditorSession session)
    {
        _session = session;
        (Title, Width, Height, IsDialog, WindowStartupLocation, ResizeMode) = ("Version history", 560, 520, true, WindowStartupLocation.CenterOwner, ResizeMode.CanResize);
        System.Windows.Automation.AutomationProperties.SetName(_list, "Version history");
        _open = Ui.Button("Open", Choose, style: "Primary");
        (_open.IsDefault, _open.IsEnabled) = (true, false);
        var versions = session.Store.Versions(session.Project.Id);
        var now = Summary.Of(session.Project);
        ProjectVersion? newer = null;
        foreach (var version in versions)
        {
            _list.Items.Add(new ListBoxItem { Tag = version, Content = RowOf(version, now, newer is null && !session.IsModified), Padding = new Thickness(12, 9, 12, 9) });
            newer = version;
        }
        _list.SelectionChanged += (_, _) => _open.IsEnabled = _list.SelectedItem is not null;
        _list.MouseDoubleClick += (_, e) =>
        {
            if (Ui.ParentOf<ListBoxItem>(e.OriginalSource as DependencyObject) is not null)
                Choose();
        };
        UIElement page = versions.Count > 0
            ? new DockPanel { Margin = new Thickness(14, 12, 10, 0) }.With(d =>
            {
                var help = Ui.Text("One copy per save", "Small", wraps: true).Margin(10, 0, 10, 10);
                DockPanel.SetDock(help, Dock.Top);
                d.Children.Add(help);
                d.Children.Add(_list);
            })
            : Ui.Column(8, Ui.Icon(IconKind.History, 40, Palette.TextFaint).With(i => i.HorizontalAlignment = HorizontalAlignment.Center), Ui.Text("No versions yet", "Subtitle").With(t => t.HorizontalAlignment = HorizontalAlignment.Center),
                Ui.Text(session.Settings.KeptVersions > 0 ? "One is kept per save" : "Turned off in Preferences", "Small").With(t => t.HorizontalAlignment = HorizontalAlignment.Center)).With(c => c.VerticalAlignment = VerticalAlignment.Center);
        Content = Dialogs.Page(page, null, Ui.Button(versions.Count > 0 ? "Cancel" : "Close", Close).With(b => b.IsCancel = true), versions.Count > 0 ? _open : null);
    }

    private void Choose()
    {
        if (_list.SelectedItem is not ListBoxItem { Tag: ProjectVersion version })
            return;
        Chosen = version;
        Close();
    }

    /// <summary>What can be told of a project at a glance.</summary>
    private readonly record struct Summary(double Seconds, int Items, int Files)
    {
        public static Summary Of(Project p) => new(p.DurationSeconds, p.AllItems.Count(), p.Clips.Count);
    }

    private static UIElement RowOf(ProjectVersion version, Summary now, bool isCurrent)
    {
        var detail = Ui.Text("", "Small");
        try
        {
            // A few kilobytes each: reading all of them takes less than drawing the window.
            var then = Summary.Of(ProjectSerializer.Deserialize(File.ReadAllBytes(version.File)).Project);
            detail.Text = $"{TimeCode.FormatShort(then.Seconds)}, {Count(then.Items, "piece", "pieces")} on the timeline, {Count(then.Files, "file", "files")}";
            var changes = new List<string>();
            if (Math.Abs(then.Seconds - now.Seconds) >= 1) changes.Add($"{TimeCode.FormatShort(Math.Abs(then.Seconds - now.Seconds))} {(then.Seconds > now.Seconds ? "longer" : "shorter")} than now");
            if (then.Items != now.Items) changes.Add($"{Count(Math.Abs(then.Items - now.Items), "piece", "pieces")} {(then.Items > now.Items ? "more" : "fewer")}");
            if (changes.Count > 0) detail.Inlines.Add(new System.Windows.Documents.Run("   " + string.Join(", ", changes)) { Foreground = Palette.AccentLight });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            detail.Text = "Unreadable copy";
        }
        var when = Ui.Text(DateOf(version.SavedAt));
        when.FontWeight = FontWeights.SemiBold;
        return Ui.Columns("*,Auto", Ui.Column(1, when, detail), isCurrent ? Ui.Text("Current", "Small").With(t => t.VerticalAlignment = VerticalAlignment.Center) : null);
    }

    private static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    internal static string DateOf(DateTime time)
    {
        var now = DateTime.Now;
        int days = (now.Date - time.Date).Days;
        var ago = now - time;
        var day = days switch { 0 => "Today", 1 => "Yesterday", < 7 => time.ToString("dddd"), _ => time.ToString("D") };
        var text = $"{char.ToUpper(day[0])}{day[1..]}, {time:t}";
        return ago.TotalMinutes < 1 ? $"{text}  ·  just now" : ago.TotalMinutes < 60 ? $"{text}  ·  {ago.TotalMinutes:0} min ago" : text;
    }
}
