using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Serialization;
using PressPlay.Themes;

namespace PressPlay.Views.Dialogs;

/// <summary>Copies the project and its files to one place.</summary>
public sealed class PackageDialog : ChromeWindow
{
    private readonly EditorSession _session;
    private readonly TextBox _name, _folder;
    private readonly RadioButton _used, _all;
    private readonly CheckBox _rundown, _zip;
    private readonly TextBlock _remark = Ui.Text("", "Small", wraps: true);
    private readonly ProgressBar _bar = new() { Height = 6, Maximum = 1, Visibility = Visibility.Collapsed };
    private readonly Button _start, _cancel;
    private CancellationTokenSource? _running;

    public PackageDialog(EditorSession session)
    {
        _session = session;
        (Title, Width, SizeToContent, IsDialog, ResizeMode, WindowStartupLocation) = ("Collect project files", 600, SizeToContent.Height, true, ResizeMode.NoResize, WindowStartupLocation.CenterOwner);
        _name = Ui.Field(MainWindow.SafeName(session.Title), _ => Update());
        _folder = Ui.Field(Directory.Exists(session.Settings.LastExportFolder) ? session.Settings.LastExportFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), _ => Update());
        _used = new RadioButton { Style = Ui.Style("Segment"), GroupName = "What", IsChecked = true };
        _all = new RadioButton { Style = Ui.Style("Segment"), GroupName = "What" };
        _used.Checked += (_, _) => Update();
        _all.Checked += (_, _) => Update();
        long used = ProjectPackage.SizeOf(ProjectPackage.FilesOf(session.Project, true)), all = ProjectPackage.SizeOf(ProjectPackage.FilesOf(session.Project, false));
        _used.Content = $"Used files ({ExportDialog.SizeText(used / 1e6)})";
        _all.Content = $"All files ({ExportDialog.SizeText(all / 1e6)})";
        var both = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() } };
        Grid.SetColumn(_all, 1);
        both.Children.Add(_used);
        both.Children.Add(_all);
        _rundown = Ui.Check("Add the step outline (PDF and Excel)", true, _ => { });
        _zip = Ui.Check("Single .zip file", false, _ => { });
        var form = Ui.Column(12,
            Ui.Text("Copies the project and its media to one place. Originals aren't touched.", "Label", wraps: true),
            Dialogs.Field("Name", _name, width: 90),
            Dialogs.Field("Folder", Ui.Columns("*,4,Auto", _folder, null, Ui.Button(null, Browse, IconKind.Folder, tip: "Browse")), width: 90),
            Dialogs.Field("Files", new Border { Style = Ui.Style("SegmentBar"), Child = both }, width: 90),
            Ui.Column(8, _rundown, _zip).Margin(90, 0, 0, 0), _remark, _bar);
        System.Windows.Automation.AutomationProperties.SetName(_folder, "Folder");
        form.Margin = new Thickness(24, 12, 24, 18);
        _start = Ui.Button("Collect", Start, style: "Primary");
        (_start.IsDefault, _start.MinWidth) = (true, 100);
        _cancel = Ui.Button("Cancel", Close);
        Content = Dialogs.Page(form, null, _cancel, _start);
        Closing += (_, _) => _running?.Cancel();
        Update();
    }

    private void Browse()
    {
        var dialog = new OpenFolderDialog { Title = "Destination" };
        if (Directory.Exists(_folder.Text)) dialog.InitialDirectory = _folder.Text;
        if (dialog.ShowDialog(this) == true) _folder.Text = dialog.FolderName;
    }

    private void Update()
    {
        if (_start is null)
            return;
        var files = ProjectPackage.FilesOf(_session.Project, _used.IsChecked == true);
        var missing = files.Where(f => !File.Exists(f)).Select(Path.GetFileName).ToList();
        string problem = "", note = missing.Count == 0 ? "" : $"{(missing.Count == 1 ? "This file can't be found and won't be in it" : $"{missing.Count} files can't be found and won't be in it")}: {string.Join(", ", missing.Take(4))}{(missing.Count > 4 ? "…" : "")}.";
        try
        {
            if (Path.GetPathRoot(Path.GetFullPath(_folder.Text.Trim())) is { Length: > 0 } root && !root.StartsWith(@"\\") && new DriveInfo(root) is { IsReady: true } drive && drive.AvailableFreeSpace < ProjectPackage.SizeOf(files) * 1.01 + 5e6)
                problem = $"Not enough space on {root}: {ExportDialog.SizeText(drive.AvailableFreeSpace / 1e6)} free";
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            problem = "That folder can't be used";
        }
        (_remark.Text, _remark.Foreground) = problem.Length > 0 ? (problem, Palette.Bad) : (note, Palette.Warn);
        _remark.Visibility = _remark.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _start.IsEnabled = _running is null && problem.Length == 0 && _name.Text.Trim().Length > 0 && _folder.Text.Trim().Length > 0;
    }

    private async void Start()
    {
        _session.FinishTyping();
        _running = new CancellationTokenSource();
        Update();
        _bar.Visibility = Visibility.Visible;
        _remark.Visibility = Visibility.Visible;
        _remark.Foreground = Palette.TextFaint;
        var progress = new Progress<(double Fraction, string File)>(p =>
        {
            if (_running is null) return;
            _bar.Value = p.Fraction;
            _remark.Text = p.File.Length > 0 ? $"Copying {p.File}" : "";
        });
        var options = new PackageOptions { Folder = _folder.Text.Trim(), Name = MainWindow.SafeName(_name.Text.Trim()), OnlyUsed = _used.IsChecked == true, WithRundown = _rundown.IsChecked == true, IsZip = _zip.IsChecked == true };
        try
        {
            var result = await ProjectPackage.WriteAsync(_session.Project, _session.Library.Posters, options, progress, _running.Token);
            _running = null;
            _session.Settings.LastExportFolder = options.Folder;
            _session.Notify($"{Path.GetFileName(result.Path)} is ready: {result.Files} {(result.Files == 1 ? "file" : "files")}, {ExportDialog.SizeText(result.Bytes / 1e6)}.", NoticeKind.Good, "Show in folder", () => MainWindow.Reveal(result.Path));
            Close();
        }
        catch (OperationCanceledException)
        {
            _running = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Log.Error("Collect", ex);
            _running = null;
            _bar.Visibility = Visibility.Collapsed;
            Update();
            Dialogs.Tell(this, "Not finished", ex.Message, IconKind.Error);
        }
    }
}
