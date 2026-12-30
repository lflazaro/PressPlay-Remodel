using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using PressPlay.Commands;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views.Outline;

/// <summary>What the window and the side panel of the outline both offer.</summary>
internal sealed class OutlineMenus(EditorSession session, CommandSet commands, OutlineTable table, FrameworkElement owner)
{
    private Window? Window => System.Windows.Window.GetWindow(owner);

    private static MenuItem Entry(string name, IconKind icon, Action action, bool isEnabled = true)
    {
        var item = new MenuItem { Header = name, IsEnabled = isEnabled };
        Look.SetIcon(item, icon);
        item.Click += (_, _) => action();
        return item;
    }

    private static void Open(UIElement button, PlacementMode side, params object?[] entries)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = side };
        foreach (var entry in entries) menu.Items.Add(entry ?? new Separator());
        menu.IsOpen = true;
    }

    // ── Bringing in ─────────────────────────────────────────────────────────

    public void OpenImport(UIElement button, PlacementMode side) => Open(button, side, Entry("From file…", IconKind.Table, ImportFile), Entry("From clipboard", IconKind.Paste, table.Paste), Templates());

    private MenuItem Templates()
    {
        var menu = new MenuItem { Header = "From template" };
        Look.SetIcon(menu, IconKind.BulletList);
        foreach (var template in StoryTemplates.All.Where(t => t.Parts.Count > 0)) menu.Items.Add(Entry(template.Name, template.Icon, () => Use(template)));
        return menu;
    }

    public void ImportFile()
    {
        var dialog = new OpenFileDialog { Title = "Import outline", Filter = OutlineImport.Filter };
        if (dialog.ShowDialog(Window) == true) ImportFile(dialog.FileName);
    }

    internal void ImportFile(string file)
    {
        try
        {
            var parts = OutlineImport.Read(file);
            if (parts.Count == 0) session.Notify("No outline found in that file.", NoticeKind.Warning);
            else table.AddAll(parts, "Import outline");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or ArgumentException or InvalidOperationException)
        {
            Common.Log.Warn($"Outline import: {ex.Message}");
            session.Notify("That file can't be read.", NoticeKind.Error);
        }
    }

    private void Use(StoryTemplate template)
    {
        double agreed = session.Project.Story.TargetSeconds;
        bool wasEmpty = session.Project.Rundown.Count == 0;
        template.ApplyTo(session.Project);
        // What was agreed for this story is worth more than what is usual.
        if (agreed > 0 || !wasEmpty) session.Project.Story.TargetSeconds = agreed;
        session.Commit("Outline template");
    }

    // ── Taking out ──────────────────────────────────────────────────────────

    public void OpenExport(UIElement button, PlacementMode side) => Open(button, side, commands.Entry("outline-excel", "Excel…"), commands.Entry("outline-pdf", "PDF…"), Entry("Copy as text", IconKind.Copy, CopyText, session.Project.Rundown.Count > 0));

    private void CopyText() => session.CopyText(RundownText.Write(session.Project), "Script copied.");

    // ── The rest ────────────────────────────────────────────────────────────

    public void OpenMore(UIElement button, PlacementMode side) => Open(button, side,
        Entry("Lay out by planned times", IconKind.Rundown, table.LayOut, session.Project.Rundown.Count > 0), Entry("Reading speed…", IconKind.Speed, AskSpeed), null,
        commands.Entry("outline-excel"), commands.Entry("outline-pdf"), Entry("Copy as text", IconKind.Copy, CopyText, session.Project.Rundown.Count > 0));

    public void AskSpeed()
    {
        if (Dialogs.Dialogs.AskText(Window, "Reading speed", "Words per minute", $"{session.Project.Story.WordsPerMinute:0}") is not { } answer || !double.TryParse(answer, out double pace) || pace is < 60 or > 320)
            return;
        session.Project.Story.WordsPerMinute = session.Settings.WordsPerMinute = pace;
        session.Commit("Reading speed");
    }

    /// <summary>What there is where the rows would be while there are none.</summary>
    public FrameworkElement Start(int columns)
    {
        var offers = new UniformGrid { Columns = columns, Width = 268 * columns };
        var list = Ui.Column(8, Ui.Text("Start from", "Subtitle").With(t => t.HorizontalAlignment = HorizontalAlignment.Center), offers);
        (list.VerticalAlignment, list.HorizontalAlignment, list.Margin) = (VerticalAlignment.Center, HorizontalAlignment.Center, new Thickness(8, 12, 8, 12));
        void Offer(string name, string detail, IconKind icon, Action action)
        {
            var words = Ui.Column(1, Ui.Text(name).With(t => t.FontWeight = FontWeights.SemiBold), Ui.Text(detail, "Small"));
            var button = new Button { HorizontalContentAlignment = HorizontalAlignment.Stretch, Height = double.NaN, Padding = new Thickness(10, 5, 10, 6), Margin = new Thickness(3), Content = Ui.Columns("Auto,*", Ui.Icon(icon, 20, margin: new Thickness(0, 0, 11, 0)), words) };
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => action();
            offers.Children.Add(button);
        }
        foreach (var template in StoryTemplates.All.Where(t => t.Parts.Count > 0)) Offer(template.Name, template.Description, template.Icon, () => Use(template));
        Offer("Spreadsheet or script…", "Excel, CSV or text", IconKind.Table, ImportFile);
        Offer("Blank row", "Write it from scratch", IconKind.RowAdd, () => table.AddRow());
        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list, Focusable = false };
    }
}
